using System.Collections.Generic;

namespace DeepDungeon.Fsd.Core;

public static class OwnedSavePolicy
{
	public static string? ValidateForDeletion(IReadOnlyList<SaveSlotSnapshot> slots, int ownedSlot, int entryFloor, SaveSlotSnapshot? pinned)
	{
		SaveSlotSnapshot saveSlotSnapshot = default;
		int num = 0;
		foreach (SaveSlotSnapshot slot in slots)
		{
			if (slot.Index == ownedSlot)
			{
				saveSlotSnapshot = slot;
				num++;
			}
		}
		if (ownedSlot < 0 || entryFloor < 1 || num != 1 || saveSlotSnapshot.Empty || saveSlotSnapshot.Progress == null || saveSlotSnapshot.StartFloor < entryFloor || saveSlotSnapshot.StartFloor > entryFloor + 10)
		{
			return "本任务存档内容与预期层段不符；停止清理。";
		}
		if (pinned.HasValue)
		{
			SaveSlotSnapshot valueOrDefault = pinned.GetValueOrDefault();
			if (saveSlotSnapshot.Index != valueOrDefault.Index || saveSlotSnapshot.Identity != valueOrDefault.Identity)
			{
				return "本任务存档来源资讯已变更；停止清理。";
			}
		}
		return null;
	}
}
