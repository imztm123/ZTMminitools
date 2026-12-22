using System.Numerics;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Navigation;

internal readonly record struct CombatSightSample(Vector3 Origin, Vector3 OffsetOrigin, Vector3 End, CombatSight Normal, CombatSight Offset, Vector3 NormalHit, Vector3 OffsetHit, float YOffset = 0f)
{
	public bool HasOffset => CombatPositionNavigation.HasYOffset(YOffset);

	public bool Blocked
	{
		get
		{
			if (Normal != CombatSight.Blocked)
			{
				if (HasOffset)
				{
					return Offset == CombatSight.Blocked;
				}
				return false;
			}
			return true;
		}
	}

	public bool Clear
	{
		get
		{
			if (Normal == CombatSight.Clear)
			{
				if (HasOffset)
				{
					return Offset == CombatSight.Clear;
				}
				return true;
			}
			return false;
		}
	}
}
