#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Encounter;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game;
using Xunit;
using Call = DeepDungeon.Fsd.Dalamud.Encounter.CombatActionEvidence.ActionCall;
using Hit = DeepDungeon.Fsd.Dalamud.Encounter.CombatActionEvidence.EffectReceipt;

namespace FsdInteractionChecks;

public class HohPartyTests
{
    private static readonly DateTime Now=DateTime.UnixEpoch.AddHours(1);
    private static Call Fail(int ms) => new(Now.AddMilliseconds(ms),false,ActionType.Action,16006,101,303,
        (ActionManager.UseActionMode)0,false,false,null,null,null);
    private static Call[] Attempts() => [Fail(-550), Fail(-310), Fail(-100)];
    private static PartnerSample Classify(Call[] calls,Hit[]? effects=null,bool complete=true) =>
        CombatActionEvidence.ClassifyPartner(calls,effects??[],303,202,Now.AddSeconds(-4),Now,complete);

    [Fact]
    public void FailedPartnerUsesActualRecipientNotHardTargetAndDeduplicatesLocation()
    {
        var paired=Attempts().SelectMany(c=>new[]{c with {GroundTargeted=true,At=c.At.AddTicks(-40),Mode=null}, c}).ToArray();
        var sample=Classify(paired);
        Assert.True(sample.Complete && sample.Repeated);
        Assert.Equal(101UL,sample.Target);
        Assert.Equal(3,sample.Failures);
        Assert.False(Classify(paired[..4]).Repeated);
        Assert.False(Classify(paired.Where(x=>x.GroundTargeted).ToArray()).Repeated);
        Assert.False(Classify([Fail(-20),Fail(-18),Fail(-16)]).Repeated);
        Assert.False(Classify(Attempts(),complete:false).Repeated);
        Assert.False(Classify([Fail(-4000),Fail(-310),Fail(-100)]).Repeated);
        Assert.False(Classify([Fail(-2200),Fail(-1610),Fail(-900)]).Repeated);
        Assert.False(CombatActionEvidence.ClassifyPartner(paired,[],303,202,Now.AddMilliseconds(-200),Now,true).Repeated);
        Assert.True(Classify([Fail(-3200) with {HardTargetId=404},..paired]).Repeated);
        using var evidence=new CombatActionEvidence(null);
        foreach (var c in paired)evidence.Observe(c);
        Assert.True(evidence.HasRejectedTargetedActionSince(101,Now.AddSeconds(-2)));
        Assert.False(evidence.HasRejectedTargetedActionSince(303,Now.AddSeconds(-2)));
        Assert.False(evidence.HasUnansweredTargetedActionsSince(303,Now.AddSeconds(-2)));
        Assert.False(evidence.ReadPartner(303,202,Now.AddSeconds(-2),Now).Repeated);
    }

    [Fact]
    public void NeverOverrideEnemyCastReceiptQueueSuccessChangedTargetOrBlockedMechanic()
    {
        var c=Fail(-20);
        foreach(var conflict in new[]{c with {TargetId=303,ActionId=15989},
            c with {TargetId=303,ActionId=15989,GroundTargeted=true},
            c with {ActionId=1},c with {TargetId=202},c with {HardTargetId=404},c with {TargetId=404},
            c with {ClientResult=true},c with {NewSequence=0},c with {QueuedActionId=16006},
            c with {QueuedTargetId=101},c with {BlockedByMechanic=true},c with {Mode=null},
            c with {GroundTargeted=true,ClientResult=true}, c with {Mode=(ActionManager.UseActionMode)1}})
            Assert.False(Classify([..Attempts(),conflict]).Repeated);
        var hit=new Hit(Now,202,1,16006,101,0,1,[]);
        Assert.False(Classify(Attempts(),[hit]).Repeated);
        Assert.False(Classify([Fail(-3100) with { TargetId = 303, ActionId = 15989 }, ..Attempts()]).Repeated);
        Assert.False(Classify(Attempts(),[hit with { At = Now.AddSeconds(-3), MainTargetId = 303 }]).Repeated);
        Assert.False(Classify(Attempts(),[hit with {MainTargetId=303,ActionId=15989}]).Repeated);
        Assert.True(Classify(Attempts(),[hit with {ActionType=5,ActionId=4,MainTargetId=202}]).Repeated);
        using var ev=new CombatActionEvidence(null);
        ev.Observe(c with {TargetId=303,ActionId=15989});
        Assert.True(ev.HasRejectedTargetedActionSince(303,Now.AddSeconds(-2)));
    }

    [Fact]
    public void OnlyPartyDancerAndOnlyOneBoundedDeferralPerContinuousFailure()
    {
        var plan=Plan(2,2,out _);
        Assert.True(PartnerStallGuard.Eligible(plan,38,true,true,false));
        Assert.False(PartnerStallGuard.Eligible(plan,25,true,true,false));
        Assert.False(PartnerStallGuard.Eligible(plan,38,false,true,false));
        Assert.False(PartnerStallGuard.Eligible(plan,38,true,false,false));
        Assert.False(PartnerStallGuard.Eligible(plan,38,true,true,true));
        Assert.False(PartnerStallGuard.Eligible(plan with {FixedParty=FixedPartyOptions.Disabled},38,true,true,false));
        var guard=new PartnerStallGuard();
        var sample=Classify(Attempts());
        Assert.Equal(PartnerResponse.None,guard.Observe(sample,303,false,"A",Now));
        Assert.Equal(PartnerResponse.Hold,guard.Observe(sample,303,true,"A",Now));
        Assert.Equal(PartnerResponse.Hold,guard.Observe(sample,303,true,"A",Now.AddMilliseconds(5900)));
        Assert.Equal(PartnerResponse.Reevaluate,guard.Observe(sample,303,true,"A",Now.AddSeconds(6)));
        Assert.False(guard.Holding);
        for(int i=7;i<100;i++)Assert.Equal(PartnerResponse.None,guard.Observe(sample,303,true,"A",Now.AddSeconds(i)));
        guard.Reset();
        Assert.Equal(PartnerResponse.Hold,guard.Observe(sample,303,true,"A",Now));
        Assert.Equal(PartnerResponse.Released,guard.Observe(default,303,false,"A",Now));
        Assert.Equal(PartnerResponse.Hold,guard.Observe(sample,303,true,"A",Now));
        Assert.Equal(PartnerResponse.Released,guard.Observe(sample,303,true,"B",Now));
        Assert.Equal(PartnerResponse.Hold,guard.Observe(sample,303,true,"A",Now));
        Assert.Equal(PartnerResponse.Released,guard.Observe(sample,304,true,"A",Now));
        Assert.Equal(PartnerResponse.Hold,guard.Observe(sample,303,true,"A",Now));
        Assert.Equal(PartnerResponse.Released,guard.Observe(sample with {Target=405},303,true,"A",Now));
    }

    private static FarmingPlan Plan(uint dungeon, int size, out TeamRoster member)
    {
        var ids=Enumerable.Range(1,size).Select(i=>(ulong)i).ToArray();
        Assert.True(TeamRoster.TryAssign(ids,2,1,FixedPartyRole.Member,out member,out _));
        return new FarmingPlan(FarmingMode.DeepProgression,SaveUse.Create,1,1,false,false,true,true,false)
        {
            DungeonId=dungeon,FixedParty=new(true,FixedPartyRole.Member),TeamRoster=member.Key,
            MemberCount=member.Count,MemberIndex=member.Index
        };
    }

    [Theory, MemberData(nameof(PartyContinuationTests.Matrix),MemberType=typeof(PartyContinuationTests))]
    public void VerifiedLeaderWrongFloorIsDisplayOnly(uint area,int size,bool auto)
    {
        var plan=Plan(area,size,out var roster);
        const string nonce="4411223344";
        var session=new FarmingSession(plan);
        Assert.Equal("new",TeamLobbyStatus.Source(session));
        Assert.True(TeamLobbyStatus.FromLeader(1,2,roster,plan));
        Assert.False(TeamLobbyStatus.FromLeader(2,2,roster,plan));
        Assert.False(TeamLobbyStatus.FromLeader(3,2,roster,plan));
        Assert.False(TeamLobbyStatus.FromLeader(1,2,roster with {Key="other"},plan));
        foreach(var (local,remote) in new[]{(1,11),(11,1),(11,21),(21,11)})
        {
            string wrong=TeamLobby.Prefix(plan,remote)+"P:"+nonce+"]";
            string right=TeamLobby.Prefix(plan,local)+"P:"+nonce+"]";
            Assert.Null(TeamLobbyChat.ReadPayload(wrong,TeamLobby.Prefix(plan,local),'P'));
            Assert.True(TeamLobbyStatus.OtherFloor(wrong,plan,local,out int observed));
            Assert.Equal(remote,observed);
            Assert.False(TeamLobbyStatus.OtherFloor(right,plan,local,out _));
            Assert.Equal("P:"+nonce,TeamLobbyChat.ReadPayload(right,TeamLobby.Prefix(plan,local),'P'));
            Assert.False(TeamLobbyStatus.OtherFloor(wrong.Replace("P:","R:"),plan,local,out _));
            Assert.False(TeamLobbyStatus.OtherFloor(wrong.Replace(nonce,"*411223344"),plan,local,out _));
            Assert.False(TeamLobbyStatus.OtherFloor(wrong,plan with {DungeonId=area==1?2u:1u},local,out _));
            Assert.False(TeamLobbyStatus.OtherFloor(wrong,plan with {Mode=FarmingMode.Hoard},local,out _));
            Assert.False(TeamLobbyStatus.OtherFloor(wrong,plan with {TeamRoster=new string('0',64)},local,out _));
            Assert.False(TeamLobbyStatus.OtherFloor(wrong,plan with {FixedParty=new(true,FixedPartyRole.Leader)},local,out _));
            var waiting=TeamLobbyStatus.Waiting(local,true,0,size-1,null);
            Assert.Contains(local.ToString(),waiting);
            Assert.DoesNotContain(nonce,waiting);
            Assert.DoesNotContain(nonce,TeamLobbyStatus.Mismatch(remote,local));
        }
        Assert.Equal(-1,session.OwnedSlot);
        Assert.Equal(1,session.NextFloor);
        Assert.Equal(180,TeamLobby.LobbyTimeout(false,auto).TotalSeconds);
        Assert.Null(TeamLobbyStatus.Age(default,Now.AddSeconds(182)));
        Assert.Equal(8,TeamLobbyStatus.Age(Now,Now.AddSeconds(8)));
        Assert.True(TeamLobby.ChallengeCurrent(Now,Now.AddSeconds(8)));
        Assert.False(TeamLobby.ChallengeCurrent(Now,Now.AddSeconds(12)));
        session.BindCreatedSave(1);
        session.CompleteAttempt(new(false,11,false,false,""),0);
        Assert.Equal("continued",TeamLobbyStatus.Source(session));
        Assert.False(TeamLobbyStatus.OtherFloor(TeamLobby.Prefix(plan,11)+"P:"+nonce+"]",plan,session.NextFloor,out _));
        var checkpoint=new FarmingSession(plan);
        checkpoint.RestoreCheckpoint(new(1,false,11,"11F","DNC"),0,2,()=>null,_=>{});
        Assert.Equal("resume",TeamLobbyStatus.Source(checkpoint));
        Assert.Equal(11,checkpoint.NextFloor);
        Assert.Equal(1,checkpoint.OwnedSlot);
    }
}
