using FFXIVClientStructs.FFXIV.Client.Game.Object;

namespace DeepDungeon.Fsd.Dalamud;

internal static unsafe class ObjectLayoutCompat
{
    public static byte Visibility(GameObject* obj) => obj == null ? (byte)0 : obj->Visibility;
    public static ushort SharedTimelineState(EventObject* obj) => obj == null ? (ushort)0 : obj->SharedTimelineState;
    public static uint Arg(EventObject* obj) => obj == null ? 0u : obj->Arg;
    public static byte Flags(EventObject* obj) => obj == null ? (byte)0 : obj->Flags;
}
