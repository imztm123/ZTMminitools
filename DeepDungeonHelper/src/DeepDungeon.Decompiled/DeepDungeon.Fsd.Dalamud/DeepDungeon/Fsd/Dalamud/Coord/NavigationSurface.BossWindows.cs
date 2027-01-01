#nullable enable
using System;
using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Movement;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal sealed partial class NavigationSurface
{
    internal BossCastWindows? BossCasts { get; init; }
    private Pt30ChaseRoute? _ring;
    private Pt90MeteorRoute? _meteor;
    private Eo40TwisterRoute? _twister;
    private BossCastWindows.Frame? _activeWindow;
    private NavigationCommand? _baseline;
    private DateTime _windowLogAt,_windowStarted,_windowMotion,_lastSample;
    private Vector2 _windowStart;
    private DateTime _issuedAt, _movedAt;
    private Vector2 _issuedFrom;
    private double _observedGap;
    private string? _windowReason;
    private bool _replacement;

    private void ResetBossWindow()
    {
        _ring?.Reset();
        _meteor?.Reset();
        _twister?.Reset();
        _activeWindow=null;
        _baseline=null;
        _lastSample=_windowMotion=_windowLogAt=_issuedAt=_movedAt=default;
        _observedGap=0;
        _windowReason=null;
        _replacement=false;
    }

    private NavigationCommand? CheckBossWindow(ulong encounter,float speed,INavigationGrid? grid)
    {
        try
        {
            var window=BossCasts?.Current;
            var s=_snapshot;
            var now=_observed.At;
            // A cancelled manual input latch persists until consumed. Yield this
            // frame, including the ordinary follower, then sample afresh.
            if (window!=null && s!=null && s.EncounterId==encounter && ReferenceEquals(s,window.Snapshot) &&
                (_direct.WasCancelledByUser || UserMovementInput.IsActive))
            {
                _direct.ClearCancellation();
                ResetBossWindow();
                return new NavigationCommand(NavigationCommandKind.Wait,_observed.Position);
            }
            if (window==null || s==null || s.EncounterId!=encounter ||
                !ReferenceEquals(s,window.Snapshot) || !BossCastWindows.CanMove(window,_observed,speed))
            {
                if (_activeWindow is { } prior)
                {
                    _record("boss-window-end",new { action=prior.Action, prior.Generation,
                        encounter=prior.Snapshot.EncounterId, position=Point(_observed.Position),
                        pushed=_observed.ForcedMovement || _observed.Displacement.HasValue,
                        locked=_observed.MovementLocked, pending=_observed.PendingDisplacement,
                        twisters=prior.Twisters.Length, elapsed=(now-_windowStarted).TotalSeconds });
                    ResetBossWindow();
                }
                return null;
            }
            if (_activeWindow?.Generation!=window.Generation || _activeWindow.Snapshot.EncounterId!=encounter)
            {
                ResetBossWindow();
                _windowStarted=now;
                _windowStart=_observed.Position;
            }
            if (_lastSample!=default)
                _observedGap=Math.Max((now-_lastSample).TotalSeconds, _observedGap*.85);
            _lastSample=now;
            _activeWindow=window;
            if (_windowMotion==default && Vector2.DistanceSquared(_windowStart,_observed.Position)>=.0625f)
                _windowMotion=now;
            if (_issuedAt!=default && _movedAt==default &&
                Vector2.DistanceSquared(_issuedFrom,_observed.Position)>=.0625f) _movedAt=now;
            _baseline=_route==null?null:_follower.CopyForPrediction().Step(_observed);
            double delay=Math.Max(.10,_observedGap);
            var chosen=window.Action switch
            {
                Pt30ChaseRoute.First or Pt30ChaseRoute.Repeat =>
                    (_ring??=new()).Select(window,_observed,_playerId(),speed,grid,_baseline,delay),
                44266 => (_meteor??=new()).Select(window,_observed,_playerId(),speed,grid,_baseline,_route,_follower.Index,delay,BossCasts!.CheckStationaryLanding),
                31468 or 31471 => (_twister??=new()).Select(window,_observed,_playerId(),speed,grid,_baseline,delay),
                _ => (NavigationCommand?)null
            };
            _replacement=chosen.HasValue;
            if (chosen==null && _baseline==null) ReportBossOutput(null,speed);
            return chosen;
        }
        catch (Exception error)
        {
            ResetBossWindow();
            if (_observed.At>=_diagnosticRetry)
            {
                _diagnosticRetry=_observed.At.AddSeconds(3);
                _record("boss-window-error",new {encounter,error=error.GetType().Name});
            }
            return null;
        }
    }

    private DateTime _diagnosticRetry;
    private static object? Point(Vector2? value) => value is { } v && float.IsFinite(v.LengthSquared())
        ? new { x=v.X,z=v.Y } : null;

    private void ReportBossOutput(NavigationCommand? final,float speed)
    {
        if (_activeWindow is not { } w) return;
        var s=w.Snapshot;
        bool pt=w.Action==44266;
        bool ring=w.Action is Pt30ChaseRoute.First or Pt30ChaseRoute.Repeat;
        string? reason=ring?_ring?.Reason:pt?_meteor?.Reason:_twister?.Reason;
        var now=_observed.At;
        if (_replacement && final is {Kind:NavigationCommandKind.Move} && _issuedAt==default)
        {
            _issuedAt=now;
            _issuedFrom=_observed.Position;
            _windowLogAt=default;
        }
        if (now<_windowLogAt && (reason==_windowReason || now<_windowLogAt.AddMilliseconds(-200))) return;
        _windowLogAt=now.AddMilliseconds(300);
        _windowReason=reason;
        _record(ring?"pt30-chase-move":pt?"pt90-meteor-move":"eo40-twister-move",new {
            s.Territory,s.EncounterId,s.BossOID,w.Generation,w.Action,reason,
            snapshotMs=(now-s.CapturedAt).TotalMilliseconds,remaining=(w.End-now).TotalSeconds,
            position=Point(_observed.Position),speed,actualSpeed=_observed.Velocity.Length(),
            displacementSpeed=_observed.DisplacementVelocity.Length(),gapMs=_observedGap*1000,
            playerCast=w.PlayerCast,firstMotionMs=_windowMotion==default?(double?)null:(_windowMotion-_windowStarted).TotalMilliseconds,
            issueRemaining=_issuedAt==default?(double?)null:(w.End-_issuedAt).TotalSeconds,
            observedStartMs=_movedAt==default?(double?)null:(_movedAt-_issuedAt).TotalMilliseconds,
            original=_baseline?.Kind.ToString(), originalGoal=Point(_baseline?.Target),plan=_adoptedPlanId,
            replacement=_replacement,command=final?.Kind.ToString(),destination=Point(final?.Target),enabled=_direct.Enabled,
            hazards=s.Hazards.Length,candidates=ring?_ring?.Checked:pt?_meteor?.Checked:_twister?.Checked,
            chaseRemaining=_ring?.Remaining,direction=_ring?.Direction,lane=_ring?.Lane,clearance=_ring?.Margin,
            landing=Point(_meteor?.Landing),before=Point(_meteor?.Stop),checkUnmoved=pt && BossCasts?.CheckStationaryLanding==true,
            remainingPush=pt && s.Knockbacks.Length==1?(s.Knockbacks[0].Source.Activation-now).TotalSeconds:(double?)null,
            twisters=w.Twisters.Length,nearestTwister=Point(_twister?.Nearest),allies=w.Allies.Length
        });
    }

    private ExflammeusRoute? _exflammeus;
    private DateTime _fireLog;
    private NavigationCommand? EarlyExflammeus(float speed,INavigationGrid? grid)
    {
        if (_snapshot==null) return null;
        try
        {
            var manual=_direct.WasCancelledByUser || UserMovementInput.IsActive;
            if (_direct.WasCancelledByUser) _direct.ClearCancellation();
            var previous=_route==null ? (NavigationCommand?)null : _follower.CopyForPrediction().Step(_observed);
            _exflammeus??=new();
            var decision=_exflammeus.Select(_snapshot,_observed,_playerId(),speed,_observation.BaseSpeed??speed,grid,manual,previous);
            if (decision is { } command && (_observed.At>=_fireLog || _exflammeus.Reason=="early"))
            {
                _fireLog=_observed.At.AddMilliseconds(450);
                _record("eo99-fire-move",new { action=31344, _exflammeus.Reason,manual,
                    at=_exflammeus.At, slack=_exflammeus.Slack, speed, position=Point(_observed.Position),
                    target=Point(command.Target), prior=Point(previous?.Target), velocity=Point(_observed.Velocity),
                    playerCast=Service.LocalPlayer?.CastActionId, castActive=Service.LocalPlayer?.IsCasting });
            }
            return decision;
        }
        catch(Exception e)
        {
            _exflammeus?.Reset();
            if(_observed.At>=_fireLog)
            {
                _fireLog=_observed.At.AddSeconds(5);
                _record("eo99-fire-fallback",new { reason=e.GetType().Name });
            }
            return null;
        }
    }

}
