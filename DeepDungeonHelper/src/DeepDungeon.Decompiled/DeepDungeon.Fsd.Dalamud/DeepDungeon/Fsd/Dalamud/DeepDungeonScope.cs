using System;
using Dalamud.Game.ClientState.Conditions;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

namespace DeepDungeon.Fsd.Dalamud;

internal static class DeepDungeonScope
{
	internal static bool IsAllowed(in DeepDungeonStateSnapshot state, out string reason)
	{
		return ValidateSnapshot(in state, Service.ClientState.TerritoryType, out reason);
	}

	internal static bool ValidateSnapshot(in DeepDungeonStateSnapshot state, uint territoryId, out string reason, bool allowResultTravel = false)
	{
		if (!state.IsValid)
		{
			reason = "snapshot-invalid";
			return false;
		}
		if (!state.IsInDeepDungeonTerritory)
		{
			reason = "not-deep-dungeon-territory";
			return false;
		}
		if (!state.IsInDuty)
		{
			reason = "not-in-duty";
			return false;
		}
		if (state.IsTransitioning)
		{
			reason = "transitioning";
			return false;
		}
		if (state.DungeonId < 1u || state.DungeonId > 4u)
		{
			reason = "dungeon-id-invalid";
			return false;
		}
		if (state.Floor == 0)
		{
			reason = "floor-invalid";
			return false;
		}
		DeepDungeonFloorKind classified = DeepDungeonFloorClassifier.Classify(state.DungeonId, state.Floor);
		if (classified == DeepDungeonFloorKind.Unknown)
		{
			reason = "floor-unknown";
			return false;
		}
		if (classified != state.FloorKind)
		{
			reason = "floor-kind-mismatch";
			return false;
		}
		// Result floors are valid only for the two opt-in travel consumers.
        // They must still pass every live territory, floor and session check.
        if (classified != DeepDungeonFloorKind.Mob && classified != DeepDungeonFloorKind.Boss &&
            !(allowResultTravel && classified == DeepDungeonFloorKind.Result))
		{
			reason = "floor-kind-not-allowed";
			return false;
		}
		if (!DungeonCatalog.TryGetByTerritoryId(territoryId, out DungeonData dungeon) || dungeon.DutyDungeonId != state.DungeonId)
		{
			reason = "territory-dungeon-mismatch";
			return false;
		}
		if (!dungeon.TerritoryFloorRanges.TryGetValue(territoryId, out (int startFloor, int endFloor) range) || state.Floor < range.startFloor || state.Floor > range.endFloor)
		{
			reason = "territory-floor-mismatch";
			return false;
		}
		reason = string.Empty;
		return true;
	}

	internal static bool ValidateLiveSample(in DeepDungeonStateSnapshot snapshot, uint territoryId, out string reason) =>
        ValidateSnapshot(in snapshot, territoryId, out reason, allowResultTravel: true);

    // Direct callers (including timeout handling) stay on normal/boss floors.
    // The scope gate must first be able to sample a result floor before it applies
    // the per-consumer opt-in to BOTH engine and native snapshots.
    internal static unsafe bool TryReadLive(out DeepDungeonStateSnapshot snapshot, out string reason, bool forScopeGate = false)
	{
		snapshot = default(DeepDungeonStateSnapshot);
		try
		{
			EventFramework* framework = EventFramework.Instance();
			InstanceContentDeepDungeon* dd = (framework == null) ? null : framework->GetInstanceContentDeepDungeon();
			bool loggedIn = Service.ClientState.IsLoggedIn;
			bool inTerritory = loggedIn && DeepDungeonHelper.IsInDeepDungeon();
			bool zoning = !loggedIn
				|| Service.Condition[ConditionFlag.BetweenAreas]
				|| Service.Condition[ConditionFlag.BetweenAreas51]
				|| Service.LocalPlayer == null
				|| dd == null
				|| dd->Floor == 0;
			uint dungeonId = (dd == null) ? 0u : dd->DeepDungeonId;
			byte floor = (dd == null) ? (byte)0 : dd->Floor;
			DeepDungeonFloorKind kind = DeepDungeonFloorClassifier.Classify(dungeonId, floor);
			bool valid = !zoning && inTerritory && dungeonId != 0u && floor > 0 && kind != DeepDungeonFloorKind.Unknown;
			snapshot = new DeepDungeonStateSnapshot(
				IsValid: valid,
				IsInDeepDungeonTerritory: inTerritory,
				IsInDuty: valid,
				DungeonId: dungeonId,
				Floor: floor,
				FloorKind: kind,
				IsTransitioning: zoning,
				Revision: 0L);
			if (!valid)
			{
				reason = !loggedIn ? "not-logged-in" : (zoning ? "transitioning" : "live-scope-invalid");
				return false;
			}
			return forScopeGate
                ? ValidateLiveSample(in snapshot, Service.ClientState.TerritoryType, out reason)
                : IsAllowed(in snapshot, out reason);
		}
		catch (Exception ex)
		{
			reason = "scope-read-failed:" + ex.GetType().Name;
			return false;
		}
	}
}
