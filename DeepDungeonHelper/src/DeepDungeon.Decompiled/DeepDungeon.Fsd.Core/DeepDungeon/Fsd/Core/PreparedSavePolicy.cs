using System;
using System.Collections.Generic;

namespace DeepDungeon.Fsd.Core;

public static class PreparedSavePolicy
{
	public static bool TryResolve(IReadOnlyList<SaveSlotSnapshot> slots, SaveSlotSnapshot? pinned, bool reusable, int? expectedFloor, out SaveSlotSnapshot source, out string error, int? requiredSlot = null, int maxFloor = 100)
	{
		source = default;
		error = string.Empty;
		int num = Math.Max(1, maxFloor - 9);
		int num2 = 0;
		bool flag = requiredSlot.HasValue && !reusable;
		foreach (SaveSlotSnapshot slot in slots)
		{
			if (!slot.Empty && (!flag || slot.Index == requiredSlot.GetValueOrDefault()))
			{
				source = slot;
				num2++;
			}
		}
		if (num2 != 1)
		{
			ref string reference = ref error;
			string text;
			if (flag)
			{
				text = "本任务管理的存档不存在或槽位资料不唯一；已停止，不会改选其他存档。";
			}
			else
			{
				text = ((num2 == 0) ? "请先准备一个存档。" : "使用既有存档要求有且只有一个存档；请自行整理后重试。");
			}
			reference = text;
		}
		else if (source.Index < 0)
		{
			error = "无法识别来源槽位。";
		}
		else if (!source.Enterable)
		{
			error = (flag ? "本任务存档目前无法入场；已停止，不会改选其他存档。" : "唯一存档目前无法入场，不能被当成空槽位。");
		}
		else if (source.StartFloor < 1 || source.StartFloor > num || source.StartFloor % 10 != 1)
		{
			error = "无法可靠识别存档起点，或存档已完成／不可入场。";
		}
		else if (reusable && source.StartFloor > 21)
		{
			error = "PT 31 层起弃本会使存档失效；复用玩法只接受 1、11、21 层起点。";
		}
		else if (pinned.HasValue && (source.Index != pinned.Value.Index || source.Progress != pinned.Value.Progress || source.Identity != pinned.Value.Identity))
		{
			error = "来源存档已变更；已停止，不会改选另一份存档。";
		}
		else if (expectedFloor.HasValue && source.StartFloor != expectedFloor.Value)
		{
			error = $"存档起点为 {source.StartFloor}，预期为 {expectedFloor.Value}；已停止。";
		}
		return error.Length == 0;
	}
}
