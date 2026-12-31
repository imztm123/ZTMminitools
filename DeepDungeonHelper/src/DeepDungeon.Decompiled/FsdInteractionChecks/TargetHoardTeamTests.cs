#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class TargetHoardTeamTests
{
    private static readonly (ulong Actor,uint Job) Me=(77,31);
    private static SaveSlotSnapshot Empty(int index,bool fingerprint=true) =>
        new(index,true,0,"Start from floor 1") { RowFingerprint=fingerprint?"empty"+index:null };
    private static SaveSlotSnapshot Row(int floor,int index=0) =>
        new(index,false,floor,"Floor "+floor,"MCH") {RowFingerprint="loaded"+index};
    private static FarmingSession Team(bool member,uint item=47105,int count=6) =>
        new(TargetHoardTests.Plan(4,item,count) with {
            FixedParty=new(true,member?FixedPartyRole.Member:FixedPartyRole.Leader),
            BandedEnabled=!member,MemberIndex=member?0:-1,MemberCount=1,TeamRoster="ABCDEF123456" });

    [Fact]
    public void Leader_announces_but_does_not_authorize_entry_or_save_actions()
    {
        var leader=Team(false);
        var member=Team(true,47106,88);
        var send=new TargetHoardParty(leader,false);
        var join=new TargetHoardParty(member,false);
        Assert.NotEqual(TeamLobby.Prefix(leader.Plan,51),send.Prefix(51));
        Assert.Equal(send.Prefix(51),join.Prefix(71));
        string line=send.Extend(send.Prefix(51)+"P:0123456789]");
        Assert.True(join.Split(ref line,out var offer));
        Assert.Equal("P:0123456789",TeamLobbyChat.ReadPayload(line,join.Prefix(71)));
        Assert.False(join.Agree(0,offer));
        Assert.False(join.Agree(1,offer with { Sets=4 }));
        Assert.False(member.PlanConfirmed);
        Assert.True(join.Agree(1,offer));
        Assert.True(member.PlanConfirmed);
        Assert.Equal(leader.Plan.Target,member.Plan.Target);
        Assert.Equal(51,member.NextFloor);
        Assert.Equal(-1,member.OwnedSlot);
        Assert.Null(CreatedSaveProof.Get(member));
        Assert.False(join.Agree(1,offer with { Goal=new(47106,6,0) }));
        var finish=new TargetHoardParty(member,true);
        Assert.NotEqual(finish.Prefix(51),join.Prefix(51));
        string reply=finish.Extend(finish.Prefix(51)+"R:0123456789]");
        Assert.True(send.Split(ref reply,out var response));
        Assert.Null(TeamLobbyChat.ReadPayload(reply,send.Prefix(51)));
        Assert.False(send.Agree(2,response with { Received=1 }));
    }

    [Theory]
    [InlineData("47105.1.0.0.0.0.45")]
    [InlineData("47105.1.2.0.0.0.1")]
    [InlineData("47105.1.0.0.1.0.1")]
    [InlineData("47105.1.0.0.0.0.128")]
    [InlineData("47105.1.0.0.0.0.0")]
    [InlineData("47105.1.0.0.0.0.-1")]
    [InlineData("47105.1.0.0.0.0.01")]
    [InlineData("23225.1.0.0.0.0.1")]
    [InlineData("47105.1.*.0.0.0.1")]
    public void Reject_corrupt_foreign_or_incompatible_offers(string invalid)
    {
        if(invalid=="47105.1.0.0.0.0.45") Assert.True(HoardOffer.TryRead(invalid,4,out _));
        else Assert.False(HoardOffer.TryRead(invalid,4,out _));
    }

    [Fact]
    public void Common_floor_is_the_highest_in_the_intersection_even_with_non_contiguous_unlocks()
    {
        var team=Team(false);
        var group=new TargetHoardParty(team,false);
        var band=team.Plan.TargetBand!;
        var offer=new HoardOffer(team.Plan.Target!,0,0,0,band.EntryMask);
        Assert.True(group.Agree(2,offer));
        Assert.Equal(51,band.Highest(group.SharedMask));
        Assert.True(group.Agree(3,offer with { Mask=TargetHoardParty.ClearedMask(band,f=>f<=30) }));
        Assert.Equal(31,band.Highest(group.SharedMask));
        Assert.True(group.Agree(4,offer with { Mask=HoardBand.Bit(21)|HoardBand.Bit(51) }));
        Assert.Equal(21,band.Highest(group.SharedMask));
        Assert.Equal(21,band.Highest(group.SharedMask & ~HoardBand.Bit(1)));
        Assert.False(team.SelectEntrance(71));
        Assert.True(team.SelectEntrance(21));
        Assert.True(team.BindCreatedSave(0));
        Assert.False(team.SelectEntrance(51));
        Assert.NotEqual(group.Prefix(21),new TargetHoardParty(Team(false),false).Prefix(21));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Party_uses_speed_only_before_tier_and_never_gives_members_shared_item_authority(bool member)
    {
        var run=Team(member);
        var speed=run.Plan.ForSet(21,new(false,true,false,true));
        var hunt=run.Plan.ForSet(31,default);
        Assert.True(speed.IsTeam && hunt.IsTeam);
        Assert.Equal(member,speed.TeamMember);
        Assert.Equal(member,hunt.TeamMember);
        Assert.Equal(9,StrategyBook.ModeKey(speed.Mode,true,false));
        Assert.Equal(7,StrategyBook.ModeKey(hunt.Mode,true,false));
        var rush=FloorWorkPolicyBuilder.Build(speed,new RunOptions{OpenGold=true,OpenBronze=true});
        var huntWork=FloorWorkPolicyBuilder.Build(hunt,new RunOptions());
        Assert.False(rush.SearchHoard || rush.TreasureLeader);
        Assert.Equal(!member,rush.OpenGold);
        Assert.Equal(!member,huntWork.TreasureLeader);
        Assert.Equal(member,huntWork.HarvestChests);
        Assert.Equal(!member,FixedPartyItemPolicy.AllowsAutomaticFloorItems(speed.FixedParty));
        Assert.Equal(!member,FixedPartyItemPolicy.AllowsAutomaticFloorItems(hunt.FixedParty));
    }

    [Fact]
    public void Empty_slot_receipt_does_not_accept_an_unverified_or_foreign_source()
    {
        SaveSlotSnapshot[] rows=[Empty(0,false),Empty(1,false)];
        CreatedSaveProof? Make(bool sent=true,bool strict=false) =>
            CreatedSaveProof.ForTarget(4,0,51,Me.Actor,Me.Job,rows,sent,strict);
        Assert.Null(Make(false));
        Assert.Null(Make(true,true));
        Assert.Null(CreatedSaveProof.AfterSelection(4,0,51,77,31,rows,true));
        var ticket=Make()!;
        Assert.NotNull(ticket);
        Assert.False(ticket.SelectNewFloor(71,HoardBand.Bit(51)));
        Assert.True(ticket.SelectNewFloor(31,HoardBand.Bit(31)));
        Assert.False(ticket.ConfirmDuty(4,31,(44,31),true));
        Assert.False(ticket.ConfirmDuty(4,51,Me,true));
        Assert.True(ticket.ConfirmDuty(4,31,Me,true));
        Assert.False(ticket.SelectNewFloor(51,HoardBand.Bit(51)));
        rows[0]=Row(41);
        Assert.Null(Make());
        Assert.True(ticket.Continue(41,rows,Me,false));
        Assert.False(ticket.Continue(51,rows,Me,false));
        Assert.False(ticket.Continue(41,rows,(77,38),true));
        rows[1]=Row(81,1);
        Assert.False(ticket.Continue(41,rows,Me,true));
    }

    [Theory]
    [InlineData(1,16173,191,200)]
    [InlineData(2,23225,91,100)]
    [InlineData(3,38947,91,100)]
    [InlineData(4,47106,91,100)]
    public void Summit_requires_new_save_chain_verified_reward_selectable_row_and_correct_sibling(uint area,uint item,int lastEntry,int summit)
    {
        var run=new FarmingSession(TargetHoardTests.Plan(area,item));
        Assert.True(run.BindCreatedSave(0));
        SaveSlotSnapshot[] rows=[Empty(0),Row(21,1)];
        int entry=run.Plan.StartFloor;
        var ticket=CreatedSaveProof.ForTarget(area,0,entry,Me.Actor,Me.Job,rows,true,true)!;
        Assert.True(ticket.ConfirmDuty(area,entry,Me,true));
        CreatedSaveProof.Remember(run,ticket);
        while(entry<lastEntry)
        {
            Assert.False(ticket.PermitSummit(run,true));
            rows[0]=Row(entry+10);
            Assert.False(TargetHoard.ValidCompletionRow(run.Plan,rows,0,entry));
            Assert.True(ticket.Continue(entry+10,rows,Me,true));
            entry+=10;
            Assert.True(ticket.ConfirmDuty(area,entry,Me,true));
        }
        rows[0]=Row(summit) with {Enterable=false,CompletedSelectable=true};
        Assert.True(TargetHoard.ValidCompletionRow(run.Plan,rows,0,lastEntry));
        Assert.False(ticket.PermitSummit(run,false));
        Assert.False(ticket.CanSelect(area,0,rows,Me));
        Assert.True(ticket.PermitSummit(run,true));
        Assert.True(ticket.CanSelect(area,0,rows,Me));
        Assert.False(ticket.CanSelect(area,0,rows,(77,38)));
        rows[0]=rows[0] with {CompletedSelectable=false};
        Assert.False(ticket.CanSelect(area,0,rows,Me));
        rows[0]=Row(summit);
        rows[1]=Empty(1);
        Assert.False(ticket.CanSelect(area,0,rows,Me));
    }

    [Fact]
    public void Intermediate_or_mismatched_save_does_not_authorize_reset()
    {
        var plan=TargetHoardTests.Plan(4,47105);
        SaveSlotSnapshot[] rows=[Row(71),Empty(1)];
        Assert.True(TargetHoard.ValidCompletionRow(plan,rows,0,61));
        Assert.False(TargetHoard.ValidCompletionRow(plan,rows,0,51));
        Assert.False(TargetHoard.ValidCompletionRow(plan,rows,1,61));
        rows[0]=Row(61);
        Assert.False(TargetHoard.ValidCompletionRow(plan,rows,0,61));
        rows[0]=Row(71) with {Enterable=false};
        Assert.False(TargetHoard.ValidCompletionRow(plan,rows,0,61));
    }

    [Fact]
    public void Receipt_commit_requires_a_current_leader_echo_and_a_matching_route()
    {
        const string nonce="012340abc9";
        var now=DateTime.UtcNow;
        var run=Team(false);
        var barrier=new TargetHoardParty(run,true);
        string pending=barrier.Prefix(61);
        string commit=TargetHoardParty.CommitPrefix(pending);
        var line=barrier.Extend(commit+"P:"+nonce+"]",true);
        Assert.True(barrier.Split(ref line,out var offer));
        Assert.Equal(run.Plan.Target,offer.Goal);
        Assert.Null(TeamLobbyChat.ReadPayload(line,pending));
        string? payload=TeamLobbyChat.ReadPayload(line,commit);
        Assert.True(TargetHoardParty.CanCommit(nonce,now,payload,now.AddSeconds(1)));
        Assert.False(TargetHoardParty.CanCommit(null,now,payload,now));
        Assert.False(TargetHoardParty.CanCommit(nonce,now,payload,now.AddSeconds(19)));
        Assert.False(TargetHoardParty.CanCommit(nonce,now,payload,now.AddSeconds(-1)));
        Assert.False(TargetHoardParty.CanCommit(nonce,now,"P:112340abc9",now));
        Assert.False(TargetHoardParty.CanCommit(nonce,now,"R:"+nonce,now));
        Assert.False(TargetHoardParty.CanCommit(nonce,now,null,now));
        Assert.False(barrier.Agree(7,offer with {Mask=0}));
        Assert.False(barrier.Agree(7,offer with {Mask=128}));
    }

    [Fact]
    public void Evaluate_all_2640_ordered_unlock_profiles_for_one_to_four_people()
    {
        int profiles=0;
        foreach(uint area in new uint[]{1,2,3,4})
        foreach(var b in HoardBand.For(area))
        {
            int[] entries=SpeedLevelingPolicy.GetEntryFloors(area).ToArray();
            for (int size=1;size<=4;size++)
            for (int code=0;code<(int)Math.Pow(entries.Length,size);code++)
            {
                int joint=b.EntryMask,limit=b.Last,n=code;
                for(int member=0;member<size;member++)
                {
                    int rank=n%entries.Length;
                    n/=entries.Length;
                    limit=Math.Min(limit,entries[rank]);
                    joint&=entries.Take(rank+1).Aggregate(0,(mask,floor)=>mask | HoardBand.Bit(floor));
                }
                int start=b.Highest(joint);
                Assert.Equal(entries.Last(x=>x<=limit),start);
                Assert.True(start<=b.Last && b.ValidSet(start));
                profiles++;
            }
        }
        Assert.Equal(2640,profiles);
    }

    [Theory]
    [InlineData(1,16172,50,51)]
    [InlineData(2,23225,30,21)]
    [InlineData(3,38946,30,21)]
    [InlineData(4,47104,70,21)]
    [InlineData(4,47105,70,51)]
    [InlineData(4,47106,70,71)]
    [InlineData(4,47106,30,31)]
    public void Only_unlocked_eligible_entry_levels_are_advertised(uint area,uint item,int last,int expected)
    {
        var band=HoardBand.Find(area,item)!;
        int mask=TargetHoardParty.ClearedMask(band,end=>end<=last);
        Assert.Equal(expected,band.Highest(mask));
        Assert.Equal(1,band.Highest(TargetHoardParty.ClearedMask(band,_=>false)));
    }

    [Fact]
    public void First_member_bind_must_match_only_one_new_slot_then_resume_verified_chain()
    {
        var session=Team(true);
        Assert.True(session.AcceptLeaderGoal(new(47105,7,0)));
        Assert.True(session.CheckOwner(Me));
        Assert.False(session.CheckOwner((Me.Actor,38)));
        Assert.False(session.CheckOwner((234,31)));
        Assert.True(session.SelectEntrance(31));
        var occupied=new[]{Row(41),Row(41,1)};
        Assert.False(MemberSaveCheck.TryBind(session,occupied,[0,1],31,41,false,out _));
        Assert.Equal(-1,session.OwnedSlot);
        Assert.True(MemberSaveCheck.TryBind(session,occupied,[0],31,41,false,out _));
        Assert.Equal(0,session.OwnedSlot);
        var receipt=CreatedSaveProof.ForTarget(4,0,31,77,31,[Empty(0),Row(41,1)],true,true)!;
        Assert.True(receipt.ConfirmDuty(4,31,Me,true));
        CreatedSaveProof.Remember(session,receipt);
        Assert.True(CreatedSaveProof.CanPollCleanup(session,null));
        Assert.True(receipt.Continue(41,occupied,Me,true));
        Assert.False(CreatedSaveProof.CanPollCleanup(session,null));
        Assert.True(receipt.ConfirmDuty(4,41,Me,true));
        Assert.False(receipt.Continue(51,[Row(51) with {Identity="other"},occupied[1]],Me,true));
        Assert.False(receipt.Continue(51,[Row(51),occupied[1] with {RowFingerprint="changed"}],Me,true));
        Assert.True(receipt.Continue(51,[Row(51),occupied[1]],Me,true));
        Assert.True(receipt.ConfirmDuty(4,51,Me,true));
        receipt.Consume();
        Assert.False(CreatedSaveProof.CanPollCleanup(session,null));
    }


    [Fact]
    public void Pause_keeps_the_exact_source_and_refuses_same_floor_replacements()
    {
        var session=Team(false);
        Assert.True(session.CheckOwner(Me));
        Assert.True(session.BindCreatedSave(0));
        var pending=Row(61);
        var source=session.PrepareSource(61);
        Assert.True(source.Observe([pending,Empty(1)],out _,out _));
        source.PinCheckpoint(pending);
        var good=new FarmingAttemptResult(51,true,false,false,false);
        session.CompleteAttempt(good,FarmingSessionPolicy.Decide(session.Plan,good),2);
        Assert.Equal(61,session.NextFloor);
        Assert.False(session.PrepareSource().Observe([pending with {RowFingerprint="changed"},Empty(1)],out _,out _));
        Assert.False(session.PrepareSource().Observe([Empty(0),Row(61,1)],out _,out _));
        Assert.True(session.PrepareSource().Observe([pending,Empty(1)],out _,out _));
        session.Source.ReleaseCheckpointPin();
        Assert.False(session.Source.RequireCheckpointMatch);
    }

    [Fact]
    public void A_target_receipt_cannot_start_from_an_arbitrary_interior_floor()
    {
        Assert.Null(CreatedSaveProof.ForTarget(2,0,61,Me.Actor,Me.Job,[Empty(0),Empty(1)],true,true));
        Assert.Null(CreatedSaveProof.ForTarget(4,0,71,Me.Actor,Me.Job,
            [Empty(0),Empty(1) with {Progress=""}],true,true));
        Assert.False(Team(true).SelectEntrance(51));
    }

    [Fact]
    public void Two_real_settlements_then_a_new_route_dont_recount_inventory()
    {
        var run=Team(false,47105,6);
        foreach (var (entry,baseline,earned,expected) in new[]{(51,100,3,3),(61,103,2,5),(51,75,1,6)})
        {
            if (run.OwnedSlot<0) Assert.True(run.BindCreatedSave(0));
            var s=new TargetHoardMeter();
            s.Bind(47105,baseline);
            s.Observe(earned);
            s.Sample(47105,baseline+earned,10);
            Assert.Equal(SackCheck.Confirmed,s.Sample(47105,baseline+earned,1900));
            Assert.True(run.Credit(entry,s));
            Assert.Equal(expected,run.SacksReceived);
            if (run.ReachedSacks) break;
            var result=new FarmingAttemptResult(entry,true,false,false,false);
            var decision=FarmingSessionPolicy.Decide(run.Plan,result);
            if(decision.DeleteOwnedSave) run.ConfirmOwnedSaveDeleted();
            run.CompleteAttempt(result,decision,999);
        }
        Assert.True(run.ReachedSacks);
        Assert.Equal(1,run.DirectedRounds);
        Assert.Equal(2,run.DirectedSets);
        Assert.Equal(0,run.OwnedSlot);
        Assert.True(RunHost.IsCompletedStop("target-hoard-complete",new MultiLoopDriver(1,true)));
        Assert.Equal(RunNotificationKind.AllLoopsCompleted,RunNotificationPolicy.ClassifyStop(
            "target-hoard-complete","UpdateFsdMode",false,false,true,false));
    }

}
