// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-22.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
#nullable disable warnings
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using BossMod;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Dalamud.Utilities;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal sealed partial class NavigationSurface : INavSurface, IDisposable
{
	private sealed record PlanCompletion(EncounterRoute Route, DateTime StartedUtc, DateTime CompletedUtc, double ComputeMilliseconds, INavigationGrid? Terrain, IReadOnlyList<Vector3> RawPath, PlannerDiagnostics Diagnostics, OrthosArenaGuard.Report? ArenaSafety);

	private readonly record struct PlannerDiagnostics(string Solver, string Work, int SearchEvaluations, int SearchExtensions, string? SearchExit, double FirstWaveSeconds, double SecondWaveSeconds, int IntervalExpanded, bool IntervalBudgetReached, int CandidateCount)
	{
		public PlannerDiagnostics(NavigationPlanner planner)
			: this(planner.Solver, planner.Work, planner.SearchEvaluations, planner.SearchExtensions, planner.SearchExit, planner.FirstWaveSeconds, planner.SecondWaveSeconds, planner.IntervalExpanded, planner.IntervalBudgetReached, planner.CandidateCount)
		{
		}
	}

	private sealed record PendingPlan(long Id, int Generation, NavigationRequest Request, Vector2 PreviousDirection, CancellationTokenSource Cancellation, Task<PlanCompletion> Work);

	private static readonly TimeSpan ReplanInterval = TimeSpan.FromMilliseconds(100L);

	private static readonly TimeSpan MaxSnapshotAge = TimeSpan.FromMilliseconds(500L);

	private readonly Func<NavBitmap?> _mapProvider;

	private readonly Func<EncounterPlanningSnapshot?> _snapshotProvider;

	private readonly Func<ulong> _playerId;

	private readonly Func<float> _movementSpeed;
	internal Eo30HeadTracker DragonHeads { get; set; }
	internal bool YieldToManualInput { init => _direct.CancelOnManualInput = value; }
	private Eo30WingRoute _wingRoute;

	private readonly Action<string, object> _record;
    private Pt70HintGuard.Handoff _pt70Handoff;
    private bool _pt70Active;
    private DateTime _pt70NextLog;
    private int _pt70Remaining;
    private string _pt70Phase;

	private readonly DirectMovementController _direct = new DirectMovementController("navigation");

	private readonly NavigationPlanner _regionPlanner = new NavigationPlanner();

	private readonly NavigationFollower _follower = new NavigationFollower();

	private readonly NativeNavigationObservation _observation = new NativeNavigationObservation();

	private readonly List<Vector3> _displayPath = new List<Vector3>();

	private float[] _remainingAtPoint = Array.Empty<float>();

	private NavigationObservation _observed;

	private EncounterPlanningSnapshot? _snapshot;

	private EncounterPlanningSnapshot? _completedTerrain;

	private EncounterRoute? _route;

	private EncounterPlanningSnapshot? _routeSnapshot;

	private NavigationPath? _preparedPath;

	private DateTime _nextReplan;

	private int _generation;

	private int _routeIndex;

	private Vector2 _lastDirection;

	private DateTime _lastDiag;

	private string _lastDiagState = "";

	private string? _failure;

	private bool _disposed;

	private bool _displacementHeld;

	private bool _inputLocked;

	private NavigationGoal _goal;

	private Vector3 _commandedTarget;

	private NavigationRegionGoal? _attackRegion;

	private long _attackOutOfRange;

	private long _attackSightBlocked;

	private long _attackSightUnknown;

	private long _attackStandClear;

	private NavigationRegionGoal? _activeRegion;

	private NavigationRegionGoal? _chestRegion;

	private readonly NavigationCorrectionGuard _correctionGuard = new NavigationCorrectionGuard();

	private readonly NavigationMovementWatchdog _movementWatchdog = new NavigationMovementWatchdog();

	private readonly NavigationBlockedApproachTracker _blockedApproaches = new NavigationBlockedApproachTracker();

	private readonly TemporaryCollisionObstacleTracker _temporaryObstacles = new TemporaryCollisionObstacleTracker();

	private TemporaryBlockedNavigationGrid? _temporaryPlanningGrid;

	private INavigationGrid? _temporaryGridInner;

	private long _temporaryGridVersion = -1L;

	private NavBitmap? _lastTemporaryObstacleMap;

	private int _blockedApproachConsecutiveSkips;

	private DateTime _blockedApproachFirstSkipAtUtc;

	private ulong _blockedApproachSkipTargetId;

	private bool _blockedApproachFailurePending;

	private bool _lastMovementLocked;

	private bool _lastForcedMovement;

	private Vector3? _lastFramePlayerPosition;
	private DateTime _lastFrameSampleUtc;

	private Vector3? _watchdogRetreatPoint;

	private DateTime _watchdogRetreatUntil;

	private static readonly Guid PlannerBuild = typeof(NavigationPlanner).Module.ModuleVersionId;

	private static readonly TimeSpan DiagnosticInterval = TimeSpan.FromMilliseconds(200L);

	private long _planSequence;

	private long _adoptedPlanId;

	private long _issuedPlanId;

	private EncounterPlanningSnapshot? _diagnosticSnapshot;

	private DateTime _diagnosticAtUtc;

	private DateTime _positionSampleAtUtc;

	private Vector3 _diagnosticPosition;

	private Vector3 _diagnosticGoal;

	private Vector3 _positionSample;

	private float _diagnosticSpeed;

	private float _diagnosticRadius;

	private long _nativeWrites;

	private long _sampledNativeWrites;

	private long _nativeWritePlanId;

	private DateTime _nativeWriteAtUtc;

	private Vector2 _nativeAppliedInput;

	private Vector2 _nativeUpstreamInput;

	private Vector3 _nativeWriteDestination;

	private readonly NavigationPlanner _backgroundPlanner = new NavigationPlanner();

	private int _backgroundGeneration = -1;

	private PendingPlan? _pendingPlan;
	private BossRouteSupplement? _supplement;

	private Vector2? _lastAttackApproachGoal;

	private NavBitmap? _observedMap;

	private INavigationGrid? _currentTerrain;

	private IReadOnlyList<Vector3> _rawPath = Array.Empty<Vector3>();

	private PlannerDiagnostics _planDiagnostics;

	internal Func<Vector2, NavigationCommand, bool>? BlastGuard { get; init; }
	internal Func<Vector2, NavigationCommand, bool> LanternGuard { get; init; }
    internal Func<INavigationGrid, INavigationGrid> LanternTerrain { get; init; }
    private HohLanternGrid _lastLampGrid;

	internal bool NeedsSafetyPlan
	{
		get
		{
			if (!MechanicExecutionState.MovementBlocked)
			{
				EncounterPlanningSnapshot encounterPlanningSnapshot = _snapshotProvider();
				if ((object)encounterPlanningSnapshot != null && encounterPlanningSnapshot.RequiresTimedPlanning && !encounterPlanningSnapshot.BossDead)
				{
					return encounterPlanningSnapshot.Territory == (ushort)Service.ClientState.TerritoryType;
				}
				return false;
			}
			return true;
		}
	}

	internal string? Failure => _failure;

	internal string Status => _lastDiagState;

	internal string Solver => _planDiagnostics.Solver ?? "none";

	internal NavBitmap? CurrentBitmap => _mapProvider();

    private readonly List<Vector3> _standThreats=new(12);

    internal bool TryHoardStand(Vector3 player, Vector3 chest, float radius, Vector3? previous, out Vector3 stand)
    {
        stand=default;
        var map=_mapProvider();
        var frame=SightEvidence?.Invoke();
        if (map==null || !float.IsFinite(radius) || radius<.6f || NeedsSafetyPlan ||
            frame is not { Available:true } || Service.GameObjects==null) return false;
        _standThreats.Clear();
        foreach(var obj in Service.GameObjects)
        {
            if(obj is global::Dalamud.Game.ClientState.Objects.Types.IBattleNpc {SubKind:5,IsDead:false,CurrentHp:>0} enemy &&
                HoardAccess.Distance2(enemy.Position,chest)<121) _standThreats.Add(enemy.Position);
        }
        var range=new NavigationRange(Math.Min(radius,2f));
        float best=float.PositiveInfinity;
        for(int i=0;i<HoardAccess.ChestSeeds;++i)
        {
            var seed=HoardAccess.Seed(chest,range.StandingRadius,i);
            if (CombatPositionNavigation.BitmapGroundPoint(map,seed) is not { } candidate ||
                !range.CanStandAt(candidate,chest) || range.DistanceSquared(candidate,player)<.09f ||
                previous is Vector3 last && range.DistanceSquared(candidate,last)<.36f ||
                !map.CanTraverse(player,candidate) || !HoardAccess.TrapFree(frame,player,candidate) ||
                !CombatPositionNavigation.SampleSight(candidate,chest).Clear) continue;
            float score=HoardAccess.StandCost(player,candidate,chest,
                CombatPositionNavigation.SampleSight(candidate,chest,.1f).Clear,_standThreats);
            if (score>=best)continue;
            best=score;
            stand=candidate;
        }
        return float.IsFinite(best);
    }

    internal bool TryFindNearbyFallbackPoint(Vector3 playerPosition, Vector3 chestPosition, float minDistance, float maxDistance, out Vector3 point)
	{
		point = default;
		NavBitmap? map = _mapProvider();
		if (map == null || maxDistance <= minDistance)
		{
			return false;
		}

		float radius = Math.Clamp((minDistance + maxDistance) * 0.5f, minDistance, maxDistance);
		float minSquared = minDistance * minDistance;
		float maxSquared = maxDistance * maxDistance;
		for (int i = 0; i < 16; i++)
		{
			float angle = (float)(Math.PI * 2.0 * i / 16.0);
			Vector3 seed = new Vector3(
				playerPosition.X + MathF.Cos(angle) * radius,
				playerPosition.Y,
				playerPosition.Z + MathF.Sin(angle) * radius);
			Vector3? ground = CombatPositionNavigation.BitmapGroundPoint(map, seed);
			if (!ground.HasValue)
			{
				continue;
			}

			Vector3 candidate = ground.Value;
			float dx = candidate.X - playerPosition.X;
			float dz = candidate.Z - playerPosition.Z;
			float distanceSquared = dx * dx + dz * dz;
			if (distanceSquared < minSquared || distanceSquared > maxSquared)
			{
				continue;
			}
			if (!map.CanTraverse(playerPosition, candidate))
			{
				continue;
			}

			point = candidate;
			return true;
		}

		return false;
	}

	internal INavigationGrid? CurrentTerrain => _currentTerrain;

	internal IReadOnlyList<Vector3> RawPath => _rawPath;

	internal IReadOnlyList<Vector3> SmoothedPath => _displayPath;

	internal int LegIndex => Math.Max(0, _follower.Index - 1);

	internal Vector3 CommandedTarget => _commandedTarget;

	internal Vector3 FinalDestination => _goal.Position;

	internal float ArrivalRadius => _goal.Radius;

	internal bool InputEnabled => _direct.Enabled;

	internal bool PlanningPending => _pendingPlan != null;

	internal Func<Runtime.Floor.FloorObjectEvidenceSnapshot?>? SightEvidence { get; init; }
	internal Func<ObjectiveSite?> ActiveProbe { get; init; } = static () => null;
	private readonly HoardApproach _hoardApproach = new();
	partial void ApplySightTraps(ref INavigationGrid? grid, DateTime now);
	partial void CheckSightTraps(Vector2 start, NavigationCommand command, ref bool blocked);

	internal Action? AttackSuspended { get; init; }

	internal Action? MovementCancelled { get; init; }

	internal readonly Runtime.Floor.FailedAttackStands FailedStands = new();

	internal NavigationRegionGoal AttackRegion => _attackRegion ?? (_attackRegion = AttackRegionGoal.Create((INavigationGrid map, Vector3 seed) => CombatPositionNavigation.BitmapGroundPoint(map, seed),
		(stand, target, range, clearance) => FailedStands.Blocks(_attackRegion?.TargetId ?? 0, stand)
			? false : CheckAttackStand(stand, target, range, clearance)));

	internal NavigationSurface(Func<NavBitmap?> mapProvider, Action<string, object>? record, Func<EncounterPlanningSnapshot?> snapshotProvider, Func<ulong>? playerId = null, Func<float>? movementSpeed = null)
	{
		_mapProvider = mapProvider;
		_record = record ?? ((Action<string, object>)((string _, object _) =>
		{
		}));
		_snapshotProvider = snapshotProvider ?? throw new ArgumentNullException("snapshotProvider");
		_playerId = playerId ?? ((Func<ulong>)(() => Service.LocalPlayer?.GameObjectId ?? 0));
		_direct.ObserveUserInput = true;
		_movementSpeed = movementSpeed ?? ((Func<float>)(() =>
		{
			if (!DirectMovementController.TryReadNativeMotion(out var motion))
			{
				return 6f;
			}
			return (!(motion.TargetSpeed > 0f)) ? ((!(motion.BaseSpeed > 0f)) ? 6f : motion.BaseSpeed) : motion.TargetSpeed;
		}));
		_direct.ClampFinalStep = false;
		_direct.AfterWalkInput = OnNativeWrite;
	}

	internal float? RemainingDistance(Vector3 destination, float arrivalRadius, Vector3 player)
	{
		if (_activeRegion == null && !(destination != _goal.Position) && arrivalRadius == _goal.Radius)
		{
			EncounterRoute route = _route;
			if ((object)route != null)
			{
				EncounterRoutePoint[] points = route.Points;
				if (points != null && points.Length > 0)
				{
					int num = Math.Min(_follower.Index + 1, route.Points.Length - 1);
					Vector2 vector = new Vector2(player.X, player.Z);
					Vector2 position = route.Points[num].Position;
					if (num == 0)
					{
						return Vector2.Distance(vector, position) + _remainingAtPoint[num];
					}
					Vector2 value = route.Points[num - 1].Position - position;
					float num2 = value.Length();
					return ((num2 > 0f) ? Math.Clamp(Vector2.Dot(vector - position, value) / num2, 0f, num2) : 0f) + _remainingAtPoint[num];
				}
			}
		}
		return null;
	}

	private bool? CheckAttackStand(Vector3 stand, Vector3 target, float range, float clearance)
	{
		CombatAttackCheck combatAttackCheck = CombatPositionNavigation.CheckAttack(stand, target, range, clearance, 0f);
		if (!combatAttackCheck.InRange)
		{
			_attackOutOfRange++;
		}
		else if (combatAttackCheck.SightBlocked)
		{
			_attackSightBlocked++;
		}
		else if (combatAttackCheck.Allowed)
		{
			_attackStandClear++;
		}
		else
		{
			_attackSightUnknown++;
		}
		return combatAttackCheck.AvailableResult;
	}

	internal bool? ProbeAttackStand(Vector3 stand, Vector3 target, float range)
	{
		return CheckAttackStand(stand, target, range, 0f);
	}

	internal NavigationState NavigateToAttack(ulong id, Vector3 target, Vector3 player, float range)
	{
		CombatChaseRanges combatChaseRanges = CombatChaseRanges.ForAction(range);
		return NavigateRegion(AttackRegion, id, target, player, combatChaseRanges.Approach, combatChaseRanges.Hold);
	}

	internal void ResetChestRegion()
	{
		_chestRegion?.Reset();
	}

	internal NavigationState NavigateToChest(ChestTargetVerb chest, Vector3 player, out NavigationRegionExhaustion? exhaustion)
	{
		if (_chestRegion == null)
		{
			_chestRegion = new NavigationRegionGoal((INavigationGrid map, Vector3 seed) => CombatPositionNavigation.BitmapGroundPoint(map, seed), CanInteractFrom);
		}
		else if (_activeRegion != _chestRegion && _chestRegion.Exhaustion != null)
		{
			_chestRegion.Reset();
		}
		NavigationState result = NavigateRegion(_chestRegion, chest.TargetId, chest.Position, player, chest.Range.Radius, chest.Range.Radius);
		NavigationRegionExhaustion exhaustion2 = _chestRegion.Exhaustion;
		exhaustion = ((exhaustion2 != null && exhaustion2.AppliesTo(_mapProvider(), player, chest.Position, CombatPositionNavigation.CurrentYOffset)) ? exhaustion2 : null);
		return result;
	}

	private static bool? CanInteractFrom(Vector3 stand, Vector3 target, float radius, float clearance)
	{
		NavigationRange navigationRange = new NavigationRange(radius);
		if (!((clearance == 0f) ? navigationRange.Contains(stand, target) : navigationRange.CanStandAt(stand, target)))
		{
			return false;
		}
		Vector3 hitPoint;
		return CombatPositionNavigation.Sight(stand, target, out hitPoint) switch
		{
			CombatSight.Clear => (bool?)true, 
			CombatSight.Blocked => false, 
			_ => null, 
		};
	}

	private NavigationState NavigateRegion(NavigationRegionGoal region, ulong id, Vector3 target, Vector3 player, float approach, float hold)
	{
		if (region != _attackRegion)
		{
			MovementCancelled?.Invoke();
		}
		if (_activeRegion != region || region.TargetId != id)
		{
			Cancel();
		}
		_activeRegion = region;
		region.Observe(id, target, approach, hold, CombatPositionNavigation.CurrentYOffset);
		return NavigateCore(new NavigationGoal(target, approach, 0uL), player, null, region);
	}

	public NavigationState Navigate(Vector3 dest, Vector3 playerPos, float arrivalRadius, NavigationPath? path = null)
	{
		MovementCancelled?.Invoke();
		if (_activeRegion != null)
		{
			Cancel();
		}
		return NavigateCore(new NavigationGoal(dest, arrivalRadius, 0uL), playerPos, path, null);
	}

	internal NavigationState PositionForEncounter(ulong encounterId, Vector3 position, Vector3 playerPos, float attackRange)
	{
		MovementCancelled?.Invoke();
		if (_activeRegion != null)
		{
			Cancel();
		}
		return NavigateCore(new NavigationGoal(position, attackRange, encounterId), playerPos, null, null);
	}

	private NavigationState NavigateCore(NavigationGoal goal, Vector3 playerPos, NavigationPath? path, NavigationRegionGoal? region)
	{
		if (_disposed)
		{
			return NavigationState.Failed;
		}
		var (vector2, num3, _) = goal;
		Vector2 budgetGoal = new Vector2(vector2.X, vector2.Z);
		DateTime utcNow = DateTime.UtcNow;
		float speed = _movementSpeed();
		CaptureDiagnosticContext(utcNow, vector2, playerPos, num3, speed);
		INavigationGrid? planningGrid;
        NavigationCommand? haloMove = null;
		ObjectiveSiteKind? probe;
		if (TryConsumeBlockedApproachFailure(utcNow))
		{
			return NavigationState.Failed;
		}
		EncounterPlanningSnapshot encounterPlanningSnapshot = _snapshotProvider();
		if (encounterPlanningSnapshot?.Territory != (ushort)Service.ClientState.TerritoryType)
		{
			encounterPlanningSnapshot = null;
		}
		if ((object)encounterPlanningSnapshot != null && encounterPlanningSnapshot.BossDead)
		{
			if (!encounterPlanningSnapshot.Arena.Contains(new WPos(playerPos.X, playerPos.Z) - encounterPlanningSnapshot.ArenaCenter))
			{
				encounterPlanningSnapshot = null;
			}
			else
			{
				if (_completedTerrain?.EncounterId != encounterPlanningSnapshot.EncounterId)
				{
					_completedTerrain = encounterPlanningSnapshot with
					{
						Hazards = Array.Empty<EncounterHazard>(),
						MovingObstacles = Array.Empty<EncounterMovingCircle>(),
						Chasers = Array.Empty<EncounterChaser>(),
						ChasingHazards = Array.Empty<EncounterChaser>(),
						Knockbacks = Array.Empty<KnockbackPrediction>(),
						Displacement = null,
						TemporaryObstacles = Array.Empty<ShapeDistance>(),
						Residence = null,
						Hints = null
					};
				}
				encounterPlanningSnapshot = _completedTerrain;
			}
		}
		else if (encounterPlanningSnapshot != null)
		{
			_completedTerrain = null;
		}
		if (Pt99ArenaGuard.Active(encounterPlanningSnapshot))
		{
			vector2 = Pt99ArenaGuard.ClampGoal(encounterPlanningSnapshot, vector2);
            if (region==null && goal.EncounterId==encounterPlanningSnapshot.EncounterId &&
                Pt99ArenaGuard.Swapping(encounterPlanningSnapshot))
                vector2=Pt99ArenaGuard.Aim(encounterPlanningSnapshot,playerPos,vector2,speed);
			goal = goal with { Position = vector2 };
			budgetGoal = new Vector2(vector2.X, vector2.Z);
			CaptureDiagnosticContext(utcNow, vector2, playerPos, num3, speed);
		}
        if (LocalDodgeSafety.IsDrone(encounterPlanningSnapshot))
            encounterPlanningSnapshot = LocalDodgeSafety.PreferDroneMargin(encounterPlanningSnapshot,
                playerPos, speed, utcNow, _observedMap ?? _mapProvider());
		_diagnosticSnapshot = encounterPlanningSnapshot;
		if ((object)encounterPlanningSnapshot != null && !encounterPlanningSnapshot.BossDead && utcNow - encounterPlanningSnapshot.CapturedAt > MaxSnapshotAge)
		{
			InvalidatePlanning(utcNow);
			ReleaseDirect();
			Diag(utcNow, "waiting-snapshot");
			return NavigationState.StuckRepathing;
		}
		if (encounterPlanningSnapshot?.EncounterId != _snapshot?.EncounterId || encounterPlanningSnapshot?.Territory != _snapshot?.Territory || encounterPlanningSnapshot?.Arena != _snapshot?.Arena)
		{
			InvalidatePlanning(utcNow);
			if ((object)encounterPlanningSnapshot != null && encounterPlanningSnapshot.UsesDutyTerrain && !Pt99ArenaGuard.Active(encounterPlanningSnapshot) && _snapshot == null)
			{
				EncounterRoute route = _route;
				if ((object)route != null && route.Reason == "astar")
				{
					goto IL_0383;
				}
			}
			DropRoute();
		}
		goto IL_0383;
		IL_07b5:
        // Preserve the ordinary planner and follower as a live fallback. Only
        // the current, revalidated command goes through the same output gate.
        NavigationCommand? wingMove = haloMove;
        if (DragonHeads is { } heads && region == null && Eo30HeadTracker.Applies(_snapshot)
            && goal.EncounterId == _snapshot.EncounterId)
        {
            try
            {
                _wingRoute ??= new Eo30WingRoute();
                wingMove = _wingRoute.Select(heads, _snapshot, _observed, speed, planningGrid,
                    _route, _follower.Index, _record, _observation.BaseSpeed);
            }
            catch (Exception ex)
            {
                // A bad optional probe must not mask a lethal AOE command.
                DragonHeads = null;
                _record("eo30-wing-fallback", new { reason=ex.GetType().Name, ex.Message });
            }
        }
		if (!haloMove.HasValue && BossCasts!=null && region==null)
            wingMove = CheckBossWindow(goal.EncounterId, speed, planningGrid);
        if (!wingMove.HasValue && region==null && ExflammeusRoute.Matches(_snapshot))
            wingMove = EarlyExflammeus(speed,planningGrid);
        else if (!ExflammeusRoute.Matches(_snapshot)) _exflammeus?.Reset();
        if (!wingMove.HasValue && region==null &&
            (Eo10MineClearance.Matches(_snapshot) || Pt70HintGuard.Matches(_snapshot)))
            wingMove=ShortBossStep(goal.EncounterId,speed,planningGrid);
        else if (_mineStep!=null || _glowerStep!=null) ResetShortSteps();
        if (_route == null && !wingMove.HasValue)
		{
			ReleaseDirect();
			Diag(utcNow, _failure ?? "planning");
			return NavigationState.StuckRepathing;
		}
		NavigationCommand command = wingMove ?? _follower.Step(in _observed);
        if (!wingMove.HasValue && _route?.Reason==BudgetEscape.Reason)
            command=BudgetEscape.Settle(_snapshot,_route,_observed,command,planningGrid);
        if (region == null && _snapshot == null && LanternGuard?.Invoke(_observed.Position, command) == false)
        {
            DropRoute();
            ReleaseDirect();
            InvalidatePlanning(utcNow);
            Diag(utcNow, "hoh-lantern-fallback");
            return NavigationState.StuckRepathing;
        }
        if (BlastGuard?.Invoke(_observed.Position, command) == false)
        {
            DropRoute();
            ReleaseDirect();
            InvalidatePlanning(utcNow);
            _nextReplan = utcNow;
            Diag(utcNow, "blast-boundary-replan");
            return NavigationState.StuckRepathing;
        }
        if (LocalDodgeSafety.PullsBackToBlast(_snapshot,_observed.Position,command,utcNow))
        {
            ReleaseDirect();
            DropRoute();
            _nextReplan = utcNow;
            Diag(utcNow, "drone-hold-safe-distance");
            return NavigationState.Moving;
        }
		bool trapBlocked = false;
		CheckSightTraps(new Vector2(playerPos.X, playerPos.Z), command, ref trapBlocked);
		if (trapBlocked)
		{
			DropRoute();
			ReleaseDirect();
			InvalidatePlanning(utcNow);
			Diag(utcNow, "sight-trap-replan");
			return NavigationState.StuckRepathing;
		}
		if (!Pt99ArenaGuard.Allows(_snapshot, new Vector2(playerPos.X, playerPos.Z), command, _route, utcNow, speed))
		{
			DropRoute();
			ReleaseDirect();
			InvalidatePlanning(utcNow);
			_failure = "pt99-unsafe-command";
			Diag(utcNow, _failure);
			return NavigationState.StuckRepathing;
		}
		if (!OrthosArenaGuard.Allows(_snapshot, new Vector2(playerPos.X, playerPos.Z), command))
		{
			DropRoute();
			ReleaseDirect();
			_nextReplan = utcNow;
			Diag(utcNow, "orthos-unsafe-command");
			return NavigationState.StuckRepathing;
		}
		_routeIndex = _follower.Index;
		_commandedTarget = new Vector3(command.Target.X, playerPos.Y, command.Target.Y);
		float? correctionTargetY = null;
		if (command.Correction.HasValue)
		{
			correctionTargetY = ResolveCorrectionTargetY(playerPos, command.Correction.Value, region);
            if (!correctionTargetY.HasValue) command = command with { Correction = null };
		}
		bool hasActiveRegion = (_activeRegion ?? region) != null;
		NavigationCorrectionDecision correctionDecision = NavigationCorrectionDecision.Allow;
		bool correctionApplied = false;
		try
		{
			correctionDecision = NativeNavigationOutput.Apply(_direct, command, playerPos, _correctionGuard, _adoptedPlanId, correctionTargetY, hasActiveRegion);
			if (wingMove.HasValue || Pt99ArenaGuard.Active(_snapshot) || _route?.Reason==BudgetEscape.Reason) _direct.ClampFinalStep = true;
			if (NativeNavigationOutput.MustAbortForRejectedCorrection(correctionDecision, hasActiveRegion))
			{
				HandleRejectedCorrection(utcNow, playerPos, region, command, correctionTargetY ?? playerPos.Y, correctionDecision);
				return NavigationState.StuckRepathing;
			}
			correctionApplied = command.Correction.HasValue && correctionDecision == NavigationCorrectionDecision.Allow;
			_issuedPlanId = _adoptedPlanId;
            if (BossCasts!=null) ReportBossOutput(command,speed);
		}
		catch (Exception ex)
		{
			_failure = ex.Message;
			ReleaseDirect();
			_nextReplan = utcNow;
			Diag(utcNow, "controller-unavailable");
			return NavigationState.StuckRepathing;
		}
		if (command.Kind == NavigationCommandKind.Replan)
		{
			_movementWatchdog.Observe(utcNow, false, new Vector2(playerPos.X, playerPos.Z), new Vector2(command.Target.X, command.Target.Y), budgetGoal);
			_nextReplan = utcNow;
			Diag(utcNow, "game-driven-handoff");
			return NavigationState.Moving;
		}
		Vector2? correction = command.Correction;
		if (correction.HasValue && correctionApplied)
		{
			Vector2 valueOrDefault = correction.GetValueOrDefault();
			_observation.CorrectPosition(valueOrDefault);
			_record("coord-endpoint-correction", new
			{
				planId = _adoptedPlanId,
				fromX = playerPos.X,
				fromZ = playerPos.Z,
				toX = valueOrDefault.X,
				toZ = valueOrDefault.Y
			});
		}
		if (command.Kind == NavigationCommandKind.Move)
		{
			Vector2 value = command.Target - _observed.Position;
			if (value.LengthSquared() > 1E-06f)
			{
				_lastDirection = Vector2.Normalize(value);
			}
			bool activeDriving = _direct.Enabled && !_observed.MovementLocked && !_observed.PendingDisplacement && !_observed.ForcedMovement && !(region?.Holding ?? false);
			NavigationMovementWatchdogDecision watchdog = _movementWatchdog.Observe(utcNow, activeDriving, new Vector2(playerPos.X, playerPos.Z), new Vector2(command.Target.X, command.Target.Y), budgetGoal);
			if (watchdog.Action == NavigationMovementWatchdogAction.Recover)
			{
				BeginWatchdogRecovery(utcNow, playerPos, budgetGoal);
				return NavigationState.Moving;
			}
			if (watchdog.Action == NavigationMovementWatchdogAction.Fail)
			{
				_failure = "no-progress:movement-watchdog";
				InvalidatePlanning(utcNow);
				DropRoute();
				ReleaseDirect();
				_preparedPath = null;
				_record("coord-watchdog-failed", new
				{
					planId = _adoptedPlanId,
					player = Position(playerPos),
					target = Position(_commandedTarget),
					recoveries = watchdog.RecoveryAttempts,
					bestRemaining = Number(watchdog.BestRemaining)
				});
				Diag(utcNow, "no-progress:movement-watchdog");
				return NavigationState.Failed;
			}
			Diag(utcNow, "moving");
			return NavigationState.Moving;
		}
		_movementWatchdog.Observe(utcNow, false, new Vector2(playerPos.X, playerPos.Z), new Vector2(command.Target.X, command.Target.Y), budgetGoal);
		if (_observed.MovementLocked || _observed.PendingDisplacement || _observed.ForcedMovement)
		{
			NavigationSurface navigationSurface = this;
			DateTime now = utcNow;
			string state;
			if (_observed.ForcedMovement)
			{
				state = "native-displacement";
			}
			else
			{
				state = (_observed.MovementLocked ? "movement-locked" : "displacement-pending");
			}
			navigationSurface.Diag(now, state);
			return NavigationState.Moving;
		}
		bool flag = encounterPlanningSnapshot == null || encounterPlanningSnapshot.Arena.Contains(new WPos(playerPos.X, playerPos.Z) - encounterPlanningSnapshot.ArenaCenter);
		bool flag2 = (region?.Holding ?? (flag && new NavigationRange(num3).HasArrived(playerPos, vector2)))
			&& Pt99ArenaGuard.CanHold(_snapshot, _observed.Position, _route);
		NavigationSurface navigationSurface2 = this;
		DateTime now2 = utcNow;
		string state2;
		if (flag2)
		{
			state2 = "holding-in-range";
		}
		else
		{
			state2 = ((command.Kind == NavigationCommandKind.Complete) ? "replanning" : "waiting-seg");
		}
		navigationSurface2.Diag(now2, state2);
		if (command.Kind == NavigationCommandKind.Complete && !flag2)
		{
			EncounterRoute route = _route;
			if ((object)route != null && route.Reason == "attack-approach")
			{
				DropRoute();
			}
			// Do not reissue a spatial goal every frame when its snapped stop misses the radius.
			if (probe.HasValue && (route?.Reason is "astar" or HoardApproach.Alternate))
			{
				DropRoute();
				_nextReplan = utcNow + ReplanInterval;
			}
			else _nextReplan = utcNow;
			return NavigationState.StuckRepathing;
		}
		if (!flag2)
		{
			return NavigationState.Moving;
		}
		return NavigationState.Arrived;
		IL_0383:
		bool flag3 = encounterPlanningSnapshot != null && !encounterPlanningSnapshot.HasSameMovementConstraints(_snapshot);
        if (Pt99ArenaGuard.Swapping(encounterPlanningSnapshot) != Pt99ArenaGuard.Swapping(_snapshot))
        {
            InvalidatePlanning(utcNow);
            DropRoute();
            _nextReplan=utcNow;
            _record("pt99-color-goal",new { active=Pt99ArenaGuard.Swapping(encounterPlanningSnapshot),
                origin=Point(new Vector2(playerPos.X,playerPos.Z)), goal=Point(budgetGoal),speed });
        }
		_snapshot = encounterPlanningSnapshot;
		bool movementLocked = MechanicExecutionState.MovementBlocked || ((object)encounterPlanningSnapshot != null && encounterPlanningSnapshot.Hints?.HoldMovement(utcNow) == true);
		_observed = _observation.Capture(playerPos, utcNow, movementLocked, (object)encounterPlanningSnapshot != null && encounterPlanningSnapshot.Hints?.PendingKnockback == true);
		ObserveRouteDiscontinuity(utcNow, playerPos);
		// Refresh terrain before the watchdog can issue its own retreat on a lift frame.
		NavBitmap navBitmap = _mapProvider();
		if (navBitmap != null && !navBitmap.ContainsWorld(playerPos))
		{
			navBitmap = null;
		}
		if (navBitmap != _observedMap)
		{
			_observedMap = navBitmap;
			InvalidatePlanning(utcNow);
			DropRoute();
		}
		planningGrid = GetTemporaryPlanningGrid(navBitmap, utcNow);
		ApplySightTraps(ref planningGrid, utcNow);
        if (LanternTerrain != null)
        {
            if (region == null && _snapshot == null && planningGrid != null)
                planningGrid = LanternTerrain(planningGrid);
            var lampGrid = planningGrid as HohLanternGrid;
            if (!ReferenceEquals(_lastLampGrid, lampGrid))
            {
                _lastLampGrid = lampGrid;
                InvalidatePlanning(utcNow);
                DropRoute();
                _nextReplan = utcNow;
            }
        }
        // Only the actual PT70 module can publish a halo override. Stop old
        // watchdog moves before they can issue an out-of-hole command.
        if (region==null && Pt70HintGuard.Matches(_snapshot))
        {
            bool manual=_direct.WasCancelledByUser || Movement.UserMovementInput.IsActive;
            if (Pt70HintGuard.Select(_snapshot,_observed,speed,planningGrid,manual) is { } halo)
            {
                if (_direct.WasCancelledByUser) _direct.ClearCancellation();
                if (!_pt70Active)
                {
                    InvalidatePlanning(utcNow);
                    DropRoute();
                    _movementWatchdog.ResetProgress();
                    _pt70Active=true;
                }
                _watchdogRetreatPoint=null;
                haloMove=_pt70Handoff.Resolve(_snapshot.EncounterId,_observed,halo);
                if (_pt70Remaining!=halo.Remaining || _pt70Phase!=halo.Phase || utcNow>=_pt70NextLog)
                {
                    _pt70Phase=halo.Phase;
                    _pt70Remaining=halo.Remaining;
                    _pt70NextLog=utcNow.AddSeconds(1);
                    _record("pt70-halo-route",new {encounter=_snapshot.EncounterId,phase=halo.Phase,
                        current=Point(halo.Center),remaining=halo.Remaining,activation=halo.At,clearance=halo.Clearance,
                        from=Point(_observed.Position),to=Point(haloMove.Value.Target),speed,slack=halo.Slack,settling=haloMove.Value!=halo.Command,
                        knockbacks=_snapshot.Knockbacks.Length,manual});
                }
            }
        }
        if (_pt70Active && !haloMove.HasValue)
        {
            _pt70Active=false;
            _pt70Handoff=default;
            _nextReplan=utcNow;
            _pt70NextLog=default;
            _movementWatchdog.ResetProgress();
        }
		if (_watchdogRetreatPoint.HasValue)
		{
			bool retreatInterrupted = BlastGuard?.Invoke(_observed.Position, new NavigationCommand(NavigationCommandKind.Move,
                new Vector2(_watchdogRetreatPoint.Value.X, _watchdogRetreatPoint.Value.Z))) == false || Pt99ArenaGuard.Active(_snapshot) || OrthosArenaGuard.Active(_snapshot) || _observed.MovementLocked || _observed.PendingDisplacement || _observed.ForcedMovement || (region != null && region.Holding);
			bool retreatFinished = utcNow >= _watchdogRetreatUntil
				|| Vector2.Distance(new Vector2(playerPos.X, playerPos.Z), new Vector2(_watchdogRetreatPoint.Value.X, _watchdogRetreatPoint.Value.Z)) <= 0.15f;
			bool retreatBlocked = false;
			CheckSightTraps(_observed.Position, new NavigationCommand(NavigationCommandKind.Move,
				new Vector2(_watchdogRetreatPoint.Value.X, _watchdogRetreatPoint.Value.Z)), ref retreatBlocked);
			if (!retreatInterrupted && !retreatFinished && region == null && _snapshot == null &&
				LanternGuard?.Invoke(_observed.Position, new NavigationCommand(NavigationCommandKind.Move,
					new Vector2(_watchdogRetreatPoint.Value.X, _watchdogRetreatPoint.Value.Z))) == false) retreatBlocked = true;
			if (retreatInterrupted || retreatFinished || retreatBlocked)
			{
				_watchdogRetreatPoint = null;
				_movementWatchdog.ResetProgress();
				_nextReplan = utcNow;
			}
			else
			{
				NativeNavigationOutput.Apply(_direct, new NavigationCommand(NavigationCommandKind.Move, new Vector2(_watchdogRetreatPoint.Value.X, _watchdogRetreatPoint.Value.Z)), playerPos);
				CaptureDiagnosticContext(utcNow, _watchdogRetreatPoint.Value, playerPos, num3, speed);
				Diag(utcNow, "watchdog-retreat");
				return NavigationState.Moving;
			}
		}
		bool flag4 = _observed.PendingDisplacement || _observed.ForcedMovement;
		if (flag4 != _displacementHeld)
		{
			InvalidatePlanning(utcNow);
			DropRoute();
		}
		_displacementHeld = flag4;
		bool flag5 = _observed.MovementLocked && !flag4;
		bool flag6 = _inputLocked && !flag5;
		_inputLocked = flag5;
		bool flag7 = goal.Replaces(_goal);
		_goal = goal;
		if ((flag7 && region == null) || (object)path != _preparedPath)
		{
			InvalidatePlanning(utcNow);
			if (region == null)
			{
				DropRoute();
			}
		}
		_preparedPath = path;
		if (flag5)
		{
			ReleaseDirect();
			Diag(utcNow, "movement-locked");
			return NavigationState.Moving;
		}
		if (haloMove.HasValue)
        {
            probe=null;
            goto IL_07b5;
        }
        if (flag3 | flag6)
		{
			_nextReplan = utcNow;
			EncounterRoute route2 = _route;
			if ((object)route2 != null && !NavigationPlanner.CanStart(route2, in _observed, _follower.CopyForPrediction().Step(in _observed), encounterPlanningSnapshot, _currentTerrain, speed, ReplanInterval.TotalSeconds, _routeSnapshot))
			{
				DropRoute();
			}
		}
		bool flag8 = region != null && region == _attackRegion && navBitmap != null && encounterPlanningSnapshot == null && !flag4 && !new NavigationRange(num3).Contains(playerPos, vector2);
		EncounterRoute route3 = _route;
		if ((object)route3 != null && route3.Reason == "attack-approach" && (!flag8 || !AttackApproachMakesProgress(route3, new Vector2(vector2.X, vector2.Z))))
		{
			DropRoute();
		}
		probe = region == null && encounterPlanningSnapshot == null && !flag4 && goal.EncounterId == 0
			? HoardApproach.Match(ActiveProbe(), vector2) : null;
		CompleteBackgroundPlan(utcNow, speed, encounterPlanningSnapshot, flag8, probe, out bool blockedProbe);
		if (_supplement?.Pending == true && region == null && _pendingPlan == null)
			CompleteSupplement(utcNow, speed, encounterPlanningSnapshot);
		if (blockedProbe)
		{
			// Exactly one failure per finished search. NavigateOp owns the retry limit.
			_failure = HoardApproach.Blocked;
			_nextReplan = utcNow + HoardApproach.Retry;
			DropRoute();
			ReleaseDirect();
			Diag(utcNow, _failure);
			return NavigationState.Failed;
		}
		if (TryConsumeBlockedApproachFailure(utcNow))
		{
			return NavigationState.Failed;
		}
		if ((region != null || _pendingPlan == null) && (utcNow >= _nextReplan || (region != null && region.Searching && encounterPlanningSnapshot == null)))
		{
			_nextReplan = utcNow + ReplanInterval;
			NavigationRequest request = new NavigationRequest(utcNow, new Vector2(playerPos.X, playerPos.Z), new Vector2(vector2.X, vector2.Z), num3, speed, planningGrid, encounterPlanningSnapshot)
			{
				Region = region,
				PlayerHeight = playerPos.Y,
				PlayerId = _playerId(),
				Observation = _observed,
				Continuation = _route,
				ContinuationIndex = _follower.Index,
				Follower = _follower,
				PreparedPath = path
			};
			// A delayed hold can consume the entire opening before the first spikes.
			// Evaluate the bounded escape on the live observation, after displacement.
			if (Pt99ArenaGuard.Escape(request) is { } escape)
			{
				long id = ++_planSequence;
				DateTime completed = DateTime.UtcNow;
				var plan = new PlanCompletion(escape, utcNow, completed, (completed - utcNow).TotalMilliseconds,
					planningGrid, Array.Empty<Vector3>(), new PlannerDiagnostics("pt99-local", escape.Reason,
						0, 0, null, 0, 0, 0, false, 0), null);
				RecordPlan(id, _generation, request, _lastDirection, plan,
					escape.Kind == EncounterRouteKind.Ready ? "adopted" : "no-route", completed);
				AdoptPlan(id, request, plan);
			}
			else if (region == null)
			{
				// A temporary collision can outlive all six fast retries. The TW
				// trap layer can wrap this grid, so check the underlying surface too.
				StartBackgroundPlan(request, _temporaryPlanningGrid == null ? probe : null);
			}
			else
			{
				PlanRegion(in request);
				if (TryConsumeBlockedApproachFailure(utcNow))
				{
					return NavigationState.Failed;
				}
				if (flag8 && _pendingPlan == null && _route == null && region.Searching)
				{
					correction = _lastAttackApproachGoal;
					if (correction.HasValue)
					{
						Vector2 valueOrDefault2 = correction.GetValueOrDefault();
						if (!(Vector2.DistanceSquared(request.Goal, valueOrDefault2) > 0.01f))
						{
							goto IL_07b5;
						}
					}
					_lastAttackApproachGoal = request.Goal;
					StartBackgroundPlan(request with
					{
						Region = null,
						AttackApproachTarget = region.TargetId
					});
				}
			}
		}
		goto IL_07b5;
	}

	private void DropRoute()
	{
		_route = null;
		_routeSnapshot = null;
		_follower.Reset();
		_routeIndex = 0;
		_displayPath.Clear();
	}

	private void ObserveRouteDiscontinuity(DateTime utcNow, Vector3 playerPos)
	{
		bool lockChanged = _lastMovementLocked != _observed.MovementLocked;
		bool forcedChanged = _lastForcedMovement != _observed.ForcedMovement;
		bool abrupt = _lastFramePlayerPosition.HasValue && NavigationBridgeSafety.IsAbruptDisplacement(_lastFramePlayerPosition.Value, playerPos);
		string reason = null;
		if (!IsContinuationGeometryValid(playerPos))
		{
			reason = "leg-deviation";
		}
		else if (lockChanged)
		{
			reason = _observed.MovementLocked ? "movement-locked-enter" : "movement-locked-exit";
		}
		else if (forcedChanged)
		{
			reason = _observed.ForcedMovement ? "forced-movement-enter" : "forced-movement-exit";
		}
		else if (abrupt)
		{
			reason = "abrupt-displacement";
		}
		if (reason != null)
		{
			bool hadState = _route != null || _direct.Enabled || _pendingPlan != null;
			_watchdogRetreatPoint = null;
			if (hadState)
			{
				InvalidatePlanning(utcNow);
				DropRoute();
				ReleaseDirect();
				_movementWatchdog.ResetProgress();
				if (abrupt || lockChanged || forcedChanged)
				{
					_correctionGuard.Reset();
				}
				Vector3 previous = _lastFramePlayerPosition ?? playerPos;
				Vector3 delta = playerPos - previous;
				double distance2d = Math.Sqrt(delta.X * delta.X + delta.Z * delta.Z);
				double dtMs = _lastFrameSampleUtc == default ? -1.0 : (utcNow - _lastFrameSampleUtc).TotalMilliseconds;
				_record("coord-continuation-dropped", new
				{
					reason,
					player = Position(playerPos),
					previous = _lastFramePlayerPosition.HasValue ? Position(previous) : null,
					delta,
					distance2d,
					distance3d = delta.Length(),
					dtMs,
					routeSource = _route?.Reason ?? (_direct.Enabled ? "direct" : (_pendingPlan != null ? "pending-plan" : "none")),
					callerTag = "NavigationSurface.NavigateCore",
					currentYOffset = CombatPositionNavigation.CurrentYOffset,
					directEnabled = _direct.Enabled,
					pendingPlan = _pendingPlan != null,
					planId = _adoptedPlanId,
					followIndex = _follower.Index
				});
				Diag(utcNow, "continuation-dropped");
			}
		}
		_lastMovementLocked = _observed.MovementLocked;
		_lastForcedMovement = _observed.ForcedMovement;
		_lastFramePlayerPosition = playerPos;
		_lastFrameSampleUtc = utcNow;
	}

	private bool IsContinuationGeometryValid(Vector3 playerPos)
	{
		EncounterRoute route = _route;
		if ((object)route == null)
		{
			return true;
		}
		EncounterRoutePoint[] points = route.Points;
		int index = _follower.Index;
		if (points == null || index < 0 || index + 1 >= points.Length)
		{
			return true;
		}
		Vector2 from = points[index].Position;
		Vector2 to = points[index + 1].Position;
		float fromY = playerPos.Y;
		float toY = playerPos.Y;
		NavBitmap map = _mapProvider();
		if (map != null)
		{
			if (TrySampleGroundY(map, from, playerPos.Y, out float sampledFromY))
			{
				fromY = sampledFromY;
			}
			if (TrySampleGroundY(map, to, playerPos.Y, out float sampledToY))
			{
				toY = sampledToY;
			}
		}
		return NavigationBridgeSafety.IsPlayerOnLeg(new Vector2(playerPos.X, playerPos.Z), from, to, playerPos.Y, fromY, toY);
	}

	private static bool TrySampleGroundY(NavBitmap map, Vector2 point, float referenceY, out float groundY)
	{
		Vector3? ground = CombatPositionNavigation.BitmapGroundPoint(map, new Vector3(point.X, referenceY, point.Y), 0.4f, 1.6f);
		if (ground.HasValue)
		{
			groundY = ground.Value.Y;
			return true;
		}
		groundY = referenceY;
		return false;
	}

    private static Vector3? RegionStand(NavigationRegionGoal? region) =>
        region?.Path?.Points is { Length: > 0 } points ? points[^1] : null;

    // A timed local dodge can leave the attack or chest region completely.
    // A height is only an anchor at the same XZ. In particular the 30y escape
    // from Orthosystem gamma can end in a different room from the attack stand.
    internal static bool LocalDetour(EncounterPlanningSnapshot? snapshot, EncounterRoute? route,
        Vector2 point, Vector3? stand) =>
        snapshot is { UsesDutyTerrain: true, EncounterId: 0, Hazards.Length: > 0 } &&
        route is { Timed: true, EncounterId: 0 } && stand is Vector3 s &&
        float.IsFinite(s.X) && float.IsFinite(s.Y) && float.IsFinite(s.Z) &&
        Vector2.DistanceSquared(point,new Vector2(s.X,s.Z)) > 0.25f * 0.25f;

    internal static float? CorrectionHeight(Vector3 player, Vector2 endpoint, Vector3? stand,
        EncounterPlanningSnapshot? snapshot, EncounterRoute? route, NavigationGroundHeightProjector? project)
    {
        bool detour = LocalDetour(snapshot,route,endpoint,stand);
        if (!detour && stand.HasValue) return stand.Value.Y;
        float? sampled = project?.Invoke(new Vector3(endpoint.X,player.Y,endpoint.Y),player.Y);
        if (sampled.HasValue) return sampled.Value;
        // Do not write an unverified position for a local detour.
        return detour || (snapshot is { UsesDutyTerrain:true, EncounterId:0, Hazards.Length:>0 } &&
            route is { Timed:true, EncounterId:0 }) ? null : player.Y;
    }

    private float? ResolveCorrectionTargetY(Vector3 playerPos, Vector2 endpoint, NavigationRegionGoal region)
    {
        NavBitmap map = _observedMap ?? _mapProvider();
        return CorrectionHeight(playerPos,endpoint,RegionStand(region),_routeSnapshot,_route,
            (seed,referenceY) => map != null && TrySampleGroundY(map,endpoint,referenceY,out float y) ? y : null);
    }

	private void HandleRejectedCorrection(DateTime utcNow, Vector3 playerPos, NavigationRegionGoal region, NavigationCommand command, float correctionTargetY, NavigationCorrectionDecision decision)
	{
		Vector3 endpoint = new Vector3(command.Correction.Value.X, correctionTargetY, command.Correction.Value.Y);
		NavigationRegionGoal activeRegion = _activeRegion ?? region;
        var stand = RegionStand(activeRegion);
        bool detour = LocalDetour(_routeSnapshot,_route,command.Correction.Value,stand);
        if (!detour) activeRegion?.Reject(endpoint);
		ReleaseDirect();
		InvalidatePlanning(utcNow);
		DropRoute();
		_preparedPath = null;
		_movementWatchdog.ResetProgress();
		_failure = decision == NavigationCorrectionDecision.CrossLayerRejected ? "correction-layer-rejected" : "correction-repeat-rejected";
		_record("coord-correction-rejected", new
		{
			planId = _adoptedPlanId,
			decision = decision.ToString(),
            localDetour = detour,
            regionStand = stand.HasValue ? Position(stand.Value) : null,
			player = Position(playerPos),
			endpoint = Position(endpoint)
		});
		Diag(utcNow, _failure);
		_nextReplan = utcNow;
	}

	private bool IsBlockedAttackRoute(ulong targetId, EncounterRoute? route, DateTime nowUtc)
	{
		if (targetId == 0L || route?.Points == null || route.Points.Length == 0)
		{
			return false;
		}
		List<Vector2> points = new List<Vector2>(route.Points.Length);
		for (int i = 0; i < route.Points.Length; i++)
		{
			points.Add(route.Points[i].Position);
		}
		return _blockedApproaches.IsBlockedInPoints(targetId, points, nowUtc);
	}

	private bool IsBlockedPreparedPath(ulong targetId, NavigationPath? path, DateTime nowUtc)
	{
		if (targetId == 0L || path?.Points == null || path.Points.Length == 0)
		{
			return false;
		}
		List<Vector2> points = new List<Vector2>(path.Points.Length);
		for (int i = 0; i < path.Points.Length; i++)
		{
			Vector3 point = path.Points[i];
			points.Add(new Vector2(point.X, point.Z));
		}
		return _blockedApproaches.IsBlockedInPoints(targetId, points, nowUtc);
	}

	private static bool HasRegionGroundPath(NavigationRegionGoal? region)
	{
		return region?.Path?.Points != null && region.Path.Points.Length > 0;
	}

	private ulong ResolveApproachTargetId(in NavigationRequest request)
	{
		if (request.Region != null)
		{
			return request.Region == _attackRegion ? request.Region.TargetId : 0L;
		}
		return request.AttackApproachTarget;
	}

	private INavigationGrid? GetTemporaryPlanningGrid(NavBitmap? navBitmap, DateTime utcNow)
	{
		if (navBitmap == null)
		{
			if (_lastTemporaryObstacleMap != null)
			{
				_temporaryObstacles.Reset();
			}
			_temporaryPlanningGrid = null;
			_temporaryGridInner = null;
			_temporaryGridVersion = -1L;
			return null;
		}
		if (_lastTemporaryObstacleMap != null && !ReferenceEquals(_lastTemporaryObstacleMap, navBitmap))
		{
			// The underlying floor/layout map changed. Its cells no longer describe the old collision.
			_temporaryObstacles.Reset();
			_temporaryPlanningGrid = null;
			_temporaryGridInner = null;
			_temporaryGridVersion = -1L;
		}
		_lastTemporaryObstacleMap = navBitmap;
		_temporaryObstacles.Prune(utcNow);
		if (!_temporaryObstacles.HasActiveObstacles(utcNow))
		{
			_temporaryPlanningGrid = null;
			_temporaryGridInner = null;
			_temporaryGridVersion = -1L;
			return navBitmap;
		}
		if (_temporaryPlanningGrid == null || !ReferenceEquals(_temporaryGridInner, navBitmap) || _temporaryGridVersion != _temporaryObstacles.Version)
		{
			_temporaryPlanningGrid = new TemporaryBlockedNavigationGrid(navBitmap, _temporaryObstacles, _temporaryObstacles.Version, () => DateTime.UtcNow);
			_temporaryGridInner = navBitmap;
			_temporaryGridVersion = _temporaryObstacles.Version;
		}
		return _temporaryPlanningGrid;
	}

	private void ResetBlockedApproachSkipTracking()
	{
		_blockedApproachConsecutiveSkips = 0;
		_blockedApproachFirstSkipAtUtc = default(DateTime);
		_blockedApproachSkipTargetId = 0L;
		_blockedApproachFailurePending = false;
	}

	private bool RegisterBlockedApproachSkip(ulong targetId, long planId, string routeReason, string source, DateTime nowUtc)
	{
		if (targetId == 0L)
		{
			return false;
		}
		if (_blockedApproachConsecutiveSkips == 0 || _blockedApproachSkipTargetId != targetId)
		{
			_blockedApproachSkipTargetId = targetId;
			_blockedApproachConsecutiveSkips = 0;
			_blockedApproachFirstSkipAtUtc = nowUtc;
		}
		_blockedApproachConsecutiveSkips++;
		double elapsedSeconds = Math.Max(0.0, (nowUtc - _blockedApproachFirstSkipAtUtc).TotalSeconds);
		if (!NavigationBridgeSafety.ShouldFailBlockedApproach(_movementWatchdog.RecoveryAttempts, _blockedApproachConsecutiveSkips, elapsedSeconds))
		{
			return false;
		}
		_failure = NavigationBridgeSafety.BlockedApproachFailureReason;
		_blockedApproachFailurePending = true;
		InvalidatePlanning(nowUtc);
		DropRoute();
		ReleaseDirect();
		_preparedPath = null;
		_watchdogRetreatPoint = null;
		_movementWatchdog.ResetProgress();
		_nextReplan = nowUtc;
		_record("coord-blocked-approach-failed", new
		{
			planId,
			targetId,
			routeReason,
			source,
			consecutiveSkips = _blockedApproachConsecutiveSkips,
			elapsedSeconds,
			recoveryAttempts = _movementWatchdog.RecoveryAttempts
		});
		return true;
	}

	private bool TryConsumeBlockedApproachFailure(DateTime nowUtc)
	{
		if (!_blockedApproachFailurePending)
		{
			return false;
		}
		_blockedApproachFailurePending = false;
		ReleaseDirect();
		Diag(nowUtc, NavigationBridgeSafety.BlockedApproachFailureReason);
		return true;
	}

	private void BeginWatchdogRecovery(DateTime utcNow, Vector3 playerPos, Vector2 goal)
	{
		NavigationRegionGoal activeRegion = _activeRegion;
		if (activeRegion?.Path?.Points != null && activeRegion.Path.Points.Length > 0)
		{
			Vector3 failedStand = activeRegion.Path.Points[^1];
			activeRegion.Reject(failedStand);
			if (activeRegion == _attackRegion)
			{
				ulong targetId = activeRegion.TargetId;
				_blockedApproaches.Block(targetId, new Vector2(_commandedTarget.X, _commandedTarget.Z), utcNow);
				_blockedApproaches.Block(targetId, new Vector2(failedStand.X, failedStand.Z), utcNow);
			}
		}
		else if (activeRegion != null && activeRegion == _attackRegion)
		{
			_blockedApproaches.Block(activeRegion.TargetId, new Vector2(_commandedTarget.X, _commandedTarget.Z), utcNow);
		}
		_lastAttackApproachGoal = null;
		Vector3? retreat = null;
		EncounterRoute route = _route;
		int previousIndex = _follower.Index - 1;
		if ((object)route != null && previousIndex >= 0 && previousIndex < route.Points.Length)
		{
			Vector2 previous = route.Points[previousIndex].Position;
			float previousDistance = Vector2.Distance(new Vector2(playerPos.X, playerPos.Z), previous);
			NavBitmap map = _mapProvider();
			if (previousDistance >= 0.2f && previousDistance <= 2.0f && map != null && map.CanTraverse(playerPos, new Vector3(previous.X, playerPos.Y, previous.Y)))
			{
				if (!TrySampleGroundY(map, previous, playerPos.Y, out float previousY) || NavigationBridgeSafety.IsCorrectionLayerAllowed(playerPos.Y, previousY))
				{
					retreat = new Vector3(previous.X, playerPos.Y, previous.Y);
				}
			}
		}
		if (!retreat.HasValue)
		{
			Vector3 sideStep = default;
			if (TryFindWatchdogRetreatPoint(playerPos, goal, out sideStep))
			{
				retreat = sideStep;
			}
		}
		Vector2 playerXZ = new Vector2(playerPos.X, playerPos.Z);
		Vector2 towardDestination = new Vector2(_commandedTarget.X, _commandedTarget.Z);
		if (Vector2.DistanceSquared(towardDestination, playerXZ) <= 1e-6f)
		{
			towardDestination = goal;
		}
		Vector2? retreatXZ = retreat.HasValue ? new Vector2?(new Vector2(retreat.Value.X, retreat.Value.Z)) : null;
		_temporaryObstacles.BlockCollision(playerXZ, towardDestination, utcNow, retreatXZ);
		ReleaseDirect();
		InvalidatePlanning(utcNow);
		DropRoute();
		_preparedPath = null;
		_movementWatchdog.ResetProgress();
		_watchdogRetreatPoint = retreat;
		_watchdogRetreatUntil = utcNow.AddMilliseconds(650L);
		_record("coord-watchdog-recovery", new
		{
			planId = _adoptedPlanId,
			player = Position(playerPos),
			goal = Position(goal),
			retreat = retreat.HasValue ? Position(retreat.Value) : null,
			attempts = _movementWatchdog.RecoveryAttempts
		});
		Diag(utcNow, retreat.HasValue ? "watchdog-recovery" : "watchdog-recovery-no-retreat");
	}

	private bool TryFindWatchdogRetreatPoint(Vector3 playerPos, Vector2 goal, out Vector3 point)
	{
		point = default;
		NavBitmap map = _mapProvider();
		if (map == null)
		{
			return false;
		}
		Vector2 player2 = new Vector2(playerPos.X, playerPos.Z);
		Vector2 towardGoal = goal - player2;
		if (towardGoal.LengthSquared() > 1e-6f)
		{
			towardGoal = Vector2.Normalize(towardGoal);
		}
		float bestScore = float.NegativeInfinity;
		bool found = false;
		for (int i = 0; i < 16; i++)
		{
			float angle = (float)(Math.PI * 2.0 * i / 16.0);
			Vector2 direction = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
			Vector3 seed = new Vector3(playerPos.X + direction.X * 0.7f, playerPos.Y, playerPos.Z + direction.Y * 0.7f);
			Vector3? ground = CombatPositionNavigation.BitmapGroundPoint(map, seed, 0.4f, 1.6f);
			if (!ground.HasValue)
			{
				continue;
			}
			Vector3 candidate = ground.Value;
			float distance = Vector2.Distance(player2, new Vector2(candidate.X, candidate.Z));
			if (distance < 0.35f || distance > 1.0f || !NavigationBridgeSafety.IsCorrectionLayerAllowed(playerPos.Y, candidate.Y))
			{
				continue;
			}
			if (!map.CanTraverse(playerPos, candidate))
			{
				continue;
			}
			float forward = Vector2.Dot(direction, towardGoal);
			float score = -forward + distance * 0.1f;
			if (!found || score > bestScore)
			{
				found = true;
				bestScore = score;
				point = candidate;
			}
		}
		return found;
	}

	private void ReleaseDirect()
	{
		if (_direct.Enabled)
		{
			_direct.Release();
		}
	}

	private void Diag(DateTime now, string state)
	{
		RecordDiagnosticState(now, state);
	}

	internal void CancelAttack(ulong targetId)
	{
		NavigationRegionGoal attackRegion = _attackRegion;
		if (attackRegion != null && _activeRegion == attackRegion && attackRegion.TargetId == targetId)
		{
			Cancel();
		}
	}

	public void Cancel()
	{
        ResetShortSteps();
        if (BossCasts!=null) ResetBossWindow();
        _exflammeus?.Reset();
        _pt70Active=false;
        _pt70Handoff=default;
        _pt70NextLog=default;
		MovementCancelled?.Invoke();
		NavigationRegionGoal activeRegion = _activeRegion;
		if (activeRegion != null)
		{
			activeRegion.Reset();
			if (activeRegion == _attackRegion)
			{
				FailedStands.Clear();
				AttackSuspended?.Invoke();
			}
			_activeRegion = null;
		}
		if (_route != null || _direct.Enabled)
		{
			Diag(DateTime.UtcNow, "cancel-requested");
		}
		InvalidatePlanning(default);
		_preparedPath = null;
		_failure = null;
		_observedMap = null;
		DropRoute();
		ReleaseDirect();
		_correctionGuard.Reset();
		_movementWatchdog.Reset();
		_blockedApproaches.Reset();
		ResetBlockedApproachSkipTracking();
		_watchdogRetreatPoint = null;
		_lastFramePlayerPosition = null;
		_lastMovementLocked = false;
		_lastForcedMovement = false;
	}

	public void Dispose()
	{
		if (!_disposed)
		{
			Cancel();
			_temporaryObstacles.Reset();
			_temporaryPlanningGrid = null;
			_temporaryGridInner = null;
			_temporaryGridVersion = -1L;
			_lastTemporaryObstacleMap = null;
			_supplement?.Dispose();
			DrainOnDispose();
			_observation.Reset();
			_disposed = true;
			_direct.AfterWalkInput = null;
			_direct.Dispose();
		}
	}

	private void CaptureDiagnosticContext(DateTime now, Vector3 destination, Vector3 position, float radius, float speed)
	{
		_diagnosticAtUtc = now;
		_diagnosticGoal = destination;
		_diagnosticPosition = position;
		_diagnosticRadius = radius;
		_diagnosticSpeed = speed;
		_diagnosticSnapshot = null;
	}

	private void OnNativeWrite()
	{
		_nativeWrites++;
		_nativeWriteAtUtc = DateTime.UtcNow;
		_nativeWritePlanId = _issuedPlanId;
		_nativeAppliedInput = _direct.LastAppliedInput;
		_nativeUpstreamInput = _direct.LastUserInput;
		_nativeWriteDestination = _direct.DesiredPosition;
	}

	private PlanCompletion MeasurePlan(NavigationPlanner planner, NavigationRequest request, CancellationToken token,
		ObjectiveSiteKind? probe = null)
	{
		DateTime utcNow = DateTime.UtcNow;
		long timestamp = Stopwatch.GetTimestamp();
		EncounterRoute route = planner.Plan(in request, token);
		if (probe.HasValue)
			route = _hoardApproach.Resolve(in request, route, probe.Value, token);
		route = OrthosArenaGuard.ResolveReentry(in request, route, planner.CurrentTerrain);
		route = Pt99ArenaGuard.Validate(request, route);
		double totalMilliseconds = Stopwatch.GetElapsedTime(timestamp).TotalMilliseconds;
		DateTime utcNow2 = DateTime.UtcNow;
		INavigationGrid? currentTerrain = planner.CurrentTerrain;
		IReadOnlyList<Vector3> rawPath;
		if (route.Reason is HoardApproach.Alternate or HoardApproach.Blocked)
		{
			rawPath = route.Points.Select(p => new Vector3(p.Position.X, request.PlayerHeight, p.Position.Y)).ToArray();
		}
		else if (request.Region == null)
		{
			IReadOnlyList<Vector3> readOnlyList = ((planner.RawPath.Count == 0) ? Array.Empty<Vector3>() : planner.RawPath.ToArray());
			rawPath = readOnlyList;
		}
		else
		{
			rawPath = planner.RawPath;
		}
		return new PlanCompletion(route, utcNow, utcNow2, totalMilliseconds, currentTerrain, rawPath, new PlannerDiagnostics(planner),
			OrthosArenaGuard.Inspect(request.Encounter, request.Position, route));
	}

	private void RecordPlan(long id, int generation, in NavigationRequest request, Vector2 previousDirection, PlanCompletion? completion, string decision, DateTime observedAt)
	{
		EncounterPlanningSnapshot encounter = request.Encounter;
		if ((object)encounter != null)
		{
			EncounterRouteRequest request2 = new EncounterRouteRequest(encounter, request.Now, request.PlayerId, request.Position, request.Goal, request.GoalRadius, request.Speed, previousDirection)
			{
				Observation = request.Observation
			};
			_record("coord-encounter-plan", BuildPlanRecord(id, generation, _generation, request2, completion, decision, observedAt, null));
		}
		else if (request.Region == null && (decision != "adopted" || completion?.Diagnostics.Work != "reuse"))
		{
			_record("coord-spatial-plan", new
			{
				arenaSafety = Pt99ArenaGuard.Inspect(_diagnosticSnapshot, request.Position, request.Goal, completion?.Route),
				planId = id,
				generation = generation,
				decision = decision,
				observedAtUtc = observedAt,
				requestedAtUtc = request.Now,
				startedUtc = completion?.StartedUtc,
				completedUtc = completion?.CompletedUtc,
				computeMs = completion?.ComputeMilliseconds,
				reason = completion?.Route.Reason,
				attackApproachTarget = ((request.AttackApproachTarget == 0L) ? ((ulong?)null) : new ulong?(request.AttackApproachTarget)),
				start = Position(request.Position),
				goal = Position(request.Goal),
				stand = completion?.Route is { Reason: HoardApproach.Alternate } alternate ? Position(alternate.Points[^1].Position) : null
			});
		}
	}

	private static object Position(Vector2 p)
	{
		return new
		{
			x = Number(p.X),
			z = Number(p.Y)
		};
	}

	private static object Position(Vector3 p)
	{
		return new
		{
			x = Number(p.X),
			y = Number(p.Y),
			z = Number(p.Z)
		};
	}

	private static object Position(WPos p)
	{
		return new
		{
			x = Number(p.X),
			z = Number(p.Z)
		};
	}

	private static object Input(Vector2 p)
	{
		return new
		{
			left = Number(p.X),
			forward = Number(p.Y)
		};
	}

	private static float? Number(float value)
	{
		if (!float.IsFinite(value))
		{
			return null;
		}
		return value;
	}

	private static double? Number(double value)
	{
		if (!double.IsFinite(value))
		{
			return null;
		}
		return value;
	}

	private static object? RegionSearch(NavigationRegionGoal region, DateTime now)
	{
		(long, DateTime, Vector3, int, double, int, int, int, GridSearchStatus, string) searchProgress = region.SearchProgress;
		if (searchProgress.Item1 == 0L)
		{
			return null;
		}
		return new
		{
			searchId = searchProgress.Item1,
			startedUtc = searchProgress.Item2,
			searchTarget = Position(searchProgress.Item3),
			elapsedMs = (region.Searching ? new double?((now - searchProgress.Item2).TotalMilliseconds) : ((double?)null)),
			slices = searchProgress.Item4,
			computeMs = searchProgress.Item5,
			expanded = searchProgress.Item6,
			projections = searchProgress.Item7,
			missingGround = searchProgress.Item8,
			status = searchProgress.Item9.ToString(),
			Failure = searchProgress.Item10
		};
	}

	private static object? Displacement(NativeDisplacementObservation? value)
	{
		if (value.HasValue)
		{
			NativeDisplacementObservation valueOrDefault = value.GetValueOrDefault();
			return new
			{
				target = Position(valueOrDefault.Target),
				ObservedAt = valueOrDefault.ObservedAt,
				ReceivedAt = valueOrDefault.ReceivedAt,
				MovementStart = valueOrDefault.MovementStart,
				end = valueOrDefault.End,
				duration = Number(valueOrDefault.Duration),
				progress = Number(valueOrDefault.Progress),
				remainingDistance = Number(valueOrDefault.RemainingDistance),
				Native = valueOrDefault.Native,
				ActionId = valueOrDefault.ActionId,
				GlobalSequence = valueOrDefault.GlobalSequence
			};
		}
		return null;
	}

	private static object? Geometry(EncounterHazardGeometry? geometry)
	{
		if ((object)geometry == null)
		{
			return null;
		}
		return new
		{
			kind = geometry.Kind,
			origin = new
			{
				x = Number(geometry.OriginX),
				z = Number(geometry.OriginZ)
			},
			rotationRadians = Number(geometry.RotationRadians),
			innerRadius = Number(geometry.InnerRadius),
			outerRadius = Number(geometry.OuterRadius),
			lengthFront = Number(geometry.LengthFront),
			lengthBack = Number(geometry.LengthBack),
			halfWidth = Number(geometry.HalfWidth),
			halfAngleRadians = Number(geometry.HalfAngleRadians),
			inverted = geometry.Inverted
		};
	}

	private object BuildPlanRecord(long planId, int requestGeneration, int observedGeneration, EncounterRouteRequest request, PlanCompletion? completion, string decision, DateTime observedAtUtc, string? error)
	{
		EncounterPlanningSnapshot s = request.Snapshot;
		PlannerDiagnostics plannerDiagnostics = completion?.Diagnostics ?? default(PlannerDiagnostics);
		WPos player = new WPos(request.Position.X, request.Position.Y);
		EncounterRoute encounterRoute = completion?.Route;
		object firstMove = null;
		if (encounterRoute != null)
		{
			for (int i = 1; i < encounterRoute.Points.Length; i++)
			{
				EncounterRoutePoint encounterRoutePoint = encounterRoute.Points[i - 1];
				EncounterRoutePoint encounterRoutePoint2 = encounterRoute.Points[i];
				if (!(Vector2.DistanceSquared(encounterRoutePoint.Position, encounterRoutePoint2.Position) < 1E-06f))
				{
					firstMove = new
					{
						index = i - 1,
						from = Position(encounterRoutePoint.Position),
						to = Position(encounterRoutePoint2.Position),
						departureSeconds = Number(encounterRoutePoint.Seconds),
						departureUtc = encounterRoute.OriginUtc.AddSeconds(encounterRoutePoint.Seconds)
					};
					break;
				}
			}
		}
		string solver = plannerDiagnostics.Solver;
		string work = plannerDiagnostics.Work;
		int searchEvaluations = plannerDiagnostics.SearchEvaluations;
		int searchExtensions = plannerDiagnostics.SearchExtensions;
		string? searchExit = plannerDiagnostics.SearchExit;
		double? completionSlack = encounterRoute?.CompletionSlack;
		Guid plannerBuild = PlannerBuild;
		double? firstWaveSeconds = Number(plannerDiagnostics.FirstWaveSeconds);
		double? secondWaveSeconds = Number(plannerDiagnostics.SecondWaveSeconds);
		int intervalExpanded = plannerDiagnostics.IntervalExpanded;
		bool intervalBudgetReached = plannerDiagnostics.IntervalBudgetReached;
		int candidateCount = plannerDiagnostics.CandidateCount;
		DateTime now = request.Now;
		ulong playerId = request.PlayerId;
		object position = Position(request.Position);
		object goal = Position(request.Goal);
		float? goalRadius = Number(request.GoalRadius);
		float? speed = Number(request.Speed);
		object previousDirection = Position(request.PreviousDirection);
		object observedVelocity = Position(request.Velocity);
		float? acceleration = Number(request.Motion.Acceleration);
		ushort territory = s.Territory;
		ulong encounterId = s.EncounterId;
		uint bossOID = s.BossOID;
		DateTime capturedAt = s.CapturedAt;
		double totalMilliseconds = (request.Now - s.CapturedAt).TotalMilliseconds;
		object bossPosition = Position(s.BossPosition);
		float? bossRadius = Number(s.BossRadius);
		bool bossTargetable = s.BossTargetable;
		bool bossDead = s.BossDead;
		string hintModule = s.Hints?.ModuleName;
		bool? keepMoving = s.Hints?.KeepMoving;
		bool? pendingKnockback = s.Hints?.PendingKnockback;
		object? displacement = Displacement(request.Displacement);
		object? receiptDisplacement = Displacement(s.Displacement);
		var knockbacks = s.Knockbacks.Select((KnockbackPrediction k) => new
		{
			activationUtc = k.Source.Activation,
			origin = Position(k.Source.Origin),
			distance = Number(k.Source.Distance),
			kind = k.Source.Kind.ToString(),
			immunityStatusId = k.PathDependentImmunityStatus,
			actionId = k.Timing.ActionId,
			effectRowId = k.Timing.EffectRowId,
			applicationDelaySeconds = Number(k.Timing.ApplicationDelay),
			movementDurationSeconds = Number(k.Timing.Duration),
			durationEstimated = k.Timing.DurationEstimated
		}).ToArray();
		string specialMode = s.Hints?.Mode.ToString();
		var arena = new
		{
			type = s.Arena.GetType().Name,
			center = Position(s.ArenaCenter),
			radius = Number(s.Arena.Radius),
			geometrySource = s.Hints?.ModuleName
		};
		var hazards = s.Hazards.Select((EncounterHazard h, int index) => new
		{
			index = index,
			sourceId = h.SourceId,
			kind = h.Kind.ToString(),
			predicted = h.Predicted,
			activationUtc = h.Activation,
			expiresAtUtc = h.ExpiresAt,
			secondsFromRequest = (h.Activation - request.Now).TotalSeconds,
			distanceType = h.Shape.GetType().Name,
			geometry = Geometry(h.Geometry),
			signedDistanceAtPlayer = Number(h.Shape.Distance(in player))
		}).ToArray();
		var temporaryObstacles = s.TemporaryObstacles.Select((ShapeDistance o) => new
		{
			distanceType = o.GetType().Name,
			signedDistanceAtPlayer = Number(o.Distance(in player))
		}).ToArray();
		var staticObstacles = s.StaticObstacles.Select((ShapeDistance o) => new
		{
			distanceType = o.GetType().Name,
			signedDistanceAtPlayer = Number(o.Distance(in player))
		}).ToArray();
		var movingObstacles = s.MovingObstacles.Select((EncounterMovingCircle o) => new
		{
			sourceId = o.SourceId,
			position = Position(o.Position),
			orbitCenter = Position(o.OrbitCenter),
			radius = Number(o.Radius),
			angularVelocityRadiansPerSecond = Number(o.AngularVelocity)
		}).ToArray();
		var chasers = s.Chasers.Select((EncounterChaser c) => new
		{
			targetId = c.TargetId,
			targetPosition = Position(c.TargetPosition),
			previousPosition = Position(c.PreviousPosition),
			radius = Number(c.Radius),
			nextStepDistance = Number(c.NextStepDistance),
			stepDistance = Number(c.StepDistance),
			remaining = c.Remaining,
			nextActivationUtc = c.NextActivation,
			intervalSeconds = Number(c.Interval),
			adapted = s.ChasingHazards.Contains(c)
		}).ToArray();
		EncounterResidenceHazard residence = s.Residence;
		return new
		{
			schema = 2,
			planner = "ai-hints-auto",
			scoreKind = "hint-constraint-violations",
			solver = solver,
			work = work,
			searchEvaluations = searchEvaluations,
			searchExtensions = searchExtensions,
			searchExit = searchExit,
			completionSlack = completionSlack,
			planId = planId,
			decision = decision,
			observedAtUtc = observedAtUtc,
			requestGeneration = requestGeneration,
			observedGeneration = observedGeneration,
			plannerBuild = plannerBuild,
			error = error,
			firstWaveSeconds = firstWaveSeconds,
			secondWaveSeconds = secondWaveSeconds,
			intervalExpanded = intervalExpanded,
			intervalBudgetReached = intervalBudgetReached,
			intervalCandidates = candidateCount,
			request = new
			{
				nowUtc = now,
				playerId = playerId,
				position = position,
				goal = goal,
				goalRadius = goalRadius,
				speed = speed,
				previousDirection = previousDirection,
				observedVelocity = observedVelocity,
				acceleration = acceleration,
				snapshot = new
				{
					territory = territory,
					encounter = encounterId,
					bossOid = bossOID,
					capturedAtUtc = capturedAt,
					ageAtRequestMs = totalMilliseconds,
					bossPosition = bossPosition,
					bossRadius = bossRadius,
					bossTargetable = bossTargetable,
					bossDead = bossDead,
					hintModule = hintModule,
					keepMoving = keepMoving,
					pendingKnockback = pendingKnockback,
					displacement = displacement,
					receiptDisplacement = receiptDisplacement,
					knockbacks = knockbacks,
					specialMode = specialMode,
					arena = arena,
					hazards = hazards,
					temporaryObstacles = temporaryObstacles,
					staticObstacles = staticObstacles,
					movingObstacles = movingObstacles,
					chasers = chasers,
					residence = (((object)residence == null) ? null : new
					{
						statusId = residence.StatusId,
						initialDeadlineUtc = residence.InitialDeadline,
						reentrySeconds = residence.ReentrySeconds,
						safetyMarginSeconds = residence.SafetyMarginSeconds,
						maximumPlanningSpeed = Number(residence.MaximumPlanningSpeed),
						statusPresent = residence.StatusPresent,
						windImmune = residence.WindImmune,
						requiresImmunityAtUtc = residence.RequiresImmunityAt,
						safeContactSeconds = Number(residence.InitialSafeContact),
						immunityContactSeconds = Number(residence.InitialImmunityContact),
						distanceType = residence.UnsafeRegion.GetType().Name,
						signedDistanceAtPlayer = Number(residence.UnsafeRegion.Distance(in player))
					})
				}
			},
			timing = ((completion == null) ? null : new
			{
				startedUtc = completion.StartedUtc,
				completedUtc = completion.CompletedUtc,
				queueMs = (completion.StartedUtc - request.Now).TotalMilliseconds,
				computeMs = Number(completion.ComputeMilliseconds),
				harvestDelayMs = (observedAtUtc - completion.CompletedUtc).TotalMilliseconds,
				ageAtDecisionMs = (observedAtUtc - request.Now).TotalMilliseconds
			}),
			result = ((encounterRoute == null) ? null : new
			{
				encounter = encounterRoute.EncounterId,
				originUtc = encounterRoute.OriginUtc,
				kind = encounterRoute.Kind.ToString(),
				hits = encounterRoute.PredictedHits,
				arenaSafety = Pt99ArenaGuard.Inspect(s, request.Position, request.Goal, encounterRoute) ?? completion?.ArenaSafety,
				exposure = Number(encounterRoute.Exposure),
				expanded = encounterRoute.Expanded,
				reason = encounterRoute.Reason,
				firstMove = firstMove,
				points = encounterRoute.Points.Select((EncounterRoutePoint p) => new
				{
					seconds = Number(p.Seconds),
					position = Position(p.Position),
					gameDriven = p.GameDriven
				}).ToArray()
			})
		};
	}

	private void RecordDiagnosticState(DateTime now, string state)
	{
		if (!(state == _lastDiagState) || !(now - _lastDiag < DiagnosticInterval))
		{
			_lastDiagState = state;
			_lastDiag = now;
			EncounterPlanningSnapshot diagnosticSnapshot = _diagnosticSnapshot;
			EncounterRoute route = _route;
			WPos player = new WPos(_diagnosticPosition.X, _diagnosticPosition.Z);
			bool flag = _diagnosticAtUtc > _positionSampleAtUtc;
			bool flag2 = (_positionSampleAtUtc != default(DateTime)) & flag;
			object leg = null;
			if (route != null && _routeIndex + 1 < route.Points.Length)
			{
				EncounterRoutePoint encounterRoutePoint = route.Points[_routeIndex];
				EncounterRoutePoint encounterRoutePoint2 = route.Points[_routeIndex + 1];
				leg = new
				{
					from = Position(encounterRoutePoint.Position),
					to = Position(encounterRoutePoint2.Position),
					fromSeconds = Number(encounterRoutePoint.Seconds),
					toSeconds = Number(encounterRoutePoint2.Seconds),
					waitingSegment = (Vector2.DistanceSquared(encounterRoutePoint.Position, encounterRoutePoint2.Position) < 1E-06f)
				};
			}
			Action<string, object> record = _record;
			DateTime observedAtUtc = now;
			string solver = Solver;
			string work = _planDiagnostics.Work;
			ulong encounter = diagnosticSnapshot?.EncounterId ?? _snapshot?.EncounterId ?? 0;
			long adoptedPlanId = _adoptedPlanId;
			long? pendingPlanId = _pendingPlan?.Id;
			bool snapshotPresent = diagnosticSnapshot != null;
			DateTime? snapshotCapturedAtUtc = diagnosticSnapshot?.CapturedAt;
			double? snapshotAgeMs = ((diagnosticSnapshot == null) ? ((double?)null) : new double?((now - diagnosticSnapshot.CapturedAt).TotalMilliseconds));
			int hazards = diagnosticSnapshot?.Hazards.Length ?? 0;
			int moving = diagnosticSnapshot?.MovingObstacles.Length ?? 0;
			int chasers = diagnosticSnapshot?.Chasers.Length ?? 0;
			var currentHazards = diagnosticSnapshot?.Hazards.Select((EncounterHazard h, int index) => new
			{
				index = index,
				sourceId = h.SourceId,
				activationUtc = h.Activation,
				expiresAtUtc = h.ExpiresAt,
				secondsFromNow = (h.Activation - now).TotalSeconds,
				signedDistanceAtPlayer = Number(h.Shape.Distance(in player))
			}).ToArray();
			string kind = route?.Kind.ToString() ?? "none";
			int? hits = route?.PredictedHits;
			float? exposure = ((route == null) ? ((float?)null) : Number(route.Exposure));
			int? expanded = route?.Expanded;
			int? step = ((route == null) ? ((int?)null) : new int?(_routeIndex));
			DateTime? routeOriginUtc = route?.OriginUtc;
			double? routeElapsedSeconds = ((route == null) ? ((double?)null) : new double?((now - route.OriginUtc).TotalSeconds));
			NavigationRegionGoal attackRegion = _attackRegion;
			object attack;
			if (attackRegion == null || attackRegion.TargetId == 0L)
			{
				attack = null;
			}
			else
			{
				ulong targetId = attackRegion.TargetId;
				object target = Position(attackRegion.Target);
				bool holding = attackRegion.Holding;
				bool searching = attackRegion.Searching;
				NavigationPath path = attackRegion.Path;
				attack = new
				{
					targetId = targetId,
					target = target,
					holding = holding,
					searching = searching,
					stand = (((object)path != null) ? Position(path.Points[^1]) : null),
					search = RegionSearch(attackRegion, now),
					probes = new
					{
						outOfRange = _attackOutOfRange,
						blocked = _attackSightBlocked,
						unknown = _attackSightUnknown,
						clear = _attackStandClear
					}
				};
			}
			record("coord-encounter", new
			{
				arenaSafety = Pt99ArenaGuard.Inspect(diagnosticSnapshot, new Vector2(player.X, player.Z),
					new Vector2(_diagnosticGoal.X, _diagnosticGoal.Z), route, state == "holding-in-range"),
				schema = 2,
				planner = "ai-hints-auto",
				scoreKind = "hint-constraint-violations",
				observedAtUtc = observedAtUtc,
				solver = solver,
				work = work,
				encounter = encounter,
				status = state,
				planId = adoptedPlanId,
				pendingPlanId = pendingPlanId,
				snapshotPresent = snapshotPresent,
				snapshotCapturedAtUtc = snapshotCapturedAtUtc,
				snapshotAgeMs = snapshotAgeMs,
				hazards = hazards,
				moving = moving,
				chasers = chasers,
				currentHazards = currentHazards,
				kind = kind,
				hits = hits,
				exposure = exposure,
				expanded = expanded,
				step = step,
				routeOriginUtc = routeOriginUtc,
				routeElapsedSeconds = routeElapsedSeconds,
				attack = attack,
				leg = leg,
				failure = _failure,
				position = Position(_diagnosticPosition),
				positionObservedAtUtc = _diagnosticAtUtc,
				observedDisplacementXZ = (flag2 ? Number(Vector2.Distance(new Vector2(_positionSample.X, _positionSample.Z), new Vector2(_diagnosticPosition.X, _diagnosticPosition.Z))) : ((float?)null)),
				observedDisplacementSeconds = (flag2 ? new double?((_diagnosticAtUtc - _positionSampleAtUtc).TotalSeconds) : ((double?)null)),
				goal = Position(_diagnosticGoal),
				goalRadius = Number(_diagnosticRadius),
				speed = Number(_diagnosticSpeed),
				observedVelocity = Position(_observed.Velocity),
				movementModel = new
				{
					acceleration = Number(_observed.Motion.Acceleration)
				},
				displacementVelocity = Position(_observed.DisplacementVelocity),
				forcedMovement = _observed.ForcedMovement,
				movementLocked = _observed.MovementLocked,
				pendingDisplacement = _observed.PendingDisplacement,
				displacement = Displacement(_observed.Displacement ?? diagnosticSnapshot?.Displacement),
				control = new
				{
					directEnabled = _direct.Enabled,
					activeOwner = DirectMovementController.ActiveOwner,
					inputHooksReady = DirectMovementController.InputHooksReady,
					initializationFailure = DirectMovementController.InitializationFailure,
					ownerControlsAvailable = _direct.ControlsAvailable,
					hookLastSampleAgeMs = ((_direct.LastInputTimestamp == 0.0) ? ((double?)null) : new double?(((double)Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency - _direct.LastInputTimestamp) * 1000.0)),
					hookLastSampleUpstreamInput = ((_direct.LastInputTimestamp == 0.0) ? null : Input(_direct.LastUserInput)),
					issuedPlanId = _issuedPlanId,
					requestedDestination = (_direct.Enabled ? Position(_direct.DesiredPosition) : null),
					nativeWriteCount = _nativeWrites,
					nativeWritesSincePreviousSample = _nativeWrites - _sampledNativeWrites,
					lastNativeWrite = ((_nativeWrites == 0L) ? null : new
					{
						atUtc = _nativeWriteAtUtc,
						planId = _nativeWritePlanId,
						ageMs = (now - _nativeWriteAtUtc).TotalMilliseconds,
						destination = Position(_nativeWriteDestination),
						appliedInput = Input(_nativeAppliedInput),
						upstreamInput = Input(_nativeUpstreamInput)
					})
				}
			});
			_sampledNativeWrites = _nativeWrites;
			if (flag)
			{
				_positionSampleAtUtc = _diagnosticAtUtc;
				_positionSample = _diagnosticPosition;
			}
		}
	}

	private void InvalidatePlanning(DateTime nextReplan)
	{
		_generation++;
		_nextReplan = nextReplan;
		_pendingPlan?.Cancellation.Cancel();
		_supplement?.Cancel();
		_lastAttackApproachGoal = null;
		_regionPlanner.Reset();
		_currentTerrain = null;
		_rawPath = Array.Empty<Vector3>();
		_planDiagnostics = default;
	}

	private void StartBackgroundPlan(NavigationRequest request, ObjectiveSiteKind? probe = null)
	{
		_supplement?.Cancel();
		request = request with
		{
			Follower = _follower.CopyForPrediction()
		};
		int generation = _generation;
		CancellationTokenSource cancellationTokenSource = new CancellationTokenSource();
		CancellationToken token = cancellationTokenSource.Token;
		Task<PlanCompletion> work = Task.Run(() =>
		{
			token.ThrowIfCancellationRequested();
			if (_backgroundGeneration != generation)
			{
				_backgroundPlanner.ResetRoute();
				_backgroundGeneration = generation;
			}
			return MeasurePlan(_backgroundPlanner, request, token, probe);
		}, token);
		_pendingPlan = new PendingPlan(++_planSequence, generation, request, _lastDirection, cancellationTokenSource, work);
	}

	private void CompleteBackgroundPlan(DateTime now, float speed, EncounterPlanningSnapshot? snapshot, bool canApproach,
		ObjectiveSiteKind? probe, out bool blockedProbe)
	{
		blockedProbe = false;
		PendingPlan pendingPlan = _pendingPlan;
		if ((object)pendingPlan == null)
		{
			return;
		}
		Task<PlanCompletion> work = pendingPlan.Work;
		if (work == null || !work.IsCompleted)
		{
			return;
		}
		_pendingPlan = null;
		pendingPlan.Cancellation.Dispose();
		try
		{
			PlanCompletion result = pendingPlan.Work.GetAwaiter().GetResult();
			EncounterRoute route = result.Route;
			if (pendingPlan.Generation == _generation && (route.Reason is HoardApproach.Blocked or HoardApproach.Alternate))
			{
				bool stale = probe == null || _temporaryPlanningGrid != null ||
					Vector2.DistanceSquared(_observed.Position, pendingPlan.Request.Position) > 0.25f * 0.25f ||
					Vector2.Distance(_observed.Position, pendingPlan.Request.Goal) <= new NavigationRange(pendingPlan.Request.GoalRadius).StoppingRadius;
				if (stale || route.Reason == HoardApproach.Blocked)
				{
					blockedProbe = !stale && probe == ObjectiveSiteKind.Candidate;
					RecordPlan(pendingPlan.Id, pendingPlan.Generation, pendingPlan.Request, pendingPlan.PreviousDirection,
						result, blockedProbe ? "probe-retry" : "probe-replaced", now);
					_nextReplan = now;
					return;
				}
			}
			bool flag = pendingPlan.Request.AttackApproachTarget != 0;
			if (pendingPlan.Generation == _generation && flag)
			{
				ulong backgroundTargetId = pendingPlan.Request.AttackApproachTarget;
				if (IsBlockedAttackRoute(backgroundTargetId, route, now))
				{
					RecordPlan(pendingPlan.Id, pendingPlan.Generation, pendingPlan.Request, pendingPlan.PreviousDirection, result, "blocked-approach", now);
					_record("coord-blocked-approach-skipped", new
					{
						planId = pendingPlan.Id,
						targetId = backgroundTargetId,
						reason = route.Reason,
						source = "CompleteBackgroundPlan",
						player = Position(new Vector3(pendingPlan.Request.Position.X, pendingPlan.Request.PlayerHeight, pendingPlan.Request.Position.Y))
					});
					if (RegisterBlockedApproachSkip(backgroundTargetId, pendingPlan.Id, route.Reason, "CompleteBackgroundPlan", now))
					{
						return;
					}
					_failure = "blocked-approach";
					_nextReplan = now;
					return;
				}
				if (NavigationBridgeSafety.ShouldHoldBackgroundApproachForRegion(backgroundTargetId, _activeRegion?.TargetId, HasRegionGroundPath(_activeRegion)))
				{
					RecordPlan(pendingPlan.Id, pendingPlan.Generation, pendingPlan.Request, pendingPlan.PreviousDirection, result, "stale-approach-after-region-found", now);
					_nextReplan = now;
					return;
				}
			}
			object obj;
			if (pendingPlan.Generation == _generation)
			{
				if (!flag)
				{
					goto IL_010b;
				}
				if (canApproach && _activeRegion?.TargetId == pendingPlan.Request.AttackApproachTarget && !(_route != null))
				{
					NavigationRegionGoal activeRegion = _activeRegion;
					if (activeRegion != null && !activeRegion.Holding && !activeRegion.Unreachable && (object)activeRegion.Path == null)
					{
						goto IL_010b;
					}
				}
				obj = "approach-replaced";
			}
			else
			{
				obj = "request-replaced";
			}
			goto IL_0194;
			IL_010b:
			if (result.ArenaSafety is { GeometryFailures: > 0 })
			{
				obj = "orthos-unsafe-route";
			}
			else if (route.Kind != EncounterRouteKind.NoRoute)
			{
				obj = ((flag && !AttackApproachMakesProgress(route, new Vector2(_goal.Position.X, _goal.Position.Z))) ? "approach-outdated" : CheckHandoff(pendingPlan.Request, route, speed, snapshot, result.Terrain));
			}
			else
			{
				obj = ((route.Reason == "hint-budget-exhausted") ? "budget-exhausted" : "no-route");
			}
			goto IL_0194;
			IL_0194:
			string text = (string)obj;
			RecordPlan(pendingPlan.Id, pendingPlan.Generation, pendingPlan.Request, pendingPlan.PreviousDirection, result, text, DateTime.UtcNow);
			if (flag && text != "adopted")
			{
				return;
			}
			switch (text)
			{
			case "adopted":
			case "no-route":
			case "budget-exhausted":
				AdoptPlan(pendingPlan.Id, pendingPlan.Request, result);
				// Never delay the original command or the next normal plan for a rescue.
				if (result.Diagnostics.IntervalBudgetReached && now < _nextReplan && pendingPlan.Id == _planSequence &&
					BudgetEscape.Eligible(pendingPlan.Request, route))
					(_supplement ??= new BossRouteSupplement()).Start(pendingPlan.Id, pendingPlan.Generation, pendingPlan.Request, route, true, result.Terrain, _route);
				return;
			}
			if (text != "request-replaced")
			{
				_failure = text;
				_nextReplan = now;
				if (text == "displacement-changed")
				{
					DropRoute();
				}
			}
		}
		catch (OperationCanceledException) when (pendingPlan.Generation != _generation)
		{
			RecordPlan(pendingPlan.Id, pendingPlan.Generation, pendingPlan.Request, pendingPlan.PreviousDirection, null, "cancelled", now);
		}
		catch (Exception ex2)
		{
			if (pendingPlan.Generation == _generation)
			{
				PlanFault(pendingPlan.Id, pendingPlan.Request, ex2);
			}
			else
			{
				_record("navigation-plan-fault", new
				{
					planId = pendingPlan.Id,
					error = ex2.ToString()
				});
			}
		}
	}

	private void CompleteSupplement(DateTime now, float speed, EncounterPlanningSnapshot? snapshot)
	{
		if (!_supplement.TryTake(_planSequence, _generation, _route, out var job, out var result)) return;
		if (result.Checks < 0 && result.Error == null) return;
		var decision = result.Error == null ? "no-safe-path" : "supplement-failed";
		long started = Stopwatch.GetTimestamp();
		if (result.Route is { } route)
		{
			try
			{
				var arena = OrthosArenaGuard.Inspect(snapshot, _observed.Position, route);
				decision = arena is { GeometryFailures: > 0 } ? "orthos-unsafe-route"
					: CheckHandoff(job.Request, route, speed, snapshot, job.Terrain);
				if (decision == "adopted")
				{
					var completion = new PlanCompletion(route, job.Request.Now, now, result.Milliseconds,
						job.Terrain, Array.Empty<Vector3>(), _planDiagnostics, arena);
					AdoptPlan(job.Plan, job.Request, completion);
				}
			}
			catch (Exception) { decision = "budget-route-unverified"; }
		}
		_record("coord-boss-supplement", new
		{
			planId = job.Plan, decision, reason = result.Route?.Reason, checks = result.Checks,
			limit = BossSearchBudget.Total, elapsedMs = result.Milliseconds,
			ageMs = (now - job.Request.Now).TotalMilliseconds, handoffMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds,
			error = result.Error
		});
	}

	private bool AttackApproachMakesProgress(EncounterRoute route, Vector2 target)
	{
		if (route.Points.Length > 1)
		{
			return Vector2.DistanceSquared(route.Points[^1].Position, target) < Vector2.DistanceSquared(_observed.Position, target);
		}
		return false;
	}

	private string CheckHandoff(in NavigationRequest request, EncounterRoute route, float speed, EncounterPlanningSnapshot? snapshot, INavigationGrid? terrain)
	{
		NativeDisplacementObservation? nativeDisplacementObservation = request.Observation?.Displacement ?? request.Encounter?.Displacement;
		NativeDisplacementObservation? nativeDisplacementObservation2 = _observed.Displacement ?? snapshot?.Displacement;
		if (nativeDisplacementObservation.HasValue == nativeDisplacementObservation2.HasValue && nativeDisplacementObservation?.GlobalSequence == nativeDisplacementObservation2?.GlobalSequence && nativeDisplacementObservation?.ActionId == nativeDisplacementObservation2?.ActionId)
		{
			Vector2? vector = nativeDisplacementObservation?.Target;
			Vector2? vector2 = nativeDisplacementObservation2?.Target;
			if (vector.HasValue == vector2.HasValue && (!vector.HasValue || !(vector.GetValueOrDefault() != vector2.GetValueOrDefault())) && nativeDisplacementObservation?.Native == nativeDisplacementObservation2?.Native)
			{
				NavigationFollower navigationFollower = _follower.CopyForPrediction();
				navigationFollower.Adopt(route);
				NavigationCommand command = navigationFollower.Step(in _observed);
				if (command.Kind == NavigationCommandKind.Replan)
				{
					return "mechanic-handoff-passed";
				}
				EncounterPlanningSnapshot planned = (((object)route == _route) ? _routeSnapshot : request.Encounter);
				if (route.Reason == BudgetEscape.Reason)
				{
					try
					{
						if (!BudgetEscape.Current(route, request, _observed, speed, snapshot, terrain))
							return "budget-route-changed";
					}
					catch (Exception) { return "budget-route-unverified"; }
				}
				if (!Pt99ArenaGuard.Allows(snapshot, _observed.Position, command))
					return "pt99-unsafe-handoff";
				if (!OrthosArenaGuard.Allows(snapshot, _observed.Position, command))
				{
					return "orthos-unsafe-handoff";
				}
				if (!NavigationPlanner.CanStart(route, in _observed, in command, snapshot, terrain, speed, ReplanInterval.TotalSeconds, planned))
				{
					return "route-start-changed";
				}
				return "adopted";
			}
		}
		return "displacement-changed";
	}

	private void PlanRegion(in NavigationRequest request)
	{
		long id = ++_planSequence;
		try
		{
			DateTime now = DateTime.UtcNow;
			NavigationRequest effectiveRequest = request;
			ulong approachTargetId = ResolveApproachTargetId(in request);
			bool blocked = approachTargetId != 0L
				&& (IsBlockedAttackRoute(approachTargetId, effectiveRequest.Continuation, now) || IsBlockedPreparedPath(approachTargetId, effectiveRequest.PreparedPath, now));
			if (blocked)
			{
				effectiveRequest = effectiveRequest with
				{
					Continuation = null,
					ContinuationIndex = 0,
					PreparedPath = null
				};
			}
			PlanCompletion planCompletion = MeasurePlan(_regionPlanner, effectiveRequest, CancellationToken.None);
			if (planCompletion.ArenaSafety is { GeometryFailures: > 0 })
			{
				RecordPlan(id, _generation, in effectiveRequest, _lastDirection, planCompletion, "orthos-unsafe-route", now);
				_nextReplan = now;
				return;
			}
			string decision = blocked ? "blocked-approach-replan" : ((planCompletion.Route.Kind == EncounterRouteKind.Ready) ? "adopted" : "no-route");
			RecordPlan(id, _generation, in effectiveRequest, _lastDirection, planCompletion, decision, now);
			AdoptPlan(id, in effectiveRequest, planCompletion);
		}
		catch (Exception error)
		{
			PlanFault(id, in request, error);
		}
	}

	private void AdoptPlan(long id, in NavigationRequest request, PlanCompletion result)
	{
		EncounterRoute route = result.Route;
		if (request.Region != null)
		{
			EncounterRoute route2 = _route;
			if ((object)route2 != null && route2.Reason == "attack-approach")
			{
				string reason = route.Reason;
				if (reason == "region-search" || reason == "region-path-disconnected")
				{
					return;
				}
			}
		}
		_planDiagnostics = result.Diagnostics;
		_currentTerrain = result.Terrain;
		_rawPath = result.RawPath;
		if (route.Kind != EncounterRouteKind.Ready)
		{
			_failure = route.Reason;
			if (Pt99ArenaGuard.Active(request.Encounter))
			{
				DropRoute();
				ReleaseDirect();
				return;
			}
			if (request.Region == null)
			{
				EncounterPlanningSnapshot encounter = request.Encounter;
				if ((object)encounter == null || !encounter.UsesDutyTerrain)
				{
					return;
				}
			}
			DropRoute();
			return;
		}
		DateTime adoptNow = DateTime.UtcNow;
		ulong planTargetId = ResolveApproachTargetId(in request);
		if (route.Kind == EncounterRouteKind.Ready && IsBlockedAttackRoute(planTargetId, route, adoptNow))
		{
			_record("coord-blocked-approach-skipped", new
			{
				planId = id,
				targetId = planTargetId,
				reason = route.Reason,
				source = "AdoptPlan",
				player = Position(new Vector3(request.Position.X, request.PlayerHeight, request.Position.Y))
			});
			if (RegisterBlockedApproachSkip(planTargetId, id, route.Reason, "AdoptPlan", adoptNow))
			{
				return;
			}
			_failure = "blocked-approach";
			DropRoute();
			ReleaseDirect();
			_preparedPath = null;
			_movementWatchdog.ResetProgress();
			return;
		}
		NavigationRegionGoal requestRegion = request.Region;
		NavigationRegionGoal validationRegion = requestRegion;
		if (requestRegion == null && request.AttackApproachTarget != 0L && NavigationBridgeSafety.ShouldHoldBackgroundApproachForRegion(request.AttackApproachTarget, _activeRegion?.TargetId, HasRegionGroundPath(_activeRegion)))
		{
			validationRegion = _activeRegion;
		}
		if (validationRegion != null && (validationRegion == _attackRegion || validationRegion == _chestRegion))
		{
			NavigationCliffCheck cliff = ValidateRegionRouteLayer(request, route, result.Terrain, validationRegion);
			if (NavigationBridgeSafety.ShouldRejectRegionRoute(cliff))
			{
				Vector3 rejectPoint;
				if (validationRegion != requestRegion && HasRegionGroundPath(validationRegion))
				{
					rejectPoint = validationRegion.Path.Points[^1];
				}
				else
				{
					EncounterRoutePoint last = route.Points[route.Points.Length - 1];
					float endpointY = validationRegion.Path?.Points != null && validationRegion.Path.Points.Length > 0
						? validationRegion.Path.Points[^1].Y
						: request.PlayerHeight;
					rejectPoint = new Vector3(last.Position.X, endpointY, last.Position.Y);
				}
                var stand = RegionStand(validationRegion);
                bool detour = LocalDetour(request.Encounter,route,route.Points[^1].Position,stand);
                if (!detour) validationRegion.Reject(rejectPoint);
				_failure = "layer-cliff";
				DropRoute();
				ReleaseDirect();
				_preparedPath = null;
				_movementWatchdog.ResetProgress();
				_record("coord-layer-cliff", new
				{
					planId = id,
					reason = cliff.Reason,
					stepIndex = cliff.StepIndex,
					fromY = Number(cliff.FromY),
					toY = Number(cliff.ToY),
					endpointMismatch = cliff.EndpointMismatch,
                    localDetour = detour,
                    regionStand = stand.HasValue ? Position(stand.Value) : null,
					player = Position(new Vector3(request.Position.X, request.PlayerHeight, request.Position.Y)),
					endpoint = Position(rejectPoint)
				});
				return;
			}
		}
		_failure = null;
		ResetBlockedApproachSkipTracking();
		if ((object)_route != route)
		{
			_route = route;
			_routeSnapshot = request.Encounter;
			_follower.Adopt(route);
			_routeIndex = 0;
			_displayPath.Clear();
			if (request.Region == null)
			{
				int num = route.Points.Length;
				if (_remainingAtPoint.Length < num)
				{
					_remainingAtPoint = new float[num];
				}
				if (num > 0)
				{
					_remainingAtPoint[num - 1] = 0f;
				}
				for (int num2 = num - 2; num2 >= 0; num2--)
				{
					_remainingAtPoint[num2] = _remainingAtPoint[num2 + 1] + Vector2.Distance(route.Points[num2].Position, route.Points[num2 + 1].Position);
				}
			}
			EncounterRoutePoint[] points = route.Points;
			for (int i = 0; i < points.Length; i++)
			{
				EncounterRoutePoint encounterRoutePoint = points[i];
				_displayPath.Add(new Vector3(encounterRoutePoint.Position.X, request.PlayerHeight, encounterRoutePoint.Position.Y));
			}
		}
		_adoptedPlanId = id;
	}

	private NavigationCliffCheck ValidateRegionRouteLayer(in NavigationRequest request, EncounterRoute route, INavigationGrid terrain, NavigationRegionGoal regionOverride = null)
	{
		NavBitmap map = terrain as NavBitmap ?? _mapProvider();
		EncounterRoutePoint[] points = route.Points;
		if (map == null || points == null || points.Length == 0)
		{
			return NavigationCliffCheck.Ok;
		}
        return CheckRegionHeights(in request,route,RegionStand(regionOverride ?? request.Region),
            (seed,referenceY) => CombatPositionNavigation.BitmapGroundPoint(map,
                new Vector3(seed.X,referenceY,seed.Z),0.4f,1.6f)?.Y);
    }

    internal static NavigationCliffCheck CheckRegionHeights(in NavigationRequest request, EncounterRoute route,
        Vector3? stand, NavigationGroundHeightProjector project)
    {
        var points = route.Points;
        if (points == null || points.Length == 0) return NavigationCliffCheck.Ok;
        var waypoints = new Vector2[points.Length];
        for (int i=0; i<points.Length; i++) waypoints[i] = points[i].Position;
        var start = new Vector3(request.Position.X,request.PlayerHeight,request.Position.Y);
        float? intendedEndY = LocalDetour(request.Encounter,route,waypoints[^1],stand) ? null : stand?.Y;
        // CheckPath still projects each segment (including the escape endpoint)
        // from the preceding sample and rejects confirmed discontinuities.
        return NavigationBridgeSafety.CheckPath(start,waypoints,project,
            NavigationBridgeSafety.PathSampleSpacing,NavigationBridgeSafety.MaxStepHeightDelta,intendedEndY);
    }

	private void PlanFault(long id, in NavigationRequest request, Exception error)
	{
		_failure = error.Message;
		if (request.Region == null)
		{
			EncounterPlanningSnapshot encounter = request.Encounter;
			if ((object)encounter == null || !encounter.UsesDutyTerrain)
			{
				goto IL_002c;
			}
		}
		DropRoute();
		goto IL_002c;
		IL_002c:
		_record("navigation-plan-fault", new
		{
			planId = id,
			error = error.ToString()
		});
	}

	private void DrainOnDispose()
	{
		PendingPlan pending = _pendingPlan;
		if ((object)pending != null)
		{
			_pendingPlan = null;
			pending.Work.ContinueWith((Task<PlanCompletion> task) =>
			{
				_ = task.Exception;
				pending.Cancellation.Dispose();
			}, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
		}
	}
}
