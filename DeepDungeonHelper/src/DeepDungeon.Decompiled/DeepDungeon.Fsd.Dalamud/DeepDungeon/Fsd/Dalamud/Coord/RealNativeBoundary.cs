// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-22.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal sealed class RealNativeBoundary : INativeBoundary
{
	private readonly Func<NavigationSurface> _surface;

	private readonly Func<Vector3> _playerPos;

	private readonly Func<FsdChestInteraction?> _chest;
    private readonly FloorPullGuard _pulls;

	private readonly Func<SiteSearchBoundary?> _search;

	private readonly Func<Vector3, bool, bool, EnemyChaseTarget?> _chase;

	private readonly Func<ChestInteractionAttempt, ChestOvercapProgress>? _chestOvercap;

	private readonly Func<EncounterPlanningSnapshot, BossNavigationTarget?>? _selectEncounter;

	private readonly Action? _beginTemporaryZeroOffset;

	private readonly Action? _endTemporaryZeroOffset;

	private readonly Func<AttackTargetVerb, NavOutcome> _attack;
    public IHoardField HoardField { get; init; }
    private readonly Func<Vector3,Vector3,ulong,EnemyChaseTarget?> _hoardBlocker;
    public EnemyChaseTarget? HoardBlocker(Vector3 player, Vector3 chest, ulong previous) =>
        _hoardBlocker(player, chest, previous);

    public bool TryHoardStand(Vector3 player, Vector3 chest, float radius, Vector3? previous, out Vector3 stand) =>
        _surface().TryHoardStand(player,chest,radius,previous,out stand);

	public float EncounterAttackRange => CombatPositionPolicy.DefaultAttackRange(Service.LocalPlayer?.ClassJob.RowId ?? 0);

	public SiteSearchBoundary? Search => _search();

	public string? LastNavFailure => _surface().Failure;

	public RealNativeBoundary(Func<NavigationSurface> surface, Func<Vector3> playerPos, Func<FsdChestInteraction?> chest, Func<SiteSearchBoundary?> search, Func<Vector3, bool, bool, EnemyChaseTarget?> chase, Func<AttackTargetVerb, NavOutcome> attack, Func<Vector3,Vector3,ulong,EnemyChaseTarget?> hoardBlocker, Func<ChestInteractionAttempt, ChestOvercapProgress>? chestOvercap = null, Func<EncounterPlanningSnapshot, BossNavigationTarget?>? selectEncounter = null, Action? beginTemporaryZeroOffset = null, Action? endTemporaryZeroOffset = null, FloorPullGuard pulls = null)
	{
		_surface = surface;
		_playerPos = playerPos;
		_chest = chest;
        _pulls = pulls;
		_search = search;
		_chase = chase;
		_chestOvercap = chestOvercap;
		_selectEncounter = selectEncounter;
		_beginTemporaryZeroOffset = beginTemporaryZeroOffset;
		_endTemporaryZeroOffset = endTemporaryZeroOffset;
		_attack = attack;
        _hoardBlocker = hoardBlocker;
	}

	public BossNavigationTarget? SelectEncounterTarget(EncounterPlanningSnapshot snapshot)
	{
		return _selectEncounter?.Invoke(snapshot);
	}

	public EnemyChaseTarget? ChaseTarget(Vector3 playerPos, bool allowNewTargets)
	{
		return _chase(playerPos, allowNewTargets, false);
	}

	public EnemyChaseTarget? ChaseAfterQuotaSearch(Vector3 playerPos) => _chase(playerPos, true, true);

	public ChestPositionObservation ObserveChestPosition(ChestInteractionAttempt attempt, FloorObjectEvidenceSnapshot? evidence)
	{
		return _chest()?.ObserveChestPosition(attempt, evidence) ?? default(ChestPositionObservation);
	}

	public NavResult Execute(IClaimVerb? verb)
	{
		if (verb != null && !(verb is HoldVerb))
		{
			if (!(verb is ChestTargetVerb chest))
			{
				if (!(verb is AttackTargetVerb arg))
				{
					if (verb is GoToVerb goToVerb)
					{
						if (goToVerb.EncounterId != 0L)
						{
							GoToVerb goToVerb2 = goToVerb;
							return new NavResult(ToOutcome(_surface().PositionForEncounter(goToVerb2.EncounterId, goToVerb2.Dest, _playerPos(), goToVerb2.Radius)));
						}
						return new NavResult(Navigate(goToVerb.Dest, goToVerb.Radius, goToVerb.Path));
					}
					return new NavResult(NavOutcome.Failed);
				}
				return new NavResult(_attack(arg));
			}
			return NavigateChest(chest);
		}
		return new NavResult(CancelMovementOutcome());
	}

	private NavResult NavigateChest(ChestTargetVerb chest)
	{
		NavigationState state = _surface().NavigateToChest(chest, _playerPos(), out NavigationRegionExhaustion exhaustion);
		if (exhaustion == null)
		{
			return new NavResult(ToOutcome(state));
		}
		return new NavResult(NavOutcome.Unreachable, exhaustion);
	}

	public void ResetChestRegion()
	{
		_surface().ResetChestRegion();
	}

	public void BeginTemporaryZeroOffset()
	{
		_beginTemporaryZeroOffset?.Invoke();
	}

	public void EndTemporaryZeroOffset()
	{
		_endTemporaryZeroOffset?.Invoke();
	}

	public bool TryFindNearbyStandPoint(Vector3 playerPosition, Vector3 chestPosition, float minDistance, float maxDistance, out Vector3 point)
	{
		return _surface().TryFindNearbyFallbackPoint(playerPosition, chestPosition, minDistance, maxDistance, out point);
	}

	private NavOutcome CancelMovementOutcome()
	{
		_surface().Cancel();
		return NavOutcome.Pending;
	}

	public float? RemainingDistance(Vector3 destination, float arrivalRadius)
	{
		return _surface().RemainingDistance(destination, arrivalRadius, _playerPos());
	}

	public NavOutcome Navigate(Vector3 dest, float arrivalRadius)
	{
		return Navigate(dest, arrivalRadius, null);
	}

	private NavOutcome Navigate(Vector3 dest, float arrivalRadius, NavigationPath? path)
	{
		return ToOutcome(_surface().Navigate(dest, _playerPos(), arrivalRadius, path));
	}

	private static NavOutcome ToOutcome(NavigationState state)
	{
		switch (state)
		{
		case NavigationState.Arrived:
			return NavOutcome.Arrived;
		case NavigationState.StuckGiveUp:
		case NavigationState.Failed:
			return NavOutcome.Failed;
		case NavigationState.StuckRepathing:
			return NavOutcome.Pending;
		default:
			return NavOutcome.Moving;
		}
	}

	public void CancelMovement()
	{
		_surface().Cancel();
	}

	public bool IsChestAccepted(ChestInteractionAttempt attempt, FloorObjectEvidenceSnapshot? evidence, out ChestLifecycleSnapshot snapshot)
	{
		snapshot = default;
		bool newlyAccepted;
		return _chest()?.IsAccepted(attempt, attempt.Waypoint, evidence, out snapshot, out newlyAccepted) ?? false;
	}

	public bool IsChestTargetMissing(ChestInteractionAttempt attempt, FloorObjectEvidenceSnapshot? evidence)
	{
		if (evidence != null)
		{
			return _chest()?.IsTargetMissing(attempt, evidence) ?? false;
		}
		return false;
	}

	public bool TryChestInteract(ChestInteractionAttempt attempt, FloorObjectEvidenceSnapshot evidence, out ChestLifecycleSnapshot snapshot, out bool retry)
	{
		snapshot = default;
		retry = false;
		return _chest()?.TryInteract(attempt, evidence, out snapshot, out retry) ?? false;
	}

	public float ChestOpenTimeoutSeconds(ChestInteractionTarget waypoint)
	{
		return _chest()?.GetOpenTimeoutSeconds(waypoint) ?? 30f;
	}

	public bool CanStartChest(ChestInteractionAttempt attempt)
	{
		// Use the existing pre-open wait, without spending a chest attempt.
        return (_pulls?.CanStartChest(DateTime.UtcNow) ?? true) &&
            (_chest()?.CanStart(attempt, attempt.Waypoint) ?? false);
	}

	public ChestOvercapProgress ResolveChestOvercap(ChestInteractionAttempt attempt)
	{
		return _chestOvercap?.Invoke(attempt) ?? ChestOvercapProgress.Ready;
	}
}
