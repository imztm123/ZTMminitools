using System.Collections.Generic;
using DeepDungeon.Fsd.Core;
using FFXIVClientStructs.FFXIV.Client.Enums;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

internal sealed record EntryUiObservation(EntryUiKind Kind, string Addon, nint Address, ushort AddonId, string Revision, int Choice = -1, IReadOnlyList<SaveSlotSnapshot>? Slots = null, string Detail = "", bool QueuePending = false, bool QueueMatches = false, bool ConfirmDisabled = false, ContentsFinderQueueState? QueueState = null)
{
    internal int ChosenFloor { get; init; }
}
