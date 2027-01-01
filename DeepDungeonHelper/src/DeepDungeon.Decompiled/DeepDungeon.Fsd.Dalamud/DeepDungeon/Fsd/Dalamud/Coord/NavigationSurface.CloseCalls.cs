#nullable enable
using System;
using System.Numerics;
using BossMod;
using MasterPlayer.MechanicRuntime;
using DeepDungeon.Fsd.Dalamud.Movement;

namespace DeepDungeon.Fsd.Dalamud.Coord;

// These opt-in checks only inspect the two named encounters. Neither edits
// the snapshot or the follower; the original command stays available.
internal static class BossStepProof
{
    internal static bool CanTry(EncounterPlanningSnapshot s, NavigationObservation o, ulong player, float speed) =>
        player != 0 && BossCastWindows.CanMove(s,o,speed) &&
        s.Hints is { Mode:AIHints.SpecialMode.Normal } &&
        s.Knockbacks.Length == 0 && s.Chasers.Length == 0 && s.ChasingHazards.Length == 0 &&
        s.MovingObstacles.Length == 0 && s.Residence == null &&
        s.StaticObstacles.Length == 0 && s.TemporaryObstacles.Length == 0;

    internal static float Pace(float speed, float? baseSpeed) =>
        baseSpeed is > 0 && baseSpeed.Value < speed ? baseSpeed.Value : speed;

    internal static bool Clear(EncounterPlanningSnapshot s, INavigationGrid? grid, Vector2 from, Vector2 to) =>
        float.IsFinite(to.LengthSquared()) && s.Arena.Contains(new WPos(to.X,to.Y)-s.ArenaCenter) &&
        (grid==null || grid.CanStand(new(to.X,0,to.Y)) && grid.CanTraverse(new(from.X,0,from.Y),new(to.X,0,to.Y)));

    internal static bool Verified(EncounterPlanningSnapshot s,NavigationObservation o,ulong player,
        float speed,INavigationGrid? grid,ReadOnlySpan<EncounterRoutePoint> points)
    {
        var q=new EncounterRouteRequest(s,o.At,player,o.Position,points[^1].Position,0,speed,default)
            {Observation=o,Grid=grid,Terrain=grid};
        return EncounterCandidateValidator.Evaluate(q,points,points[^1].Seconds) is
            {GeometryValid:true,Complete:true,Violations:0,StaleChase:false,TimingUnresolved:false,Exposure:<=0};
    }
}

internal sealed partial class NavigationSurface
{
    private Eo10MineClearance? _mineStep;
    private Pt70GlowerRoute? _glowerStep;
    private DateTime _shortStepLog;

    private void ResetShortSteps()
    {
        _mineStep?.Reset();
        _glowerStep?.Reset();
        _shortStepLog=default;
    }

    private NavigationCommand? ShortBossStep(ulong encounter,float speed,INavigationGrid? grid)
    {
        var s=_snapshot;
        if(s==null || s.EncounterId!=encounter ||
           !Eo10MineClearance.Matches(s) && !Pt70HintGuard.Matches(s))
        {
            ResetShortSteps();
            return null;
        }
        try
        {
            bool manual=_direct.WasCancelledByUser || UserMovementInput.IsActive;
            if (_direct.WasCancelledByUser) _direct.ClearCancellation();
            if(manual)
            {
                ResetShortSteps();
                return null; // Keep the existing manual-input handling.
            }
            var baseline=_route==null ? (NavigationCommand?)null : _follower.CopyForPrediction().Step(_observed);
            bool mine=Eo10MineClearance.Matches(s);
            var command=mine
                ? (_mineStep??=new()).Select(s,_observed,_playerId(),speed,_observation.BaseSpeed,
                    grid,false,baseline,_route,_follower.Index)
                : (_glowerStep??=new()).Select(s,_observed,_playerId(),speed,_observation.BaseSpeed,
                    grid,false,baseline);
            if(command.HasValue && _observed.At>=_shortStepLog)
            {
                _shortStepLog=_observed.At.AddMilliseconds(350);
                _record(mine ? "eo10-mine-clearance" : "pt70-glower-route",new {
                    s.Territory,s.EncounterId,s.BossOID,speed,baseSpeed=_observation.BaseSpeed,
                    player=Point(_observed.Position),velocity=Point(_observed.Velocity),
                    original=baseline?.Kind.ToString(),originalGoal=Point(baseline?.Target),
                    command=command.Value.Kind.ToString(),goal=Point(command.Value.Target),
                    impact=mine ? _mineStep?.Impact : _glowerStep?.Impact,
                    clearance=mine ? _mineStep?.FromGap : _glowerStep?.Margin,
                    end=mine ? null : Point(_glowerStep?.End),mineGoalGap=mine ? _mineStep?.ToGap : null,
                    delay=mine ? null : _glowerStep?.Delay,checks=mine ? null : _glowerStep?.Checks,
                    cast=Service.LocalPlayer?.CastActionId
                });
            }
            return command;
        }
        catch (Exception e)
        {
            _mineStep?.Reset();
            _glowerStep?.Reset();
            if(_observed.At>=_shortStepLog)
            {
                _shortStepLog=_observed.At.AddSeconds(3);
                _record("boss-short-step-fallback",new { s.Territory,s.BossOID,error=e.GetType().Name });
            }
            return null;
        }
    }
}
