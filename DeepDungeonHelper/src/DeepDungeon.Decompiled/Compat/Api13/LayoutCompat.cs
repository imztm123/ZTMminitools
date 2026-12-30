using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Group;

namespace DeepDungeon.Fsd.Dalamud;

internal static unsafe class LayoutCompat
{
    // API15 ILayoutInstance.IsActive = Flags3 bit 4; API13 exposes Flags3 at +43
    // but not the convenience property. PlayingTimelineIndex is at API15 +365.
    public static bool IsActive(ILayoutInstance* instance) => instance != null && (instance->Flags3 & 0x10) != 0;
    public static byte PlayingTimelineIndex(SharedGroupLayoutInstance* group)
        => group == null ? (byte)0 : *((byte*)group + 365);
}
