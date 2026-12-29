using FFXIVClientStructs.FFXIV.Client.Game.Network;
using FFXIVClientStructs.FFXIV.Client.Network;

namespace DeepDungeon.Fsd.Dalamud;

internal unsafe delegate void ActorCastPacketHandler(uint entityId, ActorCastPacket* packet);

internal static unsafe class ActorCastPacketCompat
{
    public static nint TryGetAddress() => (nint)PacketDispatcher.MemberFunctionPointers.HandleActorCastPacket;
}
