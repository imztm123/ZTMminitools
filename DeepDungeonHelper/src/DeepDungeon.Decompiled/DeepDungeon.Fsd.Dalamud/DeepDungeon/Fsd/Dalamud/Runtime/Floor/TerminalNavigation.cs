#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.moveHelper;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal enum TerminalLeg { Room, Altar, Chest, PtPortal, PtPassage, EoPassage, PotdStairs, PotdReward, OrthosDescent }
internal enum TerminalStep { Waiting, Moving, Arrived, Expired }

internal readonly record struct TerminalTarget(TerminalLeg Leg, uint BaseId, Vector3? Position,
    ulong ObjectId = 0, string? Name = null, bool? Targetable = null, uint? ItemId = null,
    uint DungeonId = 0, int Floor = 0);

// Mesh requests never fall through to the generic DirectDriver. Only known
// final reward actors may use the separate, collision-tested stepper.
internal sealed class TerminalNavigation : INavigator
{
    internal const int GraceSeconds = 30;
    private readonly NavigationRouter _router;
    private readonly NavigationHelper _helper;
    private readonly Func<bool> _ready, _running, _planning;
    private readonly Action<string, object> _record;
    private IRouteDriver? _provider;
    private long _request;
    private int _candidate, _stalls;
    private readonly Dictionary<IRouteDriver, (int Next, Vector3 Point)> _tried = new();
    private IRouteDriver? _lastDriver;
    private Vector3? _destination, _rejectedAt;
    private DateTime _sentAt, _lastDispatch;
    private string? _cancelReason;
    private float _moved;
    private readonly IRewardWalk? _walker;
    private bool RewardLeg => TerminalRewardWalk.IsReward(_target) || _target.Leg==TerminalLeg.OrthosDescent;
    private bool _stepping;
    private int _steps;
    private DateTime _nextStep;
    private Vector3 _stepFrom, _requestFrom;
    internal bool Manual => _walker?.Manual == true;
    internal bool Walking => _walker?.Active == true;

    internal void RefreshWalk()
    {
        if (!Walking) return;
        if (_router.Active || _router.ForeignBusy()) _walker!.Stop();
        else _walker!.Refresh();
    }

    private DateTime _now, _started, _lastProgress, _nextLog;
    private TerminalTarget _target;
    private Vector3 _progressPosition, _player;
    private Vector3? _walk;
    private float _offset;
    private bool _meshReady, _pathRunning, _pathPending;
    private int _retries, _dispatchCount;
    private string? _lastKey;
    private readonly List<object> _results = new();
    internal string State { get; private set; } = "idle";

    internal TerminalNavigation(Action<string, object> record, RunContext context)
        : this(VNav.MeshRouter, VNav.NavmeshReady, VNav.Path.IsRunning, VNav.SimpleMove.PathfindInProgress,
            record, new TerminalRewardWalk(context)) { }

    internal TerminalNavigation(NavigationRouter router, Func<bool> ready, Func<bool> running,
        Func<bool> planning, Action<string, object> record, IRewardWalk? walker = null)
    {
        _walker = walker;
        _router = router;
        _ready = ready;
        _running = running;
        _planning = planning;
        _record = record;
        _helper = new NavigationHelper(this, () => _pathRunning, () => _now, _ => { }, _ => { }, () => _pathPending);
    }

    public bool PathfindAndMoveTo(Vector3 dest, bool alignCamera) => Dispatch(dest, false);
    public bool RepathTo(Vector3 dest, bool alignCamera)
    {
        if (_lastDispatch == _now) return true;
        CancelAll();
        return Dispatch(dest, true);
    }

    private bool Dispatch(Vector3 dest, bool repath)
    {
        if (_lastDispatch == _now) return false;
        _lastDispatch = _now;
        bool accepted = _provider != null && _walk == dest && _router.StartProjected(dest, _provider);
        if (accepted)
        {
            _request = _router.RequestId;
            _requestFrom = _player;
        }
        _results.Add(new { attempt = ++_dispatchCount, at = _now, provider = _provider?.Name,
            repath, accepted, destination = Coordinates(dest) });
        return accepted;
    }

    public void CancelAll()
    {
        _walker?.Stop();
        _stepping = false;
        if (_request != 0)
        {
            if (RewardLeg) _router.ReleaseIdlePlan(_request, _provider);
            _router.Cancel(_request);
        }
        _request = 0;
    }

    internal void Cancel()
    {
        _helper.Cancel();
        if (_results.Count > 0) Log("cancelled", null, true);
    }

    internal static bool ValidPoint(Vector3 actor, Vector3 point, float radius)
        => new NavigationRange(radius).Contains(actor, point) && Math.Abs(actor.Y - point.Y) <= 4f;

    private bool Project(IRouteDriver? provider, Vector3 actor, float horizontal)
    {
        if (provider is not ITerminalGround mesh) return false;
        try
        {
            if (!provider.Ready || mesh.Nearest(actor, horizontal, 4f) is not Vector3 point ||
                !ValidPoint(actor, point, horizontal)) return false;
            _provider = provider;
            _walk = point;
            return true;
        }
        catch (Exception) { return false; } // The projection IPC can disappear during a zone change.
    }

    private bool Project(Vector3 actor)
    {
        var (first, second) = _router.MeshDrivers();
        bool allowWider = _target.Leg is not (TerminalLeg.EoPassage or TerminalLeg.PtPassage);
        bool TryProvider(IRouteDriver? driver) =>
            Project(driver, actor, 0.25f) || (allowWider && Project(driver, actor, 2f));
        return TryProvider(first) || TryProvider(second);
    }

    private NavigationRange ArrivalRange(Vector3 actor, Vector3 walk)
    {
        if (_target.Leg is TerminalLeg.EoPassage or TerminalLeg.PtPassage)
            return new(0.5f, NavigationDistanceMetric.Spatial);
        if (_target.Leg == TerminalLeg.PotdStairs)
            return new(8f - Vector3.Distance(actor, walk), NavigationDistanceMetric.Spatial);
        // GameInteraction rejects horizontal distances > 3 m from the actor,
        // whereas the navigator stops relative to the projected point.
        float shift = new NavigationRange(0).Distance(actor, walk);
        return new(Math.Min(2.5f, 3f - shift), NavigationDistanceMetric.Spatial);
    }

    internal void RejectInteraction()
    {
        if (!RewardLeg) return;
        _rejectedAt = _player;
        if (_provider != null) _tried[_provider] = (_candidate + 1, _player);
        Rotate("native-interaction-rejected");
    }

    private void Rotate(string reason)
    {
        _cancelReason = reason;
        _record("terminal-route-change", new { reason, candidate = _candidate, requestId = _request,
            provider = _provider?.Name, raw = (_provider as NavexDriver)?.LastProbe,
            elapsedMs = _sentAt == default ? 0 : (_now - _sentAt).TotalMilliseconds,
            player = Coordinates(_player), destination = Coordinates(_destination), displacement = _moved,
            planDisplacement = _request != 0 ? Vector3.Distance(_requestFrom, _player) : (float?)null });
        _lastDriver = _provider ?? _lastDriver;
        if (_lastDriver != null && _destination.HasValue)
            _tried[_lastDriver] = (_candidate + 1, _destination.Value);
        CancelAll();
        _destination = null;
        ++_retries;
    }

    private bool TryWalk()
    {
        if (_walker == null || Manual) return false;
        if (Walking) return true;
        if (_stepping && Vector3.DistanceSquared(_player,_stepFrom) < .16f)
        {
            _stepping = false;
            _nextStep = _now.AddSeconds(2);
        }
        if (_now < _nextStep || (!_stepping && (_now - _lastProgress).TotalSeconds < 9)) return false;
        if (_router.Active || _router.ForeignBusy()) return false;
        _stepping = _walker.TryStart(_target, _player, _steps++, out var point, out string reason);
        _record("terminal-reward-step", new { _target.DungeonId, _target.Floor, _target.ObjectId, _target.BaseId,
            attempt = _steps, started = _stepping, reason, from = Coordinates(_player),
            to = _stepping ? Coordinates(point) : null, noProgressSeconds = (_now-_lastProgress).TotalSeconds });
        if (!_stepping)
        {
            _nextStep = _now.AddSeconds(2);
            return false;
        }
        _stepFrom = _player;
        _walk = point;
        return true;
    }

    private TerminalStep ApproachReward(Vector3 actor)
    {
        if (Manual)
        {
            CancelAll();
            Log("manual-input");
            return TerminalStep.Expired;
        }
        bool descent = _target.Leg==TerminalLeg.OrthosDescent;
        if ((descent ? !OrthosSummitApproach.IsLeg(_target) : _target.Targetable != true || _target.ObjectId == 0) ||
            !CombatPositionPolicy.IsFinite(actor) || !CombatPositionPolicy.IsFinite(_player))
            return Retry("invalid-reward-actor");
        var delta = _player - actor;
        float horizontal = new Vector2(delta.X, delta.Z).Length();
        if (_rejectedAt is Vector3 prior && Vector3.Distance(prior, _player) >= .6f) _rejectedAt = null;
        if (horizontal <= 3f &&
            Math.Abs(delta.Y) <= 1.5f && _rejectedAt == null)
        {
            CancelAll();
            _destination = null;
            Log("actor-in-range");
            return TerminalStep.Arrived;
        }
        if ((_now - _lastProgress).TotalSeconds > GraceSeconds) return Retry("reward-stalled");
        if (_destination is Vector3 priorGoal && _request != 0)
        {
            _walk = priorGoal;
            bool active = _router.Active && _router.RequestId == _request;
            double stalled = (_now - (_lastProgress > _sentAt ? _lastProgress : _sentAt)).TotalSeconds;
            bool reached = Vector3.Distance(_player, priorGoal) <= .55f;
            if (!reached && (active ? stalled < 3 : (_now - _sentAt).TotalSeconds < 1))
            {
                Log(active ? _router.State.ToString() : "idle-confirm");
                return TerminalStep.Moving;
            }
            Rotate(reached ? "waypoint" : active ? "accepted-no-motion" : "early-idle");
            if (!reached && ++_stalls % 3 == 0)
            {
                Log("StuckGiveUp", force: true);
                return TerminalStep.Waiting;
            }
        }
        if (!descent && TryWalk())
        {
            Log("native-reward-step");
            return TerminalStep.Moving;
        }
        if (!_meshReady) return Retry("mesh-not-ready");
        if (_router.Active) return Retry("route-busy");
        var (a,b) = _router.MeshDrivers();
        if (a == _lastDriver && b != null) (a,b) = (b,a);
        if (a == null) (a,b) = (b,null);
        _walk = null;
        if (!Candidate(a) && !Candidate(b))
        {
            return Retry("projection-unavailable");
        }
        if (!Dispatch(_walk!.Value, false))
        {
            _tried[_provider!] = (_candidate + 1, _walk.Value);
            _lastDriver = _provider;
            return Retry("Failed");
        }
        _destination = _walk;
        _sentAt = _now;
        Log("Moving");
        return TerminalStep.Moving;

        bool Candidate(IRouteDriver? driver)
        {
            if (driver == null) return false;
            // Project each probe independently. Intermediate landings only
            // advance this route, never establish interaction eligibility.
            bool tried = _tried.TryGetValue(driver, out var last);
            if (!tried && _rejectedAt != null) last = (1, _player);
            for (int i = 0; i < 7; i++)
            {
                int k = (last.Next + i) % 7;
                Vector3 probe = actor;
                if (descent)
            {
                if(!OrthosSummitApproach.TryProbe(_player,k,out probe)) continue;
            }
            else if (k == 2 || k == 5)
                {
                    if (horizontal < 6) continue;
                    probe = Vector3.Lerp(_player, actor, Math.Min(.65f, (k == 2 ? 12f : 24f) / horizontal));
                }
                else if (k != 0)
                {
                    float angle = (k switch { 1 => 0, 3 => 1, 4 => -1, _ => 2 }) * MathF.PI / 2;
                    probe += new Vector3(MathF.Sin(angle),0,MathF.Cos(angle)) * 1.8f;
                }
                if (!Project(driver,probe,.25f) && !Project(driver,probe,2f)) continue;
                var point = _walk!.Value;
                if (tried && Vector3.Distance(point,last.Point) < .6f) continue;
                if (Vector3.Distance(point,_player) < .6f ||
                (descent ? Math.Abs(point.Y-probe.Y)>1.5f : k != 2 && k != 5 && Math.Abs(point.Y-actor.Y)>1.5f))
                    continue;
                _candidate = k;
                return true;
            }
            return false;
        }
    }

    internal TerminalStep Tick(TerminalTarget target, DateTime now, Vector3 player, float offset,
        string? waitReason = null)
    {
        if (_started == default || target.Leg != _target.Leg ||
            (target.Leg==TerminalLeg.OrthosDescent && target.Position!=_target.Position) ||
            (target.Leg == TerminalLeg.Chest && target.ObjectId != _target.ObjectId) ||
            (TerminalRewardWalk.IsReward(target) && target.ObjectId != 0 && _target.ObjectId != 0 &&
             target.ObjectId != _target.ObjectId))
        {
            Cancel();
            _started = _lastProgress = now;
            _progressPosition = player;
            _tried.Clear();
            _steps = 0;
            _nextStep = default;
            _sentAt = default;
            _retries = _dispatchCount = _candidate = _stalls = 0;
            _destination = _rejectedAt = null;
            _lastDriver = _provider = null;
            _cancelReason = null;
            _lastKey = null;
        }
        _now = now;
        _target = target;
        _player = player;
        _offset = offset;
        _walk = null;
        if (!RewardLeg) _provider = null;
        _meshReady = _ready();
        _pathRunning = _running();
        _pathPending = _planning();
        if (waitReason != null || target.Position is not Vector3 actor)
        {
            _helper.Cancel();
            _lastProgress = now; // Object/interaction waits have their own hard deadlines.
            Log(waitReason ?? "object-missing");
            return TerminalStep.Waiting;
        }
        _moved = Vector3.Distance(_progressPosition, player);
        if (_moved > .5f)
        {
            _lastProgress = now;
            _stalls = 0;
            _progressPosition = player;
        }
        if (CombatPositionNavigation.HasYOffset(offset)) return Retry("offset-not-zero");
        if (RewardLeg) return ApproachReward(actor);
        if (!_meshReady) return Retry("mesh-not-ready");
        if (!Project(actor)) return Retry("projection-unavailable");

        var walk = _walk!.Value;
        var state = _helper.Navigate(walk, player, ArrivalRange(actor, walk));
        if (state is NavigationState.Failed or NavigationState.StuckGiveUp)
            return Retry(state.ToString());
        if (state == NavigationState.Arrived) _lastProgress = now;
        Log(state.ToString());
        return state == NavigationState.Arrived ? TerminalStep.Arrived : TerminalStep.Moving;
    }

    private TerminalStep Retry(string reason)
    {
        _helper.Cancel();
        ++_retries;
        bool expired = (_now - _lastProgress).TotalSeconds > GraceSeconds;
        Log(reason);
        return expired ? TerminalStep.Expired : TerminalStep.Waiting;
    }

    internal void Final(string reason, DateTime now)
    {
        if (_started == default) return;
        _now = now;
        Log(State, reason, true);
    }

    private static object? Coordinates(Vector3? point) => point is Vector3 v ? new { v.X, v.Y, v.Z } : null;

    private void Log(string state, string? failure = null, bool force = false)
    {
        State = state;
        string key = $"{state}/{_target.BaseId}/{_target.ObjectId}/{_provider?.Name}/{_meshReady}/{_pathRunning}/{_pathPending}/{_offset}";
        if (!force && failure == null && key == _lastKey && _now < _nextLog) return;
        _lastKey = key;
        _nextLog = _now.AddSeconds(2);
        Vector3? actor = _target.Position;
        _record("terminal-navigation", new
        {
            dungeonId = _target.DungeonId, floor = _target.Floor,
            roomType = _target.Leg.ToString(), _target.BaseId, _target.ItemId, name = _target.Name,
            gameObjectId = _target.ObjectId, isTargetable = _target.Targetable,
            state, navmeshReady = _meshReady, projected = _walk.HasValue, currentYOffset = _offset,
            actor = Coordinates(actor), walkingPosition = Coordinates(_walk), player = Coordinates(_player),
            horizontalDistance = actor.HasValue ? new NavigationRange(0).Distance(actor.Value, _player) : (float?)null,
            verticalDistance = actor.HasValue ? Math.Abs(actor.Value.Y - _player.Y) : (float?)null,
            PathfindInProgress = _pathPending, IsPathRunning = _pathRunning,
            candidate = _candidate, displacement = _moved, cancelReason = _cancelReason,
            planDisplacement = _request != 0 ? Vector3.Distance(_requestFrom, _player) : (float?)null,
            nativeSteps = _steps, nativeWalking = Walking,
            previousProvider = _lastDriver?.Name, requestId = _request,
            navex = (_provider as NavexDriver ?? _lastDriver as NavexDriver)?.LastProbe,
            provider = _provider?.Name, pathfindResults = _results.ToArray(),
            retryCount = _retries, elapsedSeconds = (_now - _started).TotalSeconds,
            noProgressSeconds = (_now - _lastProgress).TotalSeconds, failureReason = failure
        });
        _results.Clear();
    }
}
