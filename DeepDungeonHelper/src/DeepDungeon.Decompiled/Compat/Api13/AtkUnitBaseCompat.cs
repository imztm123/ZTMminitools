using FFXIVClientStructs.FFXIV.Component.GUI;

namespace DeepDungeon.Fsd.Dalamud;

internal static unsafe class AtkUnitBaseCompat
{
    public static ushort BlockedParentId(AtkUnitBase* addon) => addon == null ? (ushort)0 : addon->ContextMenuParentId;
}
