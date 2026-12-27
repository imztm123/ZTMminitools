#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-26.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections.Generic;
using System.Numerics;

namespace DeepDungeon.Fsd.Core;

public readonly record struct HostilePresence(Vector3 Position, int RoomIndex);

public enum ChestOffsetRaiseGateResult
{
	Allowed = 0,
	Disabled = 1,
	BlockedByHostile = 2,
	OnlyExcludedHostiles = 3
}

public static class FlexibleDynamicOffsetPolicy
{
	// Horizontal distance: the current Y offset must not hide a nearby mimic.
	public const float MimicSafetyRadiusMeters = 25f;

	public static bool MimicThreatens(Vector3 player, Vector3 destination, Vector3 mob)
	{
		const float limit = MimicSafetyRadiusMeters * MimicSafetyRadiusMeters;
		static float XZ(Vector3 a, Vector3 b) => (a.X-b.X)*(a.X-b.X) + (a.Z-b.Z)*(a.Z-b.Z);
		return XZ(player, mob) <= limit || XZ(destination, mob) <= limit;
	}

	public const float ChestSafeHostileRadiusMeters = 16.0f;

	public const float ChestDirectAggroRadiusMeters = 9.5f;

	public const float ChestBlockingHostileClearRadiusMeters = 18.0f;

	public static bool AllowsCombatDynamicOffset(bool flexibleEnabled)
	{
		return flexibleEnabled;
	}

	public static bool AllowsUnaggroedCombatRaise(bool flexibleEnabled, bool hasOtherUntriedHostileOnFloor)
	{
		return flexibleEnabled && !hasOtherUntriedHostileOnFloor;
	}

	public static ChestOffsetRaiseGateResult EvaluateChestDynamicOffset(bool flexibleEnabled, bool anyHostileNearby)
	{
		if (!flexibleEnabled)
		{
			return ChestOffsetRaiseGateResult.Disabled;
		}
		return anyHostileNearby
			? ChestOffsetRaiseGateResult.BlockedByHostile
			: ChestOffsetRaiseGateResult.Allowed;
	}

	public static bool AllowsChestDynamicOffset(bool flexibleEnabled, bool anyHostileNearby)
	{
		return EvaluateChestDynamicOffset(flexibleEnabled, anyHostileNearby) == ChestOffsetRaiseGateResult.Allowed;
	}

	public static bool IsAnyHostileWithinSafetyRadius(
		Vector3 playerPosition,
		Vector3 chestPosition,
		IEnumerable<Vector3> hostilePositions,
		float radiusMeters = ChestSafeHostileRadiusMeters)
	{
		if (hostilePositions == null || !float.IsFinite(radiusMeters) || radiusMeters <= 0f)
		{
			return false;
		}
		float radiusSq = radiusMeters * radiusMeters;
		foreach (Vector3 hostile in hostilePositions)
		{
			if (!float.IsFinite(hostile.X) || !float.IsFinite(hostile.Z))
			{
				continue;
			}
			float pdx = hostile.X - playerPosition.X;
			float pdz = hostile.Z - playerPosition.Z;
			if (pdx * pdx + pdz * pdz <= radiusSq)
			{
				return true;
			}
			float cdx = hostile.X - chestPosition.X;
			float cdz = hostile.Z - chestPosition.Z;
			if (cdx * cdx + cdz * cdz <= radiusSq)
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>
	/// Room-aware chest safety check: a live hostile threatens chest offset raising if it is
	/// within direct aggro range (9.5m) of player or chest, OR in the same room as player/chest
	/// within 16m. Mobs behind walls in adjacent rooms beyond 9.5m do not block opening chests
	/// in an otherwise empty room.
	/// </summary>
	public static bool IsAnyHostileThreateningChest(
		Vector3 playerPosition,
		int playerRoomIndex,
		Vector3 chestPosition,
		int chestRoomIndex,
		IEnumerable<HostilePresence> hostiles,
		float sameRoomRadiusMeters = ChestSafeHostileRadiusMeters,
		float directRadiusMeters = ChestDirectAggroRadiusMeters)
	{
		if (hostiles == null)
		{
			return false;
		}
		foreach (HostilePresence hostile in hostiles)
			if (ThreatensChest(playerPosition, playerRoomIndex, chestPosition, chestRoomIndex, hostile,
				sameRoomRadiusMeters, directRadiusMeters)) return true;
		return false;
	}

	public static bool ThreatensChest(Vector3 playerPosition, int playerRoomIndex, Vector3 chestPosition,
		int chestRoomIndex, HostilePresence hostile, float sameRoomRadiusMeters = ChestSafeHostileRadiusMeters,
		float directRadiusMeters = ChestDirectAggroRadiusMeters)
	{
		var pos = hostile.Position;
		if (!float.IsFinite(pos.X) || !float.IsFinite(pos.Z)) return false;
		float pdx = pos.X - playerPosition.X, pdz = pos.Z - playerPosition.Z;
		float cdx = pos.X - chestPosition.X, cdz = pos.Z - chestPosition.Z;
		float nearestSq = Math.Min(pdx*pdx + pdz*pdz, cdx*cdx + cdz*cdz);
		if (nearestSq <= directRadiusMeters * directRadiusMeters) return true;
		bool sameRoom = hostile.RoomIndex >= 0 && (hostile.RoomIndex == playerRoomIndex || hostile.RoomIndex == chestRoomIndex);
		bool unknownRoom = hostile.RoomIndex < 0 && playerRoomIndex < 0 && chestRoomIndex < 0;
		if ((sameRoom || unknownRoom) && nearestSq <= sameRoomRadiusMeters * sameRoomRadiusMeters) return true;
		return false;
	}
}
