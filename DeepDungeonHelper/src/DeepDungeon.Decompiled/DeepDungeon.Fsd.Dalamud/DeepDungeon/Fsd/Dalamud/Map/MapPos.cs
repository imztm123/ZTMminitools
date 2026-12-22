using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

namespace DeepDungeon.Fsd.Dalamud.Map;

internal static class MapPos
{
	private const int MaxRoomsPerFloor = 25;

	public unsafe static bool TryGetRoomCenter(InstanceContentDeepDungeon* dd, int roomIndex, out Vector3 center)
	{
		center = default;
		if (dd == null || roomIndex < 0 || roomIndex >= 25)
		{
			return false;
		}
		FloorMapKey? floorMapKey = FloorMapKey.For(dd);
		if (floorMapKey.HasValue)
		{
			FloorMapKey valueOrDefault = floorMapKey.GetValueOrDefault();
			FloorMap? floorMap = FloorMap.Get(valueOrDefault, 0);
			Vector3? vector = ((floorMap != null) ? floorMap.Centers[roomIndex] : ((Vector3?)null));
			if (vector.HasValue)
			{
				Vector3 valueOrDefault2 = vector.GetValueOrDefault();
				center = valueOrDefault2;
				return true;
			}
		}
		return false;
	}
}
