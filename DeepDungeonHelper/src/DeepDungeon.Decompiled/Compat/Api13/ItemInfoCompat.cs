using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

namespace DeepDungeon.Fsd.Dalamud;

public static class ItemInfoCompat
{
    // API13 models these as read-only bits of Flags; API15 exposes settable properties.
    public static void SetUsable(ref InstanceContentDeepDungeon.DeepDungeonItemInfo item, bool value)
        => item.Flags = (byte)(value ? (item.Flags | 1) : (item.Flags & ~1));

    public static void SetActive(ref InstanceContentDeepDungeon.DeepDungeonItemInfo item, bool value)
        => item.Flags = (byte)(value ? (item.Flags | 2) : (item.Flags & ~2));
}
