using System;
using System.Collections.Generic;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.System.Scheduler.Base;
using Lumina.Excel.Sheets;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Encounter;

internal static class MechanicTimelineReader
{
	private static readonly Dictionary<uint, ushort> Timelines = new Dictionary<uint, ushort>();

	internal unsafe static MechanicTimelineObservation? Capture(Character* character, ulong caster, uint action, uint sequence, DateTime now)
	{
		if (character == null)
		{
			return null;
		}
		CastInfo* castInfo = character->GetCastInfo();
		if (castInfo == null || castInfo->ResponseGlobalSequence != sequence || castInfo->ResponseActionId != action)
		{
			return null;
		}
		if (!Timelines.TryGetValue(action, out var value))
		{
			value = (ushort)((Service.DataManager.GameData.GetExcelSheet<Lumina.Excel.Sheets.Action>()?.GetRowOrDefault(action))?.AnimationEnd.RowId ?? 0);
			Timelines.Add(action, value);
		}
		if (value == 0)
		{
			return null;
		}
		ActionTimelineSequencer* ptr = &character->Timeline.TimelineSequencer;
		for (uint num = 0u; num < 14; num++)
		{
			if (ptr->GetSlotTimeline(num) != value)
			{
				continue;
			}
			SchedulerTimeline* schedulerTimeline = ptr->GetSchedulerTimeline(num);
			if (schedulerTimeline != null)
			{
				float currentTimestamp = schedulerTimeline->TimelineController.CurrentTimestamp;
				float num2 = ((float*)schedulerTimeline)[144];
				if (float.IsFinite(currentTimestamp) && !(currentTimestamp < 0f) && float.IsFinite(num2) && !(num2 < 0f))
				{
					return new MechanicTimelineObservation(caster, action, sequence, value, now, currentTimestamp, num2);
				}
			}
		}
		return null;
	}
}
