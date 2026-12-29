using System;
using System.Numerics;
using BossMod;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Encounter;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using MasterPlayer.MechanicRuntime;
using Xunit;
using GameActionType = FFXIVClientStructs.FFXIV.Client.Game.ActionType;

namespace FsdInteractionChecks;

public sealed class CombatFieldRecoveryTests
{
    private static readonly DateTime Now = DateTime.UnixEpoch;

    [Fact]
    public void Floor33_chest_drops_elapsed_and_old_evidence()
    {
        CombatAttackWindow w = default;
        w.Observe(true, Now, TimeSpan.Zero);
        w.Observe(true, Now.AddSeconds(.28), TimeSpan.FromSeconds(.28));
        w.Interrupt();
        var resume = Now.AddSeconds(2.686);
        w.Observe(true, resume, TimeSpan.FromSeconds(.5));
        Assert.Equal(resume, w.StartedAt);
        Assert.Equal(resume, w.ContinuousSince);
        Assert.Equal(TimeSpan.Zero, w.Elapsed);
        w.Observe(true, resume.AddSeconds(.1), TimeSpan.FromSeconds(.1));
        Assert.Equal(TimeSpan.FromSeconds(.1), w.Elapsed);
    }

    [Fact]
    public void Floor33_rejects_neighbouring_cells_but_keeps_other_targets()
    {
        var stands = new FailedAttackStands();
        var start = new Vector3(298.625f, .88f, -286.875f);
        stands.Reject(42, start);
        for (int i=0;i<8;i++)
            Assert.True(stands.Blocks(42, start + new Vector3(i*.25f,7,0)));
        Assert.False(stands.Blocks(43, start));
        var next = start + Vector3.UnitZ*2;
        Assert.True(stands.Repositioned(42,next));
        stands.Reject(42, next);
        Assert.True(stands.Blocks(42,start));
        Assert.True(stands.Blocks(42,next));
        stands.Clear();
        Assert.False(stands.Blocks(42,start));
    }

    [Fact]
    public void Only_proactive_ranged_pulls_can_change_stand_early()
    {
        Assert.True(CombatAttackWindow.CanReposition(true,false,false,false,25));
        Assert.False(CombatAttackWindow.CanReposition(false,false,false,false,25));
        Assert.False(CombatAttackWindow.CanReposition(true,true,false,false,25));
        Assert.False(CombatAttackWindow.CanReposition(true,false,true,false,25));
        Assert.False(CombatAttackWindow.CanReposition(true,false,false,true,25));
        Assert.False(CombatAttackWindow.CanReposition(true,false,false,false,3));
    }

    [Fact]
    public void Unanswered_deep_pull_switches_only_after_reposition_with_an_alternative()
    {
        using var evidence = new CombatActionEvidence(null);
        const ulong mob = 1073742789;
        void Send(ushort seq, ulong target) => evidence.Observe(new CombatActionEvidence.ActionCall(
            Now.AddSeconds(1),false,GameActionType.Action,153,target,mob,null,false,true,seq,null,null));
        bool Sent() => evidence.HasUnansweredTargetedActionsSince(mob,Now,requireSent:true);
        Send(2209,mob); Send(2209,mob); Send(2210,268543130);
        Assert.False(Sent());
        Send(2211,mob);
        Assert.True(Sent());
        Assert.False(FlexibleDynamicOffsetPolicy.AllowsUnaggroedCombatRaise(true,true));
        Assert.True(CombatAttackWindow.ShouldSwitch(true,-7,true,Sent(),true));
        Assert.False(CombatAttackWindow.ShouldSwitch(true,-7,true,Sent(),false));
        Assert.False(CombatAttackWindow.ShouldSwitch(false,-7,true,Sent(),true));
        Assert.False(CombatAttackWindow.ShouldSwitch(true,-7,false,Sent(),true));
        Assert.False(CombatAttackWindow.ShouldSwitch(true,0,true,Sent(),true));
        evidence.Observe(new CombatActionEvidence.EffectReceipt(Now.AddSeconds(2),1,1,153,mob,2211,1,[]));
        Assert.False(CombatAttackWindow.ShouldSwitch(true,-7,true,Sent(),true));
    }

    [Fact]
    public void Fitter_dead_end_needs_a_bend_and_can_escape_without_crossing_a_wall()
    {
        ZaghnalEscape.Circle[] circles = [new(Vector3.Zero,30)];
        Vector3 player = new(22,0,0);
        // A short corridor with a turn at z=6. No straight segment reaches the exit.
        static bool Clear(Vector3 a, Vector3 b)
        {
            for(int i=0;i<=24;i++)
            {
                var p = Vector3.Lerp(a,b,i/24f);
                if (p.X < 21 || p.Z < 0 || p.Z > 7 || (p.X>23 && p.Z<5)) return false;
            }
            return true;
        }
        for(int i=0;i<6 && ZaghnalEscape.Clearance(circles,player)<5;i++)
        {
            var leg = BlastEscapeRoute.Next(circles,player,Clear,p=>p);
            Assert.True(leg.HasValue);
            Assert.True(Clear(player,leg.Value));
            player=leg.Value;
        }
        Assert.True(ZaghnalEscape.Clearance(circles,player)>=5);
    }

    [Fact]
    public void Fitter_no_fabricated_waypoint_or_crossing_other_blast()
    {
        ZaghnalEscape.Circle[] circles = [new(Vector3.Zero,30),new(new Vector3(45,0,0),10)];
        var player = new Vector3(29.51f,0,0);
        Assert.Null(BlastEscapeRoute.Next(circles,player,(_,_)=>false,p=>p));
        Assert.Null(BlastEscapeRoute.Next(circles,player,(_,_)=>true,p=>null));
        var leg=BlastEscapeRoute.Next(circles,player,(_,_)=>true,p=>p);
        Assert.True(leg.HasValue);
        Assert.True(ZaghnalEscape.SafeSegment(circles,player,leg.Value));
    }

    private static EncounterPlanningSnapshot Chimera(double seconds) =>
        new(1103,100,15772,Now.AddSeconds(seconds),new(-299,0,-291),6,true,false,
            new(-300,-300),new ArenaBoundsCircle(19.5f),[],[],[],[]);

    [Theory]
    [InlineData(31855u,true)]
    [InlineData(31856u,false)]
    public void Chimera_missing_cast_snapshot_can_recover_from_real_landing(uint action,bool outFirst)
    {
        var h=new ChimeraChargeHints();
        h.Effect(100,9020,action,Now);
        Assert.Empty(h.Update(Chimera(.1),0,0,0,10,[]).Hazards);
        h.Effect(100,15772,action,Now);
        var follow=h.Update(Chimera(.2),0,0,0,10,[]).Hazards;
        Assert.Equal(2,follow.Length);
        Assert.Equal(outFirst,follow[0].Shape is SDCircle);
        Assert.Equal(!outFirst,follow[1].Shape is SDCircle);
        Assert.Equal(Now.AddSeconds(2.4),follow[0].Activation);
    }

    [Fact]
    public void Chimera_missing_final_cast_frame_does_not_release_stretch_early()
    {
        var h=new ChimeraChargeHints();
        h.Update(Chimera(0),31855,5,10,10,[]);
        var hazard=Assert.Single(h.Update(Chimera(4.6),0,0,0,10,[]).Hazards);
        Assert.Equal(Now.AddSeconds(5),hazard.Activation);
        Assert.Equal(2,h.Update(Chimera(5.1),0,0,0,10,[]).Hazards.Length);
    }

    [Fact]
    public void Orthos_missing_passage_is_bounded_even_if_it_never_spawned()
    {
        Assert.False(Eo99TransitionPolicy.WaitExpired(default,default,Now));
        Assert.False(Eo99TransitionPolicy.WaitExpired(default,Now,Now.AddSeconds(59)));
        Assert.False(Eo99TransitionPolicy.WaitExpired(default,Now,Now.AddSeconds(119)));
        Assert.True(Eo99TransitionPolicy.WaitExpired(default,Now,Now.AddSeconds(120)));
        Assert.False(Eo99TransitionPolicy.WaitExpired(Now,Now.AddSeconds(50),Now.AddSeconds(60)));
        Assert.True(Eo99TransitionPolicy.WaitExpired(Now,Now.AddSeconds(110),Now.AddSeconds(120)));
        Assert.True(ResultAltarPolicy.TryGet(3,100,out var profile));
        Assert.Equal(2013285u, profile.BaseId);
        Assert.False(ResultAltarPolicy.CanConfirm(in profile,42,42,false,1,1,0,0,false));
        Assert.True(ResultAltarPolicy.CanConfirm(in profile,42,42,false,1,2,0,0,false));
    }
}
