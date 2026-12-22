using System.Collections.Generic;
using System.Linq;

namespace DeepDungeon.Fsd.Core;

public static class DeepDungeonBoardFormResolver
{
	private static readonly int[] TwentyOneBrownIndices = new int[4] { 0, 4, 20, 24 };

	private static readonly int[] FifteenBrownIndices = new int[10] { 0, 1, 2, 3, 4, 20, 21, 22, 23, 24 };

	public static bool TryResolve(IReadOnlyList<bool> structuralRoomCenters, out DeepDungeonBoardForm form)
	{
		form = DeepDungeonBoardForm.Unknown;
		if (structuralRoomCenters.Count != 25)
		{
			return false;
		}
		if (MatchesMask(structuralRoomCenters, TwentyOneBrownIndices))
		{
			form = DeepDungeonBoardForm.TwentyOnePosition;
			return true;
		}
		if (MatchesMask(structuralRoomCenters, FifteenBrownIndices))
		{
			form = DeepDungeonBoardForm.FifteenPosition;
			return true;
		}
		return false;
	}

	public static bool IsBrownStructuralCell(DeepDungeonBoardForm form, int index)
	{
		switch (form)
		{
		case DeepDungeonBoardForm.TwentyOnePosition:
		{
			bool result;
			switch (index)
			{
			case 0:
			case 4:
			case 20:
			case 24:
				result = true;
				break;
			default:
				result = false;
				break;
			}
			return result;
		}
		case DeepDungeonBoardForm.FifteenPosition:
			return index <= 4 || index >= 20;
		default:
			return false;
		}
	}

	private static bool MatchesMask(IReadOnlyList<bool> centers, IReadOnlyList<int> brownIndices)
	{
		for (int i = 0; i < centers.Count; i++)
		{
			bool flag = !brownIndices.Contains(i);
			if (centers[i] != flag)
			{
				return false;
			}
		}
		return true;
	}
}
