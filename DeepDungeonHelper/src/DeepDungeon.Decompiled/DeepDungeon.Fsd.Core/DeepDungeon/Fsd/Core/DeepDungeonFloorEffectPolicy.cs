namespace DeepDungeon.Fsd.Core;

public static class DeepDungeonFloorEffectPolicy
{
	public static bool HasHarmfulSerenityRemovableEffect(byte statusRowId, byte banRowId, byte dangerRowId)
	{
		if (!IsHarmfulStatus(statusRowId) && !IsHarmfulBan(banRowId))
		{
			return IsHarmfulDanger(dangerRowId);
		}
		return true;
	}

	public static bool IsHarmfulStatus(byte rowId)
	{
		if ((uint)(rowId - 1) <= 2u || rowId == 5)
		{
			return true;
		}
		return false;
	}

	public static bool IsHarmfulBan(byte rowId)
	{
		if ((uint)(rowId - 1) <= 1u || (uint)(rowId - 4) <= 3u)
		{
			return true;
		}
		return false;
	}

	public static bool IsHarmfulDanger(byte rowId)
	{
		return rowId == 1;
	}
}
