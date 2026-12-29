using FFXIVClientStructs.FFXIV.Client.Game.Network;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

namespace DeepDungeon.Fsd.Dalamud;

internal static unsafe class TwRuntimeProbe
{
    public static void ObserveFrame(bool inDeepDungeon, ushort territory) { }
    public static void ObserveActorCast(uint entityId, ActorCastPacket* packet) { }
    public static void ObserveMapEffect(MapEffectPacket* packet) { }
    public static void ObserveLogMessage(NativeDeepDungeonLogMessage message) { }
}
