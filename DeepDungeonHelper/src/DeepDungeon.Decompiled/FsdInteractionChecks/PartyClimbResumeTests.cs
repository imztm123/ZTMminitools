#nullable enable
using System;
using System.Linq;
using System.Text.Json;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;
using Xunit;

namespace FsdInteractionChecks;

public sealed class PartyClimbResumeTests
{
    private const ulong Actor=42;
    private static readonly string Key=new('B',64);
    private static FsdSettings Options(uint area,bool rush,bool leader) => new()
    {
        Farming=new() {DungeonId=area,Mode=FarmingMode.DeepProgression,TeamEnabled=true,
            SummitRush=rush,SummitRole=leader?FixedPartyRole.Leader:FixedPartyRole.Member}
    };
    private static FarmingSession Create(uint area=2,bool rush=false,bool leader=true,int floor=0,int slot=-1,bool inside=false)
    {
        var facts=new FarmingEntryFacts(true,inside,inside?area:0,inside?floor:0);
        var settings=Options(area,rush,leader);
        Assert.True(SavedClimbPolicy.TryParty(settings,facts,floor,slot,Actor,25,Key,leader?-1:0,1,
            out var session,out var error),error);
        Assert.True(session!.Plan.ValidSavedClimb());
        Assert.Equal(rush,session.Plan.SummitRush);
        Assert.True(session.Plan.IsTeam);
        Assert.Equal(1,session.Plan.TargetCycles);
        Assert.False(session.Plan.Infinite);
        Assert.Null(CreatedSaveProof.Get(session));
        return session;
    }
    private static SaveSlotSnapshot Row(int slot,int floor,string key="original") =>
        new(slot,false,floor,$"Floor {floor}",key,true){RowFingerprint=new string('C',64)};
    private static SaveSlotSnapshot Empty(int i)=>new(i,true,0,"New save");

    [Theory]
    [InlineData(1u,false)]
    [InlineData(2u,false)]
    [InlineData(3u,false)]
    [InlineData(4u,false)]
    [InlineData(1u,true)]
    [InlineData(2u,true)]
    [InlineData(3u,true)]
    [InlineData(4u,true)]
    public void Resume_at_66_then_71_with_distinct_personal_slots_never_creates_or_resets(uint area,bool rush)
    {
        foreach(bool leader in new[]{true,false})
        {
            var s=Create(area,rush,leader,66,-1,true);
            Assert.Equal(66,s.AttachFloor);
            Assert.Equal(61,s.NextFloor);
            Assert.Equal(FarmingEntryAction.Attach,s.DecideEntry(new(true,true,area,66),area).Action);
            Assert.Equal(FarmingEntryAction.Conflict,s.DecideEntry(new(true,false,0,0),area).Action);
            Assert.Equal(FarmingEntryAction.Conflict,s.DecideEntry(new(true,true,area,71),area).Action);
            Assert.False(s.SelectPartySave(61,[Row(0,61),Empty(1)],out _));
            Advance(s,71);
            Assert.Equal(0,s.AttachFloor);
            Assert.Equal(FarmingEntryAction.Enter,s.DecideEntry(new(true,false,0,0),area).Action);
            int slot=leader?0:1;
            for(int i=71;i<=s.Plan.TerminalEntryFloor;i+=10)
            {
                var rows=leader ? new[]{Row(0,i),Empty(1)} : new[]{Empty(0),Row(1,i)};
                Assert.True(s.SelectPartySave(i,rows,out var why),why);
                Assert.Equal(slot,s.OwnedSlot);
                Assert.False(s.BindCreatedSave(1-slot));
                Assert.True(s.Source.RequireCheckpointMatch);
                Assert.False(s.Source.Observe(leader?[Row(0,i,"changed"),Empty(1)]:[Empty(0),Row(1,i,"changed")],out _,out _));
                s.MarkResumed();
                if(i<s.Plan.TerminalEntryFloor) Advance(s,i+10);
            }
            Assert.Throws<InvalidOperationException>(()=>s.ConfirmOwnedSaveDeleted());
            foreach(bool completed in new[]{false,true})
            foreach(bool failed in new[]{false,true})
            foreach(bool aborted in new[]{false,true})
            {
                var result=new FarmingAttemptResult(s.Plan.TerminalEntryFloor,completed,failed,false,aborted);
                var decision=FarmingSessionPolicy.Decide(s.Plan,result);
                Assert.False(decision.DeleteOwnedSave);
                Assert.False(decision.RecoverFailure);
                Assert.Equal(completed && !failed && !aborted,decision.CountCycle);
            }
        }
    }

    private static void Advance(FarmingSession s,int next)
    {
        var result=new FarmingAttemptResult(s.NextFloor,true,false,false,false);
        var decision=FarmingSessionPolicy.Decide(s.Plan,result);
        Assert.False(decision.CountCycle || decision.DeleteOwnedSave);
        s.CompleteAttempt(result,decision,0);
        Assert.Equal(next,s.NextFloor);
    }

    [Theory]
    [InlineData(1u,191)]
    [InlineData(2u,91)]
    [InlineData(3u,91)]
    [InlineData(4u,91)]
    public void Highest_common_save_is_selected_after_all_ready_and_closed(uint area,int high)
    {
        var a=Create(area,true);
        var b=Create(area,true,false);
        var mine=new[]{Row(0,high),Row(1,61)};
        var theirs=new[]{Row(0,61),Row(1,high)};
        var l=PartyClimbSlots.Choices(mine,a.Plan.MaxFloor,0,-1);
        var r=PartyClimbSlots.Choices(theirs,b.Plan.MaxFloor,0,-1);
        var left=new ClimbAgreement(a.Plan,0,l);
        var right=new ClimbAgreement(b.Plan,0,r);
        const string nonce="FEDA123456";
        string msg=left.Extend(left.Prefix+"P:"+nonce+"]");
        Assert.True(right.Split(ref msg,out var ad));
        Assert.Equal("P:"+nonce,TeamLobbyChat.ReadPayload(msg,right.Prefix,'P'));
        Assert.True(right.Receive(11,ad,false));
        Assert.False(left.Choose([],out _));
        Assert.True(left.Receive(12,r,false));
        Assert.False(left.Choose([12,12],out _));
        Assert.True(left.Choose([12],out var error),error);
        Assert.Equal(high,left.Agreed);
        var line=left.Extend(TargetHoardParty.CommitPrefix(left.Prefix)+"P:"+nonce+"]",true);
        Assert.True(right.Split(ref line,out var committed));
        Assert.Equal("P:"+nonce,TeamLobbyChat.ReadPayload(line,TargetHoardParty.CommitPrefix(right.Prefix),'P'));
        Assert.True(right.Receive(11,committed,true));
        Assert.Equal(high,right.Agreed);
        Assert.True(a.SelectPartySave(high,mine,out _));
        Assert.True(b.SelectPartySave(high,theirs,out _));
        Assert.Equal(high,b.Plan.StartFloor);
        Assert.Equal(0,a.OwnedSlot);
        Assert.Equal(1,b.OwnedSlot);
        Assert.Equal(high,a.NextFloor);
        Assert.Equal(high,b.NextFloor);
        Assert.Equal(61,l.Intersect(PartyClimbSlots.Choices([Empty(0),Row(1,61)],100,0,-1)).Highest);
    }

    [Fact]
    public void Competing_saves_must_not_fall_back_to_a_different_slot()
    {
        var rows=new[]{Row(0,51),Row(1,51)};
        Assert.False(PartyClimbSlots.Choices(rows,100,0,-1).TrySelect(out _,out _));
        Assert.True(PartyClimbSlots.Choices(rows,100,0,1).TrySelect(out int entry,out _));
        Assert.Equal(51,entry);
        var s=Create(floor:51,slot:1);
        Assert.False(s.SelectPartySave(51,[Row(0,51),Empty(1)],out _));
        Assert.False(s.SelectPartySave(61,[Row(0,51),Row(1,61)],out _));
        Assert.True(s.SelectPartySave(51,rows,out _));
        Assert.Equal(1,s.OwnedSlot);
        Assert.Equal(0,PartyClimbSlots.Choices([Empty(0),Empty(1)],100,0,-1).Floors);
        Assert.Equal(0,PartyClimbSlots.Choices([Empty(0),Row(1,81) with {Enterable=false}],100,0,-1).Floors);
        Assert.False(PartyClimbSlots.Choices(rows,100,0,0).Intersect(new(1,0)).TrySelect(out _,out _));
    }

    [Fact]
    public void Reject_wrong_claims_changed_floor_roles_or_mode()
    {
        var s=Create(floor:66,inside:true);
        var b=Create(2,false,false,66,-1,true);
        var r=new PartyClimbSlots(64,0);
        var sync=new ClimbAgreement(b.Plan,66,r);
        Assert.False(sync.Receive(12,r,true));
        Assert.False(sync.Receive(12,new(2,0),false));
        Assert.True(sync.Receive(12,r,false));
        Assert.False(sync.Receive(13,r,true));
        Assert.NotEqual(sync.Prefix,new ClimbAgreement(s.Plan,67,r).Prefix);
        Assert.NotEqual(sync.Prefix,new ClimbAgreement(s.Plan,0,r).Prefix);
        Assert.NotEqual(sync.Prefix,new ClimbAgreement(s.Plan with { SummitRush=true },66,r).Prefix);
        Assert.NotEqual(TeamLobby.Prefix(s.Plan,61),TeamLobby.Prefix(s.Plan with {SaveUse=SaveUse.Create},61));
        Assert.False((s.Plan with { TeamRoster="" }).ValidSavedClimb());
        Assert.False((s.Plan with { MemberIndex=0 }).ValidSavedClimb());
        Assert.False((s.Plan with { Infinite=true }).ValidSavedClimb());
        foreach(string invalid in new[]{"00000.00000","00001.00002","00007.00000","FFFFF.00000","xxxxx.00000","0000*.00000"})
            Assert.False(PartyClimbSlots.Read(invalid,100,out _));
        Assert.False(s.CheckOwner((42,31)));
        Assert.False(s.CheckOwner((89,25)));
        Assert.True(s.CheckOwner((42,25)));
        Assert.False(SavedClimbPolicy.TryParty(Options(1,false,true),new(true,true,2,61),61,-1,
            Actor,25,Key,-1,1,out _,out _));
    }

    [Fact]
    public void Party_checkpoint_must_match_original_role_and_keep_original_slot()
    {
        var s=Create(floor:61);
        Assert.True(s.SelectPartySave(61,[Row(0,61),Empty(1)],out _));
        var cfg=Options(2,false,true);
        var p=JsonSerializer.Deserialize<FarmingPlan>(JsonSerializer.Serialize(s.Plan))!;
        Assert.True(p.ValidSavedClimb());
        var validation=ProgressionPauseResumePolicy.Validate(p,cfg);
        Assert.True(validation.IsCompatible,validation.ErrorMessage);
        Assert.False(ProgressionPauseResumePolicy.Validate(p,Options(2,false,false)).IsCompatible);
        Assert.False(ProgressionPauseResumePolicy.Validate(p,Options(2,true,true)).IsCompatible);
        var restored=new FarmingSession(p);
        restored.RestoreCheckpoint(Row(0,71),0,Actor,()=>null,_=>{});
        Assert.False(restored.NeedsPartyScan);
        Assert.False(restored.SelectPartySave(71,[Empty(0),Row(1,71)],out _));
        Assert.True(restored.SelectPartySave(71,[Row(0,71),Empty(1)],out _));
    }
    [Fact]
    public void Multi_party_intersection_does_not_steal_a_save_or_use_a_lower_floor_on_ambiguity()
    {
        var s=Create();
        var p=s.Plan with { MemberCount=3 };
        var all=new ClimbAgreement(p,0,new(0b1010,0));
        Assert.True(all.Receive(1,new(0b1001,0),false));
        Assert.True(all.Receive(2,new(0b1000,0b1000),false));
        Assert.True(all.Receive(3,new(0b1010,0),false));
        Assert.False(all.Choose([1,2,3],out _));
        Assert.True(all.Receive(2,new(0b1000,0),false));
        Assert.True(all.Choose([1,2,3],out _));
        Assert.Equal(31,all.Agreed);
        Assert.False(all.Choose([1,3],out _));
        Assert.True(all.Receive(3,new(0b0010,0),false));
        Assert.False(all.Choose([1,2,3],out _));
        Assert.Equal(-1,s.OwnedSlot);
        Assert.Null(CreatedSaveProof.Get(s));
    }

    [Fact]
    public void Only_a_verified_takeover_leader_can_read_in_place_of_a_member()
    {
        var p=Create().Plan;
        var leader=new TeamRoster(Key,-1,1,Actor);
        Assert.True(MemberSaveCheck.SameInspector(p,leader,MemberRead.Climb));
        Assert.False(MemberSaveCheck.SameInspector(p,leader,MemberRead.Delete));
        Assert.False(MemberSaveCheck.SameInspector(p,leader,MemberRead.Pause));
        Assert.False(MemberSaveCheck.SameInspector(p,leader with {Key="changed"},MemberRead.Climb));
        Assert.False(MemberSaveCheck.SameInspector(p with {SaveUse=SaveUse.Create},leader,MemberRead.Climb));
    }

    [Fact]
    public void Only_parties_with_identical_modes_can_agree()
    {
        var s=Create();
        var m=Create(2,true,false);
        string prefix=new ClimbAgreement(s.Plan,0,new(1,0)).Prefix;
        string msg=prefix+"P:0123456789]";
        Assert.Null(TeamLobbyChat.ReadPayload(msg,new ClimbAgreement(m.Plan,0,new(1,0)).Prefix));
        Assert.Null(TeamLobbyChat.ReadPayload(msg,TeamLobby.Prefix(s.Plan,1)));
        Assert.Null(TeamLobbyChat.ReadPayload(msg,new ClimbAgreement(s.Plan,1,new(1,0)).Prefix));
        Assert.Null(TeamLobbyChat.ReadPayload(msg,new ClimbAgreement(s.Plan with {TeamRoster=new string('A',64)},0,new(1,0)).Prefix));
    }

}
