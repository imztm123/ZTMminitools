using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Group;

namespace DeepDungeon.Fsd.Dalamud;

internal static unsafe class LayoutCompat
{
    public static bool IsActive(ILayoutInstance* instance) => instance != null && instance->IsActive;
    public static byte PlayingTimelineIndex(SharedGroupLayoutInstance* group)
        => group == null ? (byte)0 : group->PlayingTimelineIndex;
}
