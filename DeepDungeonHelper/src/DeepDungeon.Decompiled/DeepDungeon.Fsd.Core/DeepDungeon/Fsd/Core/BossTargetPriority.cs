namespace DeepDungeon.Fsd.Core;

public readonly record struct BossTargetPriority(uint MaxHp, float CenterDistanceSquared, ulong EntityId)
{
	public bool Precedes(in BossTargetPriority other)
	{
		if (MaxHp >= other.MaxHp)
		{
			if (MaxHp == other.MaxHp)
			{
				if (!(CenterDistanceSquared < other.CenterDistanceSquared))
				{
					if (CenterDistanceSquared == other.CenterDistanceSquared)
					{
						return EntityId < other.EntityId;
					}
					return false;
				}
				return true;
			}
			return false;
		}
		return true;
	}
}
