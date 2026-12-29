using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using OmenTools.Extensions;

namespace DeepDungeon.Fsd.Dalamud.GameState;

internal static class SaveEventCompat
{
    internal static unsafe bool Submit(int index, int mode)
    {
        AgentId.DeepDungeonSaveData.SendEvent(0uL, index, mode);
        return true;
    }
}
