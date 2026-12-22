using System.Collections.Generic;

namespace DeepDungeon.Fsd.Core;

public static class EntryMenuChoice
{
	public static int FindUnique(IReadOnlyList<string> labels, string expected)
	{
		if (string.IsNullOrWhiteSpace(expected))
		{
			return -1;
		}
		int num = -1;
		for (int i = 0; i < labels.Count; i++)
		{
			if (labels[i] == expected)
			{
				if (num >= 0)
				{
					return -1;
				}
				num = i;
			}
		}
		return num;
	}
}
