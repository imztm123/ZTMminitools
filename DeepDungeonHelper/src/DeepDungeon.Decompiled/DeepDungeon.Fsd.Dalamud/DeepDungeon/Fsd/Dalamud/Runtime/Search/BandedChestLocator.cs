using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Search;

internal static class BandedChestLocator
{
	internal readonly record struct HoardIndicatorMatch(Vector3 Position, uint BaseId, ulong GameObjectId, uint EntityId, ushort ObjectIndex, string Name, string ObjectKind, byte SubKind, bool IsTargetable, bool IsBandedChest, string Address);

	internal const uint HoardIndicatorBaseId = 2007542u;

	public static bool TryFindNearestToPlayer(FloorObjectEvidenceSnapshot evidence, out Vector3? position)
	{
		position = null;
		if (!evidence.Available)
		{
			return false;
		}
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		float num = float.MaxValue;
		for (int i = 0; i < evidence.Chests.Count; i++)
		{
			FloorChestEvidence floorChestEvidence = evidence.Chests[i];
			if (floorChestEvidence.Kind == FloorChestKind.Banded && floorChestEvidence.Object.IsTargetable)
			{
				if (localPlayer == null)
				{
					position = floorChestEvidence.Object.Position;
					return true;
				}
				float num2 = DistanceSquaredXZ(floorChestEvidence.Object.Position, localPlayer.Position);
				if (num2 < num)
				{
					position = floorChestEvidence.Object.Position;
					num = num2;
				}
			}
		}
		return true;
	}

	public static bool TryFindNearestAround(FloorObjectEvidenceSnapshot evidence, Vector3 around, float radius, out Vector3? position)
	{
		position = null;
		if (!evidence.Available)
		{
			return false;
		}
		float num = radius * radius;
		float num2 = float.MaxValue;
		for (int i = 0; i < evidence.Chests.Count; i++)
		{
			FloorChestEvidence floorChestEvidence = evidence.Chests[i];
			if (floorChestEvidence.Kind == FloorChestKind.Banded && floorChestEvidence.Object.IsTargetable)
			{
				float num3 = DistanceSquaredXZ(floorChestEvidence.Object.Position, around);
				if (num3 <= num && num3 < num2)
				{
					position = floorChestEvidence.Object.Position;
					num2 = num3;
				}
			}
		}
		return true;
	}

	public static bool TryFindHoardIndicatorMatch(FloorObjectEvidenceSnapshot evidence, out HoardIndicatorMatch? indicator)
	{
		indicator = null;
		if (!evidence.Available)
		{
			return false;
		}
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		float num = float.MaxValue;
		for (int i = 0; i < evidence.HoardIndicators.Count; i++)
		{
			FloorHoardIndicatorEvidence floorHoardIndicatorEvidence = evidence.HoardIndicators[i];
			FloorObjectEvidence floorObjectEvidence = floorHoardIndicatorEvidence.Object;
			HoardIndicatorMatch value = new HoardIndicatorMatch(floorObjectEvidence.Position, floorObjectEvidence.BaseId, floorObjectEvidence.GameObjectId, floorObjectEvidence.EntityId, floorObjectEvidence.ObjectIndex, floorHoardIndicatorEvidence.Name, floorHoardIndicatorEvidence.ObjectKind, floorHoardIndicatorEvidence.SubKind, floorObjectEvidence.IsTargetable, IsBandedChest: false, floorHoardIndicatorEvidence.Address);
			if (localPlayer == null)
			{
				indicator = value;
				return true;
			}
			float num2 = DistanceSquaredXZ(floorObjectEvidence.Position, localPlayer.Position);
			if (num2 < num)
			{
				indicator = value;
				num = num2;
			}
		}
		return true;
	}

	private static float DistanceSquaredXZ(Vector3 left, Vector3 right)
	{
		float num = left.X - right.X;
		float num2 = left.Z - right.Z;
		return num * num + num2 * num2;
	}
}
