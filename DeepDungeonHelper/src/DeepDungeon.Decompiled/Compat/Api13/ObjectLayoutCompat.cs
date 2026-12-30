using FFXIVClientStructs.FFXIV.Client.Game.Object;

namespace DeepDungeon.Fsd.Dalamud;

internal static unsafe class ObjectLayoutCompat
{
    // API15 fields absent from API13 FCS metadata. Raw fallbacks are from the
    // API15 layout and are pending TW-client verification.
    public static byte Visibility(GameObject* obj) => obj == null ? (byte)0 : *((byte*)obj + 151);
    public static ushort SharedTimelineState(EventObject* obj) => obj == null ? (ushort)0 : *((ushort*)((byte*)obj + 434));
    public static uint Arg(EventObject* obj) => obj == null ? 0u : *((uint*)((byte*)obj + 436));
    public static byte Flags(EventObject* obj) => obj == null ? (byte)0 : *((byte*)obj + 440);
}
