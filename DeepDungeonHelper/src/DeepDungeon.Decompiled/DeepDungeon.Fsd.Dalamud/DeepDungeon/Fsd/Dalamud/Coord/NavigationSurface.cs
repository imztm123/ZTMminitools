// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-22.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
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

internal sealed class NavigationSurface : INavSurface, IDisposable
{
	private sealed record PlanCompletion(EncounterRoute Route, DateTime StartedUtc, DateTime CompletedUtc, double ComputeMilliseconds, INavigationGrid? Terrain, IReadOnlyList<Vector3> RawPath, PlannerDiagnostics Diagnostics);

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

	private readonly Action<string, object> _record;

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

	private Vector2? _lastAttackApproachGoal;

	private NavBitmap? _observedMap;

	private INavigationGrid? _currentTerrain;

	private IReadOnlyList<Vector3> _rawPath = Array.Empty<Vector3>();

	private PlannerDiagnostics _planDiagnostics;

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

	internal Action? AttackSuspended { get; init; }

	internal NavigationRegionGoal AttackRegion => _attackRegion ?? (_attackRegion = AttackRegionGoal.Create((INavigationGrid map, Vector3 seed) => CombatPositionNavigation.BitmapGroundPoint(map, seed), CheckAttackStand));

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
		if (_activeRegion != null)
		{
			Cancel();
		}
		return NavigateCore(new NavigationGoal(dest, arrivalRadius, 0uL), playerPos, path, null);
	}

	internal NavigationState PositionForEncounter(ulong encounterId, Vector3 position, Vector3 playerPos, float attackRange)
	{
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
		DateTime utcNow = DateTime.UtcNow;
		float speed = _movementSpeed();
		CaptureDiagnosticContext(utcNow, vector2, playerPos, num3, speed);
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
			if ((object)encounterPlanningSnapshot != null && encounterPlanningSnapshot.UsesDutyTerrain && _snapshot == null)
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
		if (_route == null)
		{
			ReleaseDirect();
			Diag(utcNow, _failure ?? "planning");
			return NavigationState.StuckRepathing;
		}
		NavigationCommand command = _follower.Step(in _observed);
		_routeIndex = _follower.Index;
		_commandedTarget = new Vector3(command.Target.X, playerPos.Y, command.Target.Y);
		try
		{
			NativeNavigationOutput.Apply(_direct, command, playerPos);
			_issuedPlanId = _adoptedPlanId;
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
			_nextReplan = utcNow;
			Diag(utcNow, "game-driven-handoff");
			return NavigationState.Moving;
		}
		Vector2? correction = command.Correction;
		if (correction.HasValue)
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
			Diag(utcNow, "moving");
			return NavigationState.Moving;
		}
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
		bool flag2 = region?.Holding ?? (flag && new NavigationRange(num3).HasArrived(playerPos, vector2));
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
			_nextReplan = utcNow;
			return NavigationState.StuckRepathing;
		}
		if (!flag2)
		{
			return NavigationState.Moving;
		}
		return NavigationState.Arrived;
		IL_0383:
		bool flag3 = encounterPlanningSnapshot != null && !encounterPlanningSnapshot.HasSameMovementConstraints(_snapshot);
		_snapshot = encounterPlanningSnapshot;
		bool movementLocked = MechanicExecutionState.MovementBlocked || ((object)encounterPlanningSnapshot != null && encounterPlanningSnapshot.Hints?.HoldMovement(utcNow) == true);
		_observed = _observation.Capture(playerPos, utcNow, movementLocked, (object)encounterPlanningSnapshot != null && encounterPlanningSnapshot.Hints?.PendingKnockback == true);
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
		if (flag5)
		{
			ReleaseDirect();
			Diag(utcNow, "movement-locked");
			return NavigationState.Moving;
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
		CompleteBackgroundPlan(utcNow, speed, encounterPlanningSnapshot, flag8);
		if ((region != null || _pendingPlan == null) && (utcNow >= _nextReplan || (region != null && region.Searching && encounterPlanningSnapshot == null)))
		{
			_nextReplan = utcNow + ReplanInterval;
			NavigationRequest request = new NavigationRequest(utcNow, new Vector2(playerPos.X, playerPos.Z), new Vector2(vector2.X, vector2.Z), num3, speed, navBitmap, encounterPlanningSnapshot)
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
			if (region == null)
			{
				StartBackgroundPlan(request);
			}
			else
			{
				PlanRegion(in request);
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
		NavigationRegionGoal activeRegion = _activeRegion;
		if (activeRegion != null)
		{
			activeRegion.Reset();
			if (activeRegion == _attackRegion)
			{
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
	}

	public void Dispose()
	{
		if (!_disposed)
		{
			Cancel();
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

	private static PlanCompletion MeasurePlan(NavigationPlanner planner, NavigationRequest request, CancellationToken token)
	{
		DateTime utcNow = DateTime.UtcNow;
		long timestamp = Stopwatch.GetTimestamp();
		EncounterRoute route = planner.Plan(in request, token);
		double totalMilliseconds = Stopwatch.GetElapsedTime(timestamp).TotalMilliseconds;
		DateTime utcNow2 = DateTime.UtcNow;
		INavigationGrid? currentTerrain = planner.CurrentTerrain;
		IReadOnlyList<Vector3> rawPath;
		if (request.Region == null)
		{
			IReadOnlyList<Vector3> readOnlyList = ((planner.RawPath.Count == 0) ? Array.Empty<Vector3>() : planner.RawPath.ToArray());
			rawPath = readOnlyList;
		}
		else
		{
			rawPath = planner.RawPath;
		}
		return new PlanCompletion(route, utcNow, utcNow2, totalMilliseconds, currentTerrain, rawPath, new PlannerDiagnostics(planner));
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
				goal = Position(request.Goal)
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
		_lastAttackApproachGoal = null;
		_regionPlanner.Reset();
		_currentTerrain = null;
		_rawPath = Array.Empty<Vector3>();
		_planDiagnostics = default;
	}

	private void StartBackgroundPlan(NavigationRequest request)
	{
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
			return MeasurePlan(_backgroundPlanner, request, token);
		}, token);
		_pendingPlan = new PendingPlan(++_planSequence, generation, request, _lastDirection, cancellationTokenSource, work);
	}

	private void CompleteBackgroundPlan(DateTime now, float speed, EncounterPlanningSnapshot? snapshot, bool canApproach)
	{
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
			bool flag = pendingPlan.Request.AttackApproachTarget != 0;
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
			if (route.Kind != EncounterRouteKind.NoRoute)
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
			PlanCompletion planCompletion = MeasurePlan(_regionPlanner, request, CancellationToken.None);
			RecordPlan(id, _generation, in request, _lastDirection, planCompletion, (planCompletion.Route.Kind == EncounterRouteKind.Ready) ? "adopted" : "no-route", DateTime.UtcNow);
			AdoptPlan(id, in request, planCompletion);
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
		_failure = null;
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
