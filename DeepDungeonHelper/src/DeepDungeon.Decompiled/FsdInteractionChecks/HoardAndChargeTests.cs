#nullable enable
using System;
using System.Linq;
using System.Numerics;
using BossMod;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using MasterPlayer.MechanicRuntime;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using Xunit;

namespace FsdInteractionChecks;

public class HoardAndChargeTests
{
    private static readonly DateTime Now = DateTime.UnixEpoch;
    private static readonly FarmingPlan Hoard = new(FarmingMode.Hoard,SaveUse.Create,21,4,false,true,false,false,false)
        { FixedParty=new(true,FixedPartyRole.Leader) };
    private static EncounterPlanningSnapshot Chimera(double seconds=0) =>
        new(1103,100,15772,Now.AddSeconds(seconds),new(-298.97003f,0,-291.00488f),6,true,false,
            new(-300,-300),new ArenaBoundsCircle(19.5f),[],[],[],[]);

    [Fact]
    public void Leader_only_gets_quota_after_success_and_before_unlock()
    {
        var lead = FloorWorkPolicyBuilder.Build(Hoard,default!);
        Assert.False(lead.LeaderCanClear(false,false));
        Assert.False(lead.LeaderCanClear(true,true));
        Assert.True(lead.LeaderCanClear(true,false));
        Assert.True(ObjectiveSiteDriver.QuotaFallbackAllowedAfterHoardAbandon(false,false,true,
            lead.LeaderCanClear(true,false),false));
        Assert.False(ObjectiveSiteDriver.QuotaFallbackAllowedAfterHoardAbandon(false,false,false,true,false));
        var member = FloorWorkPolicyBuilder.Build(Hoard with {FixedParty=new(true,FixedPartyRole.Member)},default!);
        Assert.False(member.LeaderCanClear(true,false));
        Assert.True(member.HarvestChests);
    }

    [Fact]
    public void Hoard_pause_honors_final_loop_and_can_be_cancelled_or_retried()
    {
        foreach(var plan in new[]{Hoard,Hoard with { FixedParty=FixedPartyOptions.Disabled }})
        {
            var session=new FarmingSession(plan);
            int calls=0;
            session.PauseHoard=(n,total,inf)=>{Assert.Equal(2,n); Assert.Equal(4,total); calls++;};
            Assert.False(session.TryPauseHoard(false,false,2,4,false));
            Assert.False(session.TryPauseHoard(true,false,4,4,false));
            Assert.True(session.TryPauseHoard(true,false,2,4,false));
            Assert.False(session.TryPauseHoard(true,false,2,4,false));
            session.PauseHoard=(_,_,_)=>calls++;
            Assert.True(session.TryPauseHoard(false,true,2,1,true));
            Assert.Equal(2,calls);
        }
    }

    [Fact]
    public void Petrification_and_hard_locks_only_block_short_recovery()
    {
        foreach(uint id in new uint[]{1,610,1511,3007,4445,4891,437,1417,4537,5058,2,3,4,66,487,625,3421})
        {
            Assert.True(CombatPositionRecoveryController.IsTemporaryActionLock(id,9));
            Assert.False(CombatPositionRecoveryController.IsTemporaryActionLock(id,0));
            Assert.False(CombatPositionRecoveryController.IsTemporaryActionLock(id,1800));
        }
        foreach(uint id in new uint[]{1060,1092,1359,1628,17,13})
            Assert.False(CombatPositionRecoveryController.IsTemporaryActionLock(id,10));
    }

    [Theory]
    [InlineData(31855u,true)]
    [InlineData(31856u,false)]
    public void Log_032432_self_charge_moves_then_follows_new_boss_position(uint cast,bool ramFirst)
    {
        var adapter = new ChimeraChargeHints();
        var s=adapter.Update(Chimera(),cast,4.69f,10,10,[]);
        Vector2 start = new(-299.6776f,-282.49167f), boss = new(s.BossPosition.X,s.BossPosition.Z);
        Assert.InRange(Vector2.Distance(start,boss),8.53f,8.56f);
        var request=new NavigationRequest(Now,start,boss,31,6,null,s);
        var planner=new NavigationPlanner();
        var route=planner.Plan(request,default);
        for(int i=0;i<6 && route.PredictedHits>0;i++)
        {
            request=request with { Now=request.Now.AddMilliseconds(100) };
            route=planner.Plan(request,default);
        }
        Assert.Equal(0,route.PredictedHits);
        Assert.Equal(EncounterRouteKind.Ready,route.Kind);
        Assert.True(route.Points.Any(p=>Vector2.Distance(p.Position,boss)>15),route.Reason);
        adapter.Effect(100,15772,cast,Now.AddSeconds(4.7));
        var moved = Chimera(5) with { BossPosition=new(-310,0,-305) };
        var voices=adapter.Update(moved,0,0,0,10,[]);
        Assert.Equal(2,voices.Hazards.Length);
        var inside = new WPos(-307,-305);
        var outside = new WPos(-299,-305);
        Assert.Equal(ramFirst,voices.Hazards[0].Shape.Contains(inside));
        Assert.Equal(!ramFirst,voices.Hazards[0].Shape.Contains(outside));
        Assert.Equal(!ramFirst,voices.Hazards[1].Shape.Contains(inside));
        adapter.Effect(101,9020,ramFirst ? 32807u : 32806u,Now.AddSeconds(7));
        Assert.Single(adapter.Update(moved with {CapturedAt=Now.AddSeconds(7.1)},0,0,0,10,[]).Hazards);
        adapter.Effect(101,9020,ramFirst ? 31853u : 31854u,Now.AddSeconds(10));
        Assert.Empty(adapter.Update(Chimera(10),0,0,0,10,[]).Hazards);
    }

    [Fact]
    public void Lost_action_effects_use_timing_and_never_stick_into_new_cast()
    {
        var adapter=new ChimeraChargeHints();
        var s=Chimera();
        var charge=adapter.Update(s,31855,4.69f,0,10,[],tether:true);
        Assert.Single(charge.Hazards);
        var original = new EncounterHazard(new SDCircle(new(-312,-301),3),Now.AddSeconds(6),EncounterHazardKind.Impact);
        var start=Chimera(4.7) with { Hazards=[original] };
        var follow=adapter.Update(start,0,0,0,10,[],model:4);
        Assert.Contains(original,follow.Hazards);
        Assert.Equal(3,follow.Hazards.Length);
        Assert.IsType<SDDonut>(Assert.Single(adapter.Update(Chimera(7.5),0,0,0,10,[]).Hazards).Shape);
        Assert.Empty(adapter.Update(Chimera(11),0,0,0,10,[]).Hazards);
        Assert.Empty(adapter.Update(Chimera(12),31856,4,99,10,[]).Hazards);
    }

    [Fact]
    public void Predicted_local_damage_without_zone_only_applies_to_known_charge()
    {
        var a=new ChimeraChargeHints();
        var s=Chimera();
        var hint=new AIHints.DamagePrediction(new BitMask(1),Now.AddSeconds(5));
        Assert.Same(s,a.Update(s,0,5,0,10,[hint]));
        Assert.Same(s,a.Update(s,31855,5,11,10,[hint]));
        Assert.Single(a.Update(s,31855,5,0,10,[hint]).Hazards);
        Assert.Empty(a.Update(Chimera(1),0,0,0,10,[]).Hazards);
        Assert.Empty(a.Update(Chimera(5),0,0,0,10,[]).Hazards);
        Assert.Single(a.Update(s,31855,5,10,10,[]).Hazards);
        Assert.Empty(a.Update(Chimera(5) with {EncounterId=101},0,0,0,10,[]).Hazards);
    }

    [Theory]
    [InlineData(31851u)]
    [InlineData(31852u)]
    public void Songs_keeps_native_donut_and_circle(uint cast)
    {
        var a=new ChimeraChargeHints();
        var s=Chimera() with { Hazards=[
            new(new SDCircle(new(-300,-300),9),Now.AddSeconds(2),EncounterHazardKind.Impact),
            new(new SDDonut(new(-300,-300),8,40),Now.AddSeconds(5),EncounterHazardKind.Impact)] };
        Assert.Same(s,a.Update(s,cast,2,10,10,[]));
    }

    [Fact]
    public void Onra_keeps_orbit_and_only_suppresses_speed_during_combat()
    {
        Assert.True(DeepDungeonBossPolicy.UsesSpin(2,90,FarmingMode.DeepProgression));
        var s = new DeepDungeonStateSnapshot(true,true,true,2,90,DeepDungeonFloorKind.Boss,false,1);
        Assert.False(BossKiteSpeedPauseBridge.SuppressOrbitSpeed(s,false,true));
        Assert.True(BossKiteSpeedPauseBridge.SuppressOrbitSpeed(s,true,true));
        Assert.False(BossKiteSpeedPauseBridge.SuppressOrbitSpeed(s,true,false));
        Assert.True(BossKiteSpeedPauseBridge.SuppressOrbitSpeed(s with { DungeonId=1,Floor=80 },true,true));
        Assert.False(BossKiteSpeedPauseBridge.SuppressOrbitSpeed(s with { IsInDuty=false },true,true));
        Assert.False(BossKiteSpeedPauseBridge.SuppressOrbitSpeed(s with { IsTransitioning=true },true,true));
        Assert.True(AutoSprintController.ShouldCancelSprint(true,true,true,0,0));
        Assert.False(AutoSprintController.ShouldCancelSprint(true,true,true,1,2));
        Assert.False(AutoSprintController.ShouldCancelSprint(false,true,true,2,2));
        Assert.False(AutoSprintController.ShouldCancelSprint(true,true,false,2,2));
    }
}
