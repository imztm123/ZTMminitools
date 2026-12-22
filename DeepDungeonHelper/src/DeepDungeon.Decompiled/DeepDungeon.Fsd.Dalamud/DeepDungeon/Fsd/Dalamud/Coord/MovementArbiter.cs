using System.Collections.Generic;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal sealed class MovementArbiter
{
	private FloorOperation? _owner;

	internal FloorOperation? Resolve(IReadOnlyList<(FloorOperation op, MoveClaim claim)> claims)
	{
		FloorOperation floorOperation = null;
		MoveClaim moveClaim = MoveClaim.None;
		for (int i = 0; i < claims.Count; i++)
		{
			var (floorOperation2, moveClaim2) = claims[i];
			if (moveClaim2.Priority < moveClaim.Priority)
			{
				moveClaim = moveClaim2;
				floorOperation = floorOperation2;
			}
		}
		if (floorOperation != _owner)
		{
			_owner?.OnPreempted();
			_owner = floorOperation;
		}
		return floorOperation;
	}
}
