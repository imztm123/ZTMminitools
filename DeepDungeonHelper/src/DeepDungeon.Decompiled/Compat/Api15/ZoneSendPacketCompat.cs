using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Application.Network;
using OmenTools;
using OmenTools.Extensions;

namespace DeepDungeon.Fsd.Dalamud;

public unsafe delegate bool ZoneSendPacketDelegate(ZoneClient* client, nint packet, uint a3, uint a4, bool a5);

public static unsafe class ZoneSendPacketCompat
{
    public static Hook<ZoneSendPacketDelegate> TryHook(ZoneSendPacketDelegate detour)
        => DService.Instance().Hook.HookFromMemberFunction<ZoneSendPacketDelegate>(
            typeof(ZoneClient.MemberFunctionPointers), "SendPacket", detour);
}
