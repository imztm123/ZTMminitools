using System;
using System.Collections.Generic;
using System.Globalization;

namespace DeepDungeon.Fsd.Runtime;

public static class AutoSprintSkipStatuses
{
	public static readonly uint[] DefaultStatusIds = { 50u, 4709u, 4385u, 3125u, 2997u, 2996u, 1548u };

	public static bool IsDefaultStatus(uint statusId)
	{
		return Array.IndexOf(DefaultStatusIds, statusId) >= 0;
	}

	public static List<uint> NormalizeCustom(IEnumerable<uint>? custom)
	{
		List<uint> result = new List<uint>();
		if (custom == null)
		{
			return result;
		}
		HashSet<uint> seen = new HashSet<uint>(DefaultStatusIds);
		foreach (uint statusId in custom)
		{
			if (statusId != 0u && seen.Add(statusId))
			{
				result.Add(statusId);
			}
		}
		return result;
	}

	public static HashSet<uint> Merge(IEnumerable<uint>? custom)
	{
		HashSet<uint> result = new HashSet<uint>(DefaultStatusIds);
		// The result set already contains defaults and removes duplicates.
		if (custom != null)
		{
			foreach (uint id in custom)
			{
				if (id != 0u) result.Add(id);
			}
		}
		return result;
	}

	public static bool TryParse(string? text, out uint statusId)
	{
		statusId = 0u;
		if (string.IsNullOrWhiteSpace(text))
		{
			return false;
		}
		if (!uint.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out statusId))
		{
			return false;
		}
		return statusId != 0u;
	}
}
