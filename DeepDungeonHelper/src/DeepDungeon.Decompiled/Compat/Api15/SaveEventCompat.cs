using System.Collections.Generic;
using DeepDungeon.Fsd.Core;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using OmenTools.Extensions;

namespace DeepDungeon.Fsd.Dalamud.GameState;

internal static class SaveEventCompat
{
    internal static bool Strict => false;
    internal static bool Read(uint area,bool? delete,out IReadOnlyList<SaveSlotSnapshot> slots,out string error) =>
        DeepDungeonUi.TryReadDefaultSaveSlots(out slots,out error);
    internal static bool ReadConfirmation(uint area,int slot,out IReadOnlyList<SaveSlotSnapshot> rows) =>
        Read(area,true,out rows,out _);
    internal static void ResetRead() {  }

    internal static unsafe bool Submit(int index, int mode)
    {
        AgentId.DeepDungeonSaveData.SendEvent(0uL, index, mode);
        return true;
    }
}
