namespace DeepDungeon.Fsd.Dalamud;

internal static class MagiciteSlotMapping
{
	internal static bool TryGetDefinitionIndex(byte runtimeTypeId, int definitionCount, out int definitionIndex)
	{
		definitionIndex = -1;
		if (runtimeTypeId == 0 || definitionCount <= 0)
		{
			return false;
		}
		int num = runtimeTypeId - 1;
		if ((uint)num >= (uint)definitionCount)
		{
			return false;
		}
		definitionIndex = num;
		return true;
	}

	internal static bool TryGetRowKind(byte deepDungeonType, int definitionIndex, out MagiciteRowKind rowKind)
	{
		rowKind = MagiciteRowKind.Unknown;
		if (definitionIndex < 0)
		{
			return false;
		}
		MagiciteRowKind magiciteRowKind;
		switch (deepDungeonType)
		{
		case 1:
			if (definitionIndex <= 3)
			{
				magiciteRowKind = MagiciteRowKind.MagicStone;
				break;
			}
			goto default;
		case 2:
			if (definitionIndex <= 3)
			{
				magiciteRowKind = MagiciteRowKind.Demiclone;
				break;
			}
			goto default;
		case 3:
			if (definitionIndex == 0)
			{
				magiciteRowKind = MagiciteRowKind.MagicStone;
				break;
			}
			if (definitionIndex == 1 || definitionIndex == 2)
			{
				magiciteRowKind = MagiciteRowKind.Demiclone;
				break;
			}
			goto default;
		default:
			magiciteRowKind = MagiciteRowKind.Unknown;
			break;
		}
		rowKind = magiciteRowKind;
		return rowKind != MagiciteRowKind.Unknown;
	}
}
