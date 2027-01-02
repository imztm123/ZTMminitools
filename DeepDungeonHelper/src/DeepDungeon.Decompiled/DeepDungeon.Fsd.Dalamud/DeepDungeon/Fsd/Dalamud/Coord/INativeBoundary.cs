// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-22.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal interface INativeBoundary
{
	string? LastNavFailure => null;

	SiteSearchBoundary? Search { get; }

	float EncounterAttackRange => 3f;

	NavResult Execute(IClaimVerb? verb);

	NavOutcome Navigate(Vector3 dest, float arrivalRadius);

	void CancelMovement();

	void ResetChestRegion()
	{
	}

	void BeginTemporaryZeroOffset()
	{
	}

	void EndTemporaryZeroOffset()
	{
	}

	bool TryFindNearbyStandPoint(Vector3 playerPosition, Vector3 chestPosition, float minDistance, float maxDistance, out Vector3 point)
	{
		point = default(Vector3);
		return false;
	}

	float? RemainingDistance(Vector3 destination, float arrivalRadius)
	{
		return null;
	}

	bool IsChestAccepted(ChestInteractionAttempt attempt, FloorObjectEvidenceSnapshot? evidence, out ChestLifecycleSnapshot snapshot);

	bool IsChestTargetMissing(ChestInteractionAttempt attempt, FloorObjectEvidenceSnapshot? evidence);

	bool TryChestInteract(ChestInteractionAttempt attempt, FloorObjectEvidenceSnapshot evidence, out ChestLifecycleSnapshot snapshot, out bool retry);

	float ChestOpenTimeoutSeconds(ChestInteractionTarget waypoint);

	bool CanStartChest(ChestInteractionAttempt attempt)
	{
		return true;
	}

	ChestPositionObservation ObserveChestPosition(ChestInteractionAttempt attempt, FloorObjectEvidenceSnapshot? evidence)
	{
		return default;
	}

	ChestOvercapProgress ResolveChestOvercap(ChestInteractionAttempt attempt)
	{
		return ChestOvercapProgress.Ready;
	}

	QuotaSearchResult NextQuotaSearchRoom(Vector3 position) => Search?.NextQuotaSearchRoom(position) ?? default;

	void CompleteQuotaSearchRoom(int room, bool reached) => Search?.CompleteQuotaSearchRoom(room, reached);

	EnemyChaseTarget? ChaseTarget(Vector3 playerPos, bool allowNewTargets);

    IHoardField HoardField => null;

    // Never fall back to a floor-wide chase for a revealed hoard.
    EnemyChaseTarget? HoardBlocker(Vector3 player, Vector3 chest, ulong previous) => null;

    bool TryHoardStand(Vector3 player, Vector3 chest, float radius, Vector3? previous, out Vector3 stand)
    {
        stand = default;
        return false;
    }

	EnemyChaseTarget? ChaseAfterQuotaSearch(Vector3 playerPos) => ChaseTarget(playerPos, true);

	BossNavigationTarget? SelectEncounterTarget(EncounterPlanningSnapshot snapshot)
	{
		EncounterHintState hints = snapshot.Hints;
		if ((object)hints != null && hints.HasTargetDirective)
		{
			EncounterHintTarget attackTarget = hints.AttackTarget;
			if ((object)attackTarget != null)
			{
				return new BossNavigationTarget(attackTarget.Position, attackTarget.Radius);
			}
		}
		return null;
	}
}
