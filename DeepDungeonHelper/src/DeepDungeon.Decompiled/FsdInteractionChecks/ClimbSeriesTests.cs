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
public class ClimbSeriesTests
{
    static readonly string Roster=new('D',64);
    static readonly (ulong Actor,uint Job) Me=(108UL,31u);
    static SaveSlotSnapshot Keep(int slot,int f) => new(slot,false,f,$"floor {f}","stable",true)
        {RowFingerprint=new string((char)('A'+slot),64)};
    static SaveSlotSnapshot Empty(int slot,bool tw) => new(slot,true,0,"empty","",true)
        {RowFingerprint=tw ? new string('E',64) : null};

    public static System.Collections.Generic.IEnumerable<object[]> Runs()
    {
        foreach(uint area in new uint[]{1,2,3,4})
        foreach(bool rush in new[]{false,true})
        foreach(int role in new[]{-2,-1,0,1,2})
        foreach(bool unlimited in new[]{false,true})
            yield return [area,rush,role,unlimited];
    }
    static FarmingSession Borrow(uint area,bool rush,int role,bool unlimited,bool inside=false)
    {
        var f=new FsdSettings{Farming=new(){Mode=FarmingMode.DeepProgression,DungeonId=area,
            TeamEnabled=role!=-2,SummitRush=rush,SummitRole=role<0?FixedPartyRole.Leader:FixedPartyRole.Member}};
        var facts=new FarmingEntryFacts(true,inside,inside?area:0,inside?65:0);
        int first=inside?65:61;
        FarmingSession? x;
        string err;
        bool ok=role==-2 ? SavedClimbPolicy.TryCreate(f,first,0,facts,Me.Actor,Me.Job,false,out x,out err) :
            SavedClimbPolicy.TryParty(f,facts,first,0,Me.Actor,Me.Job,Roster,role,3,out x,out err);
        Assert.True(ok,err);
        Assert.True(x!.CheckOwner(Me));
        Assert.True(x.SetSavedRepeat(3,unlimited));
        Assert.False(x.SetSavedRepeat(4,true));
        return x;
    }

    [Theory,MemberData(nameof(Runs))]
    public void Borrowed_first_then_independent_empty_slot_and_counted_rounds(uint area,bool rush,int role,bool forever)
    {
        var x=Borrow(area,rush,role,forever);
        var p=x.Plan;
        Assert.True(p.ValidSavedClimb());
        Assert.True(JsonSerializer.Deserialize<FarmingPlan>(JsonSerializer.Serialize(p))!.ValidSavedClimb());
        Assert.False(SummitReceipt.StayAfterReward(p,area,true));
        Assert.False(FarmingSessionPolicy.Decide(p,new(61,true,false,false,false)).CountCycle);
        int last=p.TerminalEntryFloor;
        var success=new FarmingAttemptResult(last,true,false,false,false);
        var end=FarmingSessionPolicy.Decide(p,success);
        Assert.True(end.CountCycle);
        Assert.False(end.DeleteOwnedSave);
        Assert.False(x.BindCreatedSave(1));
        Assert.Null(x.NextClimb(1,false,Me));
        Assert.Null(x.NextClimb(1,true,(Me.Actor,25)));
        Assert.Null(x.NextClimb(2,true,Me));
        var fresh=x.NextClimb(1,true,Me)!;
        Assert.NotNull(fresh);
        Assert.True(fresh.Plan.FreshSeries);
        Assert.Null(CreatedSaveProof.Get(fresh));
        Assert.Null(fresh.Source.Pinned);
        Assert.Equal(-1,fresh.OwnedSlot);
        Assert.Equal(0,x.OwnedSlot);
        Assert.Equal(rush?FarmingPlan.SummitEntry(area):1,fresh.NextFloor);
        Assert.Equal(p.FixedParty,fresh.Plan.FixedParty);
        Assert.Equal(p.TeamRoster,fresh.Plan.TeamRoster);
        Assert.Equal(p.OpenSilver,fresh.OpenSilver);
        Assert.False(FarmingScenario.CanSettleClimb(fresh.Plan,last,true,false,false,false));
        Assert.True(FarmingScenario.CanSettleClimb(fresh.Plan,last,true,false,false,true));
        Assert.True(fresh.BindCreatedSave(1));
        Assert.Null(fresh.NextClimb(2,true,Me));
        var decision=FarmingSessionPolicy.Decide(fresh.Plan,success);
        Assert.True(decision.CountCycle && decision.DeleteOwnedSave);
        fresh.ConfirmOwnedSaveDeleted();
        var final=fresh.NextClimb(2,true,Me)!;
        Assert.Equal(2,final.Plan.ClimbsDone);
        Assert.Equal(forever,FarmingSessionPolicy.Decide(final.Plan,success).DeleteOwnedSave);
        Assert.Equal(forever,final.NextClimb(3,true,Me)!=null);
        Assert.NotEqual(fresh.Plan.ClimbMarker,final.Plan.ClimbMarker);
        Assert.False(FarmingSessionPolicy.Decide(final.Plan,new(last,false,true,false,false)).DeleteOwnedSave);
        Assert.False(FarmingSessionPolicy.Decide(final.Plan,success with { InactivityExpelled=true }).DeleteOwnedSave);
        var inside=Borrow(area,rush,role,forever,true);
        Assert.True(inside.Plan.IsSavedClimb);
        Assert.Equal(61,inside.NextFloor);
    }

    [Theory,InlineData(1u,false),InlineData(1u,true),InlineData(2u,false),InlineData(2u,true),
        InlineData(3u,false),InlineData(3u,true),InlineData(4u,false),InlineData(4u,true)]
    public void Only_the_new_verified_row_can_be_reset(uint area,bool tw)
    {
        var s=Borrow(area,true,0,true).NextClimb(1,true,Me)!;
        var p=s.Plan;
        var original=Keep(0,p.MaxFloor) with { Enterable=false,CompletedSelectable=true };
        var first=p.StartFloor;
        var ticket=CreatedSaveProof.ForTarget(area,1,first,Me.Actor,Me.Job,[original,Empty(1,tw)],true,tw);
        Assert.Null(CreatedSaveProof.ForTarget(area,1,first,Me.Actor,Me.Job,[original,Keep(1,11)],true,tw));
        Assert.Null(CreatedSaveProof.ForTarget(area,0,first,Me.Actor,Me.Job,[original,Empty(1,tw)],true,tw));
        Assert.NotNull(ticket);
        Assert.True(ticket!.ConfirmDuty(area,first,Me,true));
        Assert.True(s.BindCreatedSave(1));
        CreatedSaveProof.Remember(s,ticket);
        for(int floor=first+10;floor<=p.TerminalEntryFloor;floor+=10)
        {
            Assert.True(ticket.Continue(floor,[original,Keep(1,floor)],Me,true));
            Assert.True(ticket.ConfirmDuty(area,floor,Me,true));
        }
        var terminal=Keep(1,p.MaxFloor) with { Enterable=false,CompletedSelectable=true };
        SaveSlotSnapshot[] rows=[original,terminal];
        Assert.False(ticket.CanSelect(area,1,rows,Me));
        Assert.False(ticket.PermitSummit(s,false));
        Assert.True(ticket.PermitSummit(s,true));
        Assert.True(ticket.CanSelect(area,1,rows,Me));
        Assert.False(ticket.CanSelect(area,0,rows,Me));
        Assert.False(ticket.CanSelect(area,1,[Keep(0,11),terminal],Me));
        Assert.False(ticket.CanSelect(area,1,rows,(101,Me.Job)));
        Assert.True(FarmingScenario.CompletedClimbRow(p,rows,1,p.TerminalEntryFloor));
        Assert.False(FarmingScenario.CompletedClimbRow(p,[original,Keep(1,91)],1,p.TerminalEntryFloor));
        Assert.False(FarmingScenario.CompletedClimbRow(p,rows,1,first));
        Assert.False(FarmingScenario.CompletedClimbRow(p with{SaveUse=SaveUse.SavedClimb},rows,1,p.TerminalEntryFloor));
        ticket.Consume();
        Assert.Null(CreatedSaveProof.Get(s));
    }

    [Fact]
    public void Ready_receipt_mode_and_round_are_separate_even_for_identical_entrances()
    {
        var leader=Borrow(2,true,-1,false);
        var member=Borrow(2,true,0,false);
        var l=leader.Plan;
        var m=member.Plan;
        Assert.Equal(TeamLobby.Prefix(l,61),TeamLobby.Prefix(m,61));
        Assert.Equal(TeamLobby.SummitPrefix(l,91),TeamLobby.SummitPrefix(m,91));
        var a=new ClimbAgreement(m,0,default);
        var b=new ClimbAgreement(l with {Infinite=true},0,default);
        Assert.NotEqual(a.Prefix,b.Prefix);
        string msg=TeamLobby.SummitPrefix(l,91)+"P:1234567890]";
        Assert.Null(TeamLobbyChat.ReadPayload(msg,TeamLobby.Prefix(l,91)));
        Assert.NotNull(TeamLobbyChat.ReadPayload(msg,TeamLobby.SummitPrefix(m,91)));
        foreach(var bad in new[]{m with {ClimbSeries=false},m with {TargetCycles=9},m with {Infinite=true},
            m with {ClimbsDone=1},m with {SummitRush=false},m with {DungeonId=4}})
            Assert.Null(TeamLobbyChat.ReadPayload(msg,TeamLobby.SummitPrefix(bad,91)));
        Assert.False((l with {HoldAfterClear=true}).ValidSeries());
        Assert.False((l with {EmergencyTakeover=true}).ValidSeries());
        Assert.False((l with {TargetCycles=1}).ValidSeries());
        Assert.False((l with {MemberCount=0}).ValidSeries());
        Assert.False((l with {ClimbsDone=1}).ValidSavedClimb());
    }
    [Fact]
    public void New_party_preferences_do_not_inherit_solo_infinite_or_change_other_modes()
    {
        var c=new FsdSettings {NecromancerFsdLoopInfinite=true,NecromancerFsdLoopCount=20};
        var f=c.Farming; f.DungeonId=2;f.Mode=FarmingMode.DeepProgression;
        var solo=f.GetPreferences(c);
        Assert.True(solo.Infinite);
        f.TeamEnabled=true;
        var party=f.GetPreferences(c);
        Assert.False(party.Infinite);
        Assert.Equal(1,party.Cycles);
        party.Cycles=4;
        f.SummitRush=true;
        Assert.False(f.GetPreferences(c).Infinite);
        f.GetPreferences(c).Infinite=true;
        f.SummitRush=false;
        Assert.Equal(4,f.GetPreferences(c).Cycles);
        f.TeamEnabled=false;
        Assert.True(f.GetPreferences(c).Infinite);
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public void Fresh_party_pause_same_process_keeps_the_proof_but_copying_the_checkpoint_does_not(bool member,bool rush)
    {
        var cfg=new FsdSettings();
        var settings=cfg.Farming;
        settings.DungeonId=2;
        settings.TeamEnabled=true;
        settings.Mode=FarmingMode.DeepProgression;
        settings.SummitRush=rush;
        settings.SummitRole=member ? FixedPartyRole.Member : FixedPartyRole.Leader;
        var r=settings.PartyFor(settings.Mode);
        var first=rush?21:1;
        var p=new FarmingPlan(settings.Mode,SaveUse.Create,first,2,false,false,true,true,false)
            {DungeonId=2,FixedParty=r,TeamRoster=Roster,MemberIndex=member?0:-1,MemberCount=1,
             SummitRush=rush,ClimbSeries=true};
        Assert.True(p.ValidSeries());
        Assert.True(ProgressionPauseResumePolicy.Validate(p,cfg).IsCompatible);
        Assert.NotEqual(ProgressionPauseResumePolicy.ComputeCoreFingerprint(p),
            ProgressionPauseResumePolicy.ComputeCoreFingerprint(p with {ClimbsDone=1}));
        var s=new FarmingSession(p);
        var ticket=CreatedSaveProof.ForTarget(2,1,first,Me.Actor,Me.Job,[Keep(0,100),Empty(1,false)],true,false)!;
        Assert.True(ticket.ConfirmDuty(2,first,Me,true));
        Assert.True(s.BindCreatedSave(1));
        CreatedSaveProof.Remember(s,ticket);
        var pin=Keep(1,first+10);
        s.Source.PinCheckpoint(pin);
        object checkpoint=new();
        CreatedSaveProof.Pause(s,checkpoint);
        var copy=new FarmingSession(p);
        copy.RestoreCheckpoint(pin,0,Me.Actor,()=>null,_=>{});
        Assert.False(CreatedSaveProof.Restore(copy,new object()));
        Assert.True(CreatedSaveProof.Restore(copy,checkpoint));
        var cloned=CreatedSaveProof.Get(copy)!;
        Assert.True(cloned.Continue(first+10,[Keep(0,100),pin],Me,true));
        Assert.False(cloned.ConfirmDuty(2,first,Me,true));
        Assert.True(cloned.ConfirmDuty(2,first+10,Me,true));
        Assert.False(cloned.PermitSummit(copy,true));
        Assert.False(FarmingSessionPolicy.Decide(p,new(first,true,false,false,false)).DeleteOwnedSave);
        Assert.True(FarmingSessionPolicy.Decide(p,new(91,true,false,false,false)).DeleteOwnedSave);
        Assert.False(FarmingSessionPolicy.Decide(p with{ClimbsDone=1},new(91,true,false,false,false)).DeleteOwnedSave);
        Assert.False(FarmingSessionPolicy.Decide(p,new(91,false,false,false,false)).DeleteOwnedSave);
        Assert.False(FarmingSessionPolicy.Decide(p,new(91,true,false,false,true)).DeleteOwnedSave);
        Assert.False(FarmingSessionPolicy.Decide(p,new FarmingAttemptResult(91,true,false,false,false)
            {InactivityExpelled=true}).DeleteOwnedSave);
    }


    [Theory,InlineData(0),InlineData(1),InlineData(-1)]
    public void Preserved_origin_is_an_exclusion_not_a_reset_permit(int slot)
    {
        var p=Borrow(4,true,0,true).NextClimb(1,true,Me)!.Plan with {PreservedClimbSlot=slot};
        SaveSlotSnapshot[] a=[Keep(0,100),Empty(1,false)];
        SaveSlotSnapshot[] b=[Empty(0,true),Keep(1,100)];
        Assert.Equal(slot!=1,p.MayCreateIn(1,a));
        Assert.Equal(slot!=0,p.MayCreateIn(0,b));
        Assert.False(p.MayCreateIn(0,[Empty(0,true),Empty(1,true)]));
        Assert.False(p.MayCreateIn(1,[Keep(0,11),Empty(1,true)]));
        Assert.False(p.MayCreateIn(1,[Keep(0,100),Keep(1,100)]));
        Assert.False(p.MayCreateIn(1,null));
        if(slot>=0)
        {
            Assert.False(new FarmingSession(p).BindCreatedSave(slot));
            Assert.False(FarmingScenario.CompletedClimbRow(p,[Keep(0,100),Keep(1,100)],slot,91));
        }
    }

}
