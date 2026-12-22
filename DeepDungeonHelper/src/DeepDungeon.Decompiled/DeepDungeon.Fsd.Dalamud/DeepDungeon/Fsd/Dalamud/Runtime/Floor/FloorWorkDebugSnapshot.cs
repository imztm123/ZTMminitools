using System.Collections.Generic;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Coord;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed record FloorWorkDebugSnapshot(FloorPhase Phase, string TaskPhase, string Status, int HoardCount, HoardEvidenceState HoardEvidenceState, Vector3? CachedHoardIndicatorPos, IReadOnlyList<int> RoomPath, HashSet<int> CompletedRooms, IReadOnlyList<ObjectiveSite> Work)
{
	public int CurrentRoomIdx => 0;

	public int? CurrentTargetRoom
	{
		get
		{
			if (Work.Count <= 0 || Work[0].RoomIndex < 0)
			{
				return null;
			}
			return Work[0].RoomIndex;
		}
	}
}
