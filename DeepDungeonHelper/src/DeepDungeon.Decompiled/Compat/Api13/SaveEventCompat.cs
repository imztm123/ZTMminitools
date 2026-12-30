using System.Collections.Generic;
using DeepDungeon.Fsd.Core;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using OmenTools.Extensions;

namespace DeepDungeon.Fsd.Dalamud.GameState;

internal static class SaveEventCompat
{
    internal static bool Strict => true;
    internal static bool Read(uint area,bool? delete,out IReadOnlyList<SaveSlotSnapshot> slots,out string error) =>
        TwSlotReader.Read(area,delete,out slots,out error);
    internal static bool ReadConfirmation(uint area,int slot,out IReadOnlyList<SaveSlotSnapshot> rows) =>
        TwSlotReader.Read(area,true,out rows,out _,slot);
    internal static void ResetRead() { TwSlotReader.Stable.Reset(); }

    internal static unsafe bool Submit(int index, int mode)
    {
        return AgentId.DeepDungeonSaveData.SendEvent(0uL, index, mode);
    }
}
