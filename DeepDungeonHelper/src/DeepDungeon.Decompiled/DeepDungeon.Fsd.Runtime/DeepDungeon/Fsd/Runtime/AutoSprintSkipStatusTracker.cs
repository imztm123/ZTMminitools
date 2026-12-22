using System;
using System.Collections.Generic;

namespace DeepDungeon.Fsd.Runtime;

public readonly record struct AutoSprintSkipStatusChanges(IReadOnlyList<uint> Added, bool Cleared);

public sealed class AutoSprintSkipStatusTracker
{
	private readonly HashSet<uint> _active = new HashSet<uint>();

	public AutoSprintSkipStatusChanges Update(IEnumerable<uint> activeStatusIds)
	{
		HashSet<uint> next = new HashSet<uint>(activeStatusIds);
		List<uint> added = new List<uint>();
		foreach (uint statusId in next)
		{
			if (!_active.Contains(statusId))
			{
				added.Add(statusId);
			}
		}
		added.Sort();
		bool cleared = _active.Count != 0 && next.Count == 0;
		_active.Clear();
		foreach (uint statusId in next)
		{
			_active.Add(statusId);
		}
		return new AutoSprintSkipStatusChanges(added, cleared);
	}
}
