#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;
using BossMod;
using BossMod.Components;
using BossMod.Endwalker.DeepDungeon.PilgrimsTraverse.DD99EminentGrief;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal sealed partial class Pt99ArenaGuard
{
    internal static bool NeedsSwap(uint grief,uint eater,bool light,bool dark) =>
        light != dark && (dark ? eater==1 && grief>1 : grief==1 && eater>1);

    // Identify the exact live colour pool on the game thread. Spinelash uses
    // the same shape type, so geometry alone is not a sufficient discriminator.
    internal static ShapeDistance? FinishHint(EncounterPlanningSnapshot s, BossModule? module, Actor? player)
    {
        if (!Active(s) || player is not { IsDead:false } ||
            module is not DD99EminentGrief { BossEater: { IsDead:false, IsDestroyed:false } eater } boss ||
            boss.PrimaryActor.InstanceID!=s.EncounterId || boss.PrimaryActor.IsDead ||
            boss.PrimaryActor.CastInfo!=null || eater.CastInfo!=null ||
            player.FindStatus(4562u).HasValue ||
            !NeedsSwap(boss.PrimaryActor.HPMP.CurHP,eater.HPMP.CurHP,
                player.FindStatus(4560u).HasValue,player.FindStatus(4559u).HasValue)) return null;
        foreach (var c in module.Components)
        {
            if (c is not GenericAOEs aoe || c.GetType().Name!="LightAndDark") continue;
            foreach (ref readonly var zone in aoe.ActiveAOEs(0,player))
                if (zone.Risky && zone.ShapeDistance is SDInvertedPolygonWithHoles pool) return pool;
        }
        return null;
    }

    private static bool QuietFinish(EncounterPlanningSnapshot s, ShapeDistance? pool) =>
        pool!=null && s.BossTargetable && s.Hints is { HoldFire:true, ForceCancelCast:false,
            Mode:AIHints.SpecialMode.Normal, KeepMoving:false, PendingKnockback:false } &&
        s.Hazards is [{ Kind:EncounterHazardKind.Persistent, SourceId:0, Predicted:false } h] &&
        ReferenceEquals(pool,h.Shape) && h.Activation<=s.CapturedAt && h.ExpiresAt==null &&
        s.Knockbacks.Length+s.TemporaryObstacles.Length+s.MovingObstacles.Length+
        s.Chasers.Length+s.ChasingHazards.Length+s.StaticObstacles.Length==0 &&
        s.Residence==null && !s.Displacement.HasValue;

    // Same spacing as the encounter grid. Sample only when the pool changes.
    // The goal supplies a realistic horizon. No movement bypasses the normal
    // timed planner, route validation, cast locks or the arena boundary.
    private static Vector2[] SamplePool(ShapeDistance shape,Vector2 center)
    {
        List<Vector2> points=[];
        for (float x=-Limit.X;x<=Limit.X;x+=.5f)
        for (float z=-Limit.Y;z<=Limit.Y;z+=.5f)
        {
            Vector2 v=center+new Vector2(x,z);
            float depth=shape.Distance(new WPos(v.X,v.Y));
            if (depth>=EncounterHintPlanner.HintMargin && float.IsFinite(depth)) points.Add(v);
        }
        return points.ToArray();
    }

    internal static bool Swapping(EncounterPlanningSnapshot? s) => Active(s) && s!.Arena is Bounds { FinishPool:not null };

    internal static Vector3 Aim(EncounterPlanningSnapshot s,Vector3 player,Vector3 original,float speed)
    {
        if (s.Arena is not Bounds { FinishPool:{ } pool } b || !QuietFinish(s,pool) ||
            !float.IsFinite(speed) || speed<=0) return original;
        var at=new Vector2(player.X,player.Z);
        if (!b.Safe(at-Center(s)) || !float.IsFinite(at.LengthSquared())) return original;
        float best=float.PositiveInfinity;
        foreach(var p in b.FinishGoals)
        {
            float d=Vector2.DistanceSquared(at,p);
            if (d>=best || !b.Segment(at-Center(s),p-Center(s))) continue;
            best=d;
            original=new(p.X,original.Y,p.Y);
        }
        return original;
    }
}
