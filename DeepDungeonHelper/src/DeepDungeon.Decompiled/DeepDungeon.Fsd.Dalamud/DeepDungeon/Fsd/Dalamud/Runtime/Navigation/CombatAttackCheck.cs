using System.Numerics;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Navigation;

internal readonly record struct CombatAttackCheck(bool InRange, CombatSight Sight, CombatSight OffsetSight, Vector3 HitPoint, Vector3 OffsetHitPoint, bool HasOffset = false)
{
	public bool Allowed
	{
		get
		{
			if (InRange && Sight == CombatSight.Clear)
			{
				if (HasOffset)
				{
					return OffsetSight == CombatSight.Clear;
				}
				return true;
			}
			return false;
		}
	}

	public bool SightBlocked
	{
		get
		{
			if (Sight != CombatSight.Blocked)
			{
				if (HasOffset)
				{
					return OffsetSight == CombatSight.Blocked;
				}
				return false;
			}
			return true;
		}
	}

	public bool? AvailableResult
	{
		get
		{
			if (!Allowed)
			{
				if (InRange && !SightBlocked)
				{
					return null;
				}
				return false;
			}
			return true;
		}
	}
}
