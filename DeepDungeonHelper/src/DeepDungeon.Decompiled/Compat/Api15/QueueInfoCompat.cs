using System;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

internal static unsafe class QueueInfoCompat
{
    public static bool PoppedMatches(ContentsFinderQueueInfo* info, PtEntryText text, int floor)
        => info->PoppedQueueEntry.ContentType == ContentsType.Regular
           && text.MatchesDuty(info->PoppedQueueEntry.Id, floor);

    public static bool QueuedMatches(ContentsFinderQueueInfo* info, PtEntryText text, int floor)
    {
        Span<ContentsId> entries = info->QueuedEntries;
        for (int i = 0; i < entries.Length; i++)
        {
            ContentsId entry = entries[i];
            if (entry.ContentType == ContentsType.Regular
                && text.MatchesDuty(entry.Id, floor))
                return true;
        }
        return false;
    }
}
