using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

namespace DeepDungeon.Fsd.Dalamud;

public static class ItemInfoCompat
{
    public static void SetUsable(ref InstanceContentDeepDungeon.DeepDungeonItemInfo item, bool value)
        => item.IsUsable = value;

    public static void SetActive(ref InstanceContentDeepDungeon.DeepDungeonItemInfo item, bool value)
        => item.IsActive = value;
}
