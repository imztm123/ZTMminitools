using System.Collections.Generic;
using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal static class ObjectiveSiteSource
{
	internal readonly record struct ObjectiveSiteFilter(bool OpenBronze, bool OpenSilver, bool OpenGold, bool Banded, bool HuntMobs, bool ProbeRooms, bool Exit);

	internal static float RewardOf(ObjectiveSiteKind kind, FloorChestKind chest)
	{
		return kind switch
		{
			ObjectiveSiteKind.ConfirmedChest => chest switch
			{
				FloorChestKind.Banded => 10f, 
				FloorChestKind.Gold => 5f, 
				FloorChestKind.Silver => 2f, 
				_ => 1f, 
			}, 
			ObjectiveSiteKind.HoardIndicator => 6f, 
			ObjectiveSiteKind.Candidate => 6f, 
			ObjectiveSiteKind.Hoard => 10f, 
			ObjectiveSiteKind.Passage => 50f, 
			ObjectiveSiteKind.Quota => 10f, 
			ObjectiveSiteKind.Roam => 0.5f, 
			ObjectiveSiteKind.RoomProbe => 0.4f, 
			_ => 1f, 
		};
	}

	internal static List<ObjectiveSite> Produce(FloorObjectEvidenceSnapshot evidence, ObjectiveSiteFilter filter, int playerRoom, int spawnRoom, IReadOnlyList<(int Room, Vector3 Pos)> roomAnchors, IReadOnlyList<(int Room, string Key, Vector3 Pos, float P)> candidates, IReadOnlyList<(int Room, Vector3 Pos, string Purpose)> intelProbes)
	{
		List<ObjectiveSite> list = new List<ObjectiveSite>();
		int num = 0;
		foreach (FloorChestEvidence chest in evidence.Chests)
		{
			FloorChestKind kind = chest.Kind;
			if (kind switch
			{
				FloorChestKind.Banded => filter.Banded, 
				FloorChestKind.Gold => filter.OpenGold, 
				FloorChestKind.Silver => filter.OpenSilver, 
				_ => filter.OpenBronze, 
			})
			{
				list.Add(new ObjectiveSite(num++, ObjectiveSiteKind.ConfirmedChest, -1, chest.Object.Position, RewardOf(ObjectiveSiteKind.ConfirmedChest, kind), 3f, ObjectiveSiteStatus.Open, null, kind, $"chest:{chest.Object.EntityId}", 0uL));
			}
		}
		foreach (FloorHoardIndicatorEvidence hoardIndicator in evidence.HoardIndicators)
		{
			if (filter.Banded)
			{
				list.Add(new ObjectiveSite(num++, ObjectiveSiteKind.HoardIndicator, -1, hoardIndicator.Object.Position, RewardOf(ObjectiveSiteKind.HoardIndicator, FloorChestKind.Bronze), 2f, ObjectiveSiteStatus.Open, null, FloorChestKind.Bronze, $"ind:{hoardIndicator.Object.GameObjectId}", 0uL));
			}
		}
		foreach (var (num2, key, position, num3) in candidates)
		{
			if (num2 != spawnRoom)
			{
				list.Add(new ObjectiveSite(num++, ObjectiveSiteKind.Candidate, num2, position, num3, 4f, ObjectiveSiteStatus.Open, null, FloorChestKind.Bronze, key, 0uL));
			}
		}
		foreach (var (num4, position2, value) in intelProbes)
		{
			list.Add(new ObjectiveSite(num++, ObjectiveSiteKind.RoomProbe, num4, position2, RewardOf(ObjectiveSiteKind.RoomProbe, FloorChestKind.Bronze), 6f, ObjectiveSiteStatus.Open, null, FloorChestKind.Bronze, $"probe:{num4}:{value}", 0uL));
		}
		for (int i = 0; i < list.Count; i++)
		{
			ObjectiveSite objectiveSite = list[i];
			if (objectiveSite.RoomIndex >= 0)
			{
				continue;
			}
			int num5 = -1;
			float num6 = 784f;
			foreach (var roomAnchor in roomAnchors)
			{
				int item = roomAnchor.Room;
				Vector3 item2 = roomAnchor.Pos;
				float num7 = Vector3.DistanceSquared(objectiveSite.Position, item2);
				if (num7 < num6)
				{
					num5 = item;
					num6 = num7;
				}
			}
			if (num5 >= 0)
			{
				list[i] = objectiveSite with
				{
					RoomIndex = num5
				};
			}
		}
		return list;
	}
}
