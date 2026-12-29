using System.Collections.Generic;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Runtime;

internal sealed class PreparedSaveBinding
{
	public SaveSlotSnapshot? Pinned { get; private set; }

	public bool Reusable { get; private set; }

	public int? ExpectedFloor { get; private set; }

	public int? RequiredSlot { get; private set; }

	public int MaxFloor { get; private set; }

	public bool RequireCheckpointMatch { get; private set; }

	public string Description
	{
		get
		{
			SaveSlotSnapshot? pinned = Pinned;
			if (pinned.HasValue)
			{
				SaveSlotSnapshot valueOrDefault = pinned.GetValueOrDefault();
				return L10n.English ? $"Save {valueOrDefault.Index + 1}, starting floor {valueOrDefault.StartFloor}" : L10n.Chinese($"存档 {valueOrDefault.Index + 1}，起点 {valueOrDefault.StartFloor} 层");
			}
			return L10n.Text("唯一存档待读取", "Waiting for the only save slot");
		}
	}

	private readonly bool _savedClimb;

	public PreparedSaveBinding(bool reusable = false, int? expectedFloor = null, int? requiredSlot = null, int maxFloor = 100, bool savedClimb = false)
	{
		_savedClimb = savedClimb;
		ConfigureForEntry(reusable, expectedFloor, requiredSlot, maxFloor);
	}

	public void ConfigureForEntry(bool reusable, int? expectedFloor, int? requiredSlot, int maxFloor = 100)
	{
		Reusable = reusable;
		ExpectedFloor = expectedFloor;
		RequiredSlot = requiredSlot;
		MaxFloor = maxFloor;
	}

	public void PinCheckpoint(SaveSlotSnapshot slot)
	{
		Pinned = slot;
		RequireCheckpointMatch = true;
	}

	public void ReleaseCheckpointPin()
	{
		RequireCheckpointMatch = false;
	}

	public bool Observe(IReadOnlyList<SaveSlotSnapshot> slots, out SaveSlotSnapshot source, out string error)
	{
		int? required = RequiredSlot;
		if (_savedClimb)
		{
			source = default;
			if (!SavedClimbPolicy.Match(slots, ExpectedFloor, required ?? Pinned?.Index, MaxFloor, out int index, out error))
				return false;
			required = index;
		}
		if (!PreparedSavePolicy.TryResolve(slots, Reusable ? Pinned : ((SaveSlotSnapshot?)null), Reusable, ExpectedFloor, out source, out error, required, MaxFloor))
		{
			return false;
		}
		SaveSlotSnapshot? pinned;
		if (RequireCheckpointMatch)
		{
			SaveSlotSnapshot value = source;
			pinned = Pinned;
			if (value != pinned)
			{
				error = "存档内容与暂停时的纪录不符，无法继续。";
				return false;
			}
		}
		if (Pinned.HasValue && source.Index != Pinned.Value.Index)
		{
			error = "来源存档槽位已变更；已停止。";
			return false;
		}
		pinned = Pinned;
		if (pinned.HasValue)
		{
			SaveSlotSnapshot valueOrDefault = pinned.GetValueOrDefault();
			if (_savedClimb && valueOrDefault.StartFloor == source.StartFloor && valueOrDefault != source)
			{
				error = L10n.Text("存档在入场前发生变化，已停止。", "The save changed before entry. Stopped.");
				return false;
			}
			if (source.Identity != valueOrDefault.Identity || ((!ExpectedFloor.HasValue || valueOrDefault.StartFloor == ExpectedFloor.Value) && source.Progress != valueOrDefault.Progress))
			{
				error = "来源存档内容已变更；已停止。";
				return false;
			}
		}
		Pinned = source;
		return true;
	}
}
