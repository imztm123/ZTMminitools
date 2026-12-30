#nullable enable
using System;
using System.Linq;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class PartyRushTests
{
    [Theory, MemberData(nameof(PartyContinuationTests.Matrix),MemberType=typeof(PartyContinuationTests))]
    public void HighestEntranceThroughNextSetToSummit(uint area,int size,bool auto)
    {
        int first=area switch {1=>51,4=>71,_=>21};
        int end=area==1 ? 200 : 100;
        Assert.Equal(first,FarmingPlan.SummitEntry(area));
        var members=Enumerable.Range(1,size).Select(i=>(ulong)i).ToArray();
        string? sharedPrefix=null;
        foreach (var role in new[]{FixedPartyRole.Leader,FixedPartyRole.Member})
        {
            var cfg=new FsdSettings {AutoTravelToEntrance=auto,Farming=new FarmingSettings {
                Mode=FarmingMode.DeepProgression,DungeonId=area,TeamEnabled=true,SummitRole=role,SummitRush=true}};
            var f=cfg.Farming;
            Assert.True(f.IsRush(f.Mode));
            Assert.False(f.AllowPalaceSilver(f.Mode));
            var party=f.PartyFor(f.Mode);
            Assert.True(party.Enabled);
            Assert.True(TeamRoster.TryAssign(members,role==FixedPartyRole.Leader?1UL:2UL,1,role,out var roster,out _));
            var targets=TeamPolicy.Targets(f.Mode,role);
            Assert.True(FarmingPlan.TryCreateForRun(f.Mode,SaveUse.Create,first,1,false,
                targets.Hoard,targets.Gold,targets.Silver,targets.Bronze,out var created,out var reason,area,true),reason);
            var plan=created! with {FixedParty=party,TeamRoster=roster.Key,MemberIndex=roster.Index,MemberCount=roster.Count};
            Assert.True(plan.IsTeam);
            Assert.Equal("组队快速登顶",plan.DisplayName);
            Assert.Equal(role==FixedPartyRole.Member,plan.TeamMember);
            Assert.Equal(8,StrategyBook.ModeKey(plan.Mode,plan.IsTeam,plan.SummitRush));
            Assert.True(EntranceRouteState.Applies(plan,false));
            Assert.True(ProgressionPauseResumePolicy.Validate(plan,cfg).IsCompatible);
            string prefix=TeamLobby.Prefix(plan,first);
            if(sharedPrefix!=null) Assert.Equal(sharedPrefix,prefix);
            sharedPrefix=prefix;
            var regular=plan with {SummitRush=false,StartFloor=1};
            string normal=TeamLobby.Prefix(regular,first);
            Assert.NotEqual(prefix,normal);
            Assert.Equal($"[DDHT:{area}:3:{first}:{plan.TeamRoster[..10]}:",normal);
            Assert.Null(TeamLobbyChat.ReadPayload(normal+"P:0123456789]",prefix,'P'));
            Assert.Null(TeamLobbyChat.ReadPayload(prefix+"R:0123456789]",normal,'R'));
            Assert.Equal("P:0123456789",TeamLobbyChat.ReadPayload(prefix+"P:0123456789]",prefix,'P'));
            Assert.False(TeamLobbyStatus.OtherFloor(normal+"P:0123456789]",plan,first+10,out _));
            if(plan.TeamMember)
                Assert.True(TeamLobbyStatus.OtherFloor(prefix+"P:0123456789]",plan,first+10,out _));
            var session=new FarmingSession(plan);
            var failed=FarmingSessionPolicy.Decide(plan,new(first,false,true,false,false));
            Assert.False(failed.DeleteOwnedSave || failed.CountCycle || failed.RecoverFailure);
            Assert.NotEmpty(failed.Error);
            if (plan.TeamMember)
            {
                var rows=new SaveSlotSnapshot[]{new(0,false,first+10,"continue","MCH"),new(1,true,0,"empty")};
                Assert.True(MemberSaveCheck.TryBind(session,rows,[0,1],first,first+10,false,out _));
            }
            else Assert.True(session.BindCreatedSave(0));
            for(int floor=first;floor<end;floor+=10)
            {
                Assert.Equal(floor,session.NextFloor);
                var result=new FarmingAttemptResult(floor,true,false,false,false);
                var decision=FarmingSessionPolicy.Decide(plan,result);
                Assert.Empty(decision.Error);
                Assert.False(decision.DeleteOwnedSave);
                Assert.Equal(floor==end-9,decision.CountCycle);
                session.CompleteAttempt(result,decision,0);
                Assert.Equal(0,session.OwnedSlot);
            }
            f.SummitRush=false;
            Assert.False(ProgressionPauseResumePolicy.Validate(plan,cfg).IsCompatible);
            f.SummitRush=true;
            f.SummitRole=role==FixedPartyRole.Leader?FixedPartyRole.Member:FixedPartyRole.Leader;
            Assert.False(ProgressionPauseResumePolicy.Validate(plan,cfg).IsCompatible);
        }
    }

    [Fact]
    public void PartyRushKeepsPersonalOptionsAndOtherModesIndependent()
    {
        var cfg=new FsdSettings {Farming=new FarmingSettings {Mode=FarmingMode.DeepProgression,DungeonId=1,SummitRush=true}};
        var f=cfg.Farming;
        var personal=f.GetPreferences(cfg);
        personal.Cycles=17;
        f.TeamEnabled=true;
        var fast=f.GetPreferences(cfg);
        Assert.NotSame(personal,fast);
        Assert.True(fast.OpenSilver);
        fast.Cycles=1;
        f.SummitRush=false;
        Assert.NotSame(fast,f.GetPreferences(cfg));
        Assert.False(f.IsRush(f.Mode));
        Assert.Equal(8,StrategyBook.ModeKey(f.Mode,true,false));
        f.TeamEnabled=false;
        f.SummitRush=true;
        Assert.Equal(17,f.GetPreferences(cfg).Cycles);
        Assert.Equal(6,StrategyBook.ModeKey(f.Mode,false,true));
        Assert.False(f.IsRush(FarmingMode.Hoard));
        Assert.False(f.IsRush(FarmingMode.SpeedLeveling));
    }
}
