using System.Numerics;

namespace DeepDungeon.Fsd.Core;

public readonly record struct PassageGoal(int Room, Vector3 Position, ulong ActorId = 0uL, int SearchDoor = 0)
{
	public bool IsSearch => ActorId == 0;

	public string Key
	{
		get
		{
			if (IsSearch)
			{
				if (SearchDoor == 0)
				{
					return $"pass:search:{Room}";
				}
				return $"pass:search:{Room}:door:{SearchDoor}";
			}
			return $"pass:{ActorId}";
		}
	}
}
