using System;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

internal static unsafe class QueueInfoCompat
{
    public static bool PoppedMatches(ContentsFinderQueueInfo* info, PtEntryText text, int floor)
        => info->PoppedQueueEntry.ContentType == ContentsId.ContentsType.Regular
           && text.MatchesDuty(info->PoppedQueueEntry.ConditionId, floor);

    public static bool QueuedMatches(ContentsFinderQueueInfo* info, PtEntryText text, int floor)
    {
        Span<ContentsFinderQueueInfo.QueueEntry> entries = info->QueuedEntries;
        for (int i = 0; i < entries.Length; i++)
        {
            ContentsFinderQueueInfo.QueueEntry entry = entries[i];
            if (entry.ContentType == ContentsId.ContentsType.Regular
                && text.MatchesDuty(entry.ConditionId, floor))
                return true;
        }
        return false;
    }
}
