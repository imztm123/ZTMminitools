using System;
using System.Runtime.InteropServices;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Network;
using FFXIVClientStructs.FFXIV.Client.System.Framework;

namespace DeepDungeon.Fsd.Dalamud.Actions;

internal enum SprintPacketDispatchResult
{
	Unavailable,
	NotSent,
	Sent,
	SentWithLocalError
}

internal static class SprintPacketSender
{
	private const uint InternalPacketMarker = 159868227u;

	private unsafe delegate nint SendPacketDelegate(NetworkModuleProxy* module, byte* packet, uint a3, uint a4);

	[StructLayout(LayoutKind.Explicit, Size = 56)]
	private struct UseActionPacket
	{
		[FieldOffset(0)]
		public int Opcode;

		[FieldOffset(8)]
		public uint Length;

		[FieldOffset(32)]
		public uint ActionId;

		[FieldOffset(36)]
		public byte CastBuff;

		[FieldOffset(37)]
		public byte ActionType;

		[FieldOffset(38)]
		public ushort LastUsedActionSequence;

		[FieldOffset(40)]
		public ushort Rotation;

		[FieldOffset(42)]
		public ushort RotationNew;

		[FieldOffset(44)]
		public ushort Charge;

		[FieldOffset(46)]
		public ushort ExtraParam;

		[FieldOffset(48)]
		public ulong TargetId;
	}

	private static readonly SendPacketDelegate? SendPacket = new CompSig("E8 ?? ?? ?? ?? 48 8B D6 48 8B CF E8 ?? ?? ?? ?? 48 8B 8C 24").GetDelegate<SendPacketDelegate>();

	private static readonly int UseActionOpcode = ReadUseActionOpcode();

	public static bool IsAvailable => SendPacket != null && UseActionOpcode != 0;

	// DR's PositionUpdatePacket path uses the same NetworkModuleProxy send
	// function and internal marker as the sprint packet. Unlike IsAvailable,
	// raw packet injection must not require a resolved UseAction opcode.
	internal unsafe static bool TrySendRawUpstreamPacket(byte[] packet, out string failure)
	{
		failure = string.Empty;
		if (packet.Length == 0)
		{
			failure = "empty-packet";
			return false;
		}
		SendPacketDelegate? sendPacket = SendPacket;
		if (sendPacket == null)
		{
			failure = "network-send-signature-unavailable";
			return false;
		}
		try
		{
			Framework* framework = Framework.Instance();
			if (framework == null || framework->NetworkModuleProxy == null)
			{
				failure = "packet-network-module-unavailable";
				return false;
			}
			fixed (byte* payload = packet)
			{
				sendPacket(framework->NetworkModuleProxy, payload, 0u, InternalPacketMarker);
			}
			return true;
		}
		catch (Exception ex)
		{
			failure = ex.GetType().Name + ": " + ex.Message;
			return false;
		}
	}

    [System.Diagnostics.Conditional("DDH_TW")]
    internal static void ObserveDispatch(SprintPacketDispatchResult result,string failure,bool automatic)
    {
        string reason=string.IsNullOrEmpty(failure) ? "none" :
            failure is "use-action-packet-unavailable" or "packet-network-module-unavailable" ? failure : "exception";
        bool sent=result is SprintPacketDispatchResult.Sent or SprintPacketDispatchResult.SentWithLocalError;
        TwTrace.Emit("tw-sprint-state",new
        {
            stage="route",automatic,available=IsAvailable,signature=SendPacket!=null,opcodeResolved=UseActionOpcode!=0,
            environment=sent?"available":reason=="packet-network-module-unavailable"?"missing":"not-confirmed",
            result=result.ToString(),failure=reason,route=sent?"direct":"native-fallback"
        },"sprint-route",result.ToString()+reason);
    }

	public unsafe static SprintPacketDispatchResult SendSprintAction(IPlayerCharacter localPlayer, out string failure)
	{
		failure = string.Empty;
		if (!IsAvailable)
		{
			failure = "use-action-packet-unavailable";
			return SprintPacketDispatchResult.Unavailable;
		}
		ActionManager* manager;
		Framework* framework;
		try
		{
			manager = ActionManager.Instance();
			framework = Framework.Instance();
			if (manager == null || framework == null || framework->NetworkModuleProxy == null)
            {
                TwTrace.Emit("tw-sprint-state",new {stage="environment", manager=manager!=null, framework=framework!=null,
                    proxyPresent=framework==null || manager==null ? (bool?)null : false},"sprint-environment","unavailable");
				failure = "packet-network-module-unavailable";
				return SprintPacketDispatchResult.NotSent;
			}
		}
		catch (Exception ex)
		{
			failure = ex.GetType().Name + ": " + ex.Message;
			return SprintPacketDispatchResult.NotSent;
		}
		bool sendInvoked = false;
		try
		{
			float rotation = localPlayer.Rotation;
			UseActionPacket packet = new UseActionPacket
			{
				Opcode = UseActionOpcode,
				Length = 48u,
				ActionId = 4u,
				ActionType = (byte)ActionType.GeneralAction,
				LastUsedActionSequence = (ushort)(manager->LastUsedActionSequence + 1),
				Rotation = (ushort)Math.Clamp((rotation + (float)Math.PI) * 10430.22f, 0f, 65535f),
				TargetId = localPlayer.EntityId
			};
			packet.RotationNew = packet.Rotation;
			sendInvoked = true;
			SendPacket(framework->NetworkModuleProxy, (byte*)(&packet), 0u, InternalPacketMarker);
		}
		catch (Exception ex)
		{
			failure = ex.GetType().Name + ": " + ex.Message;
			return sendInvoked ? SprintPacketDispatchResult.SentWithLocalError : SprintPacketDispatchResult.NotSent;
		}
		try
		{
			manager->StartCooldown(ActionType.Action, 3u);
			return SprintPacketDispatchResult.Sent;
		}
		catch (Exception ex)
		{
			failure = ex.GetType().Name + ": " + ex.Message;
			return SprintPacketDispatchResult.SentWithLocalError;
		}
	}

	private static int ReadUseActionOpcode()
	{
		try
		{
			nint address = Service.Scanner.ScanText("C7 44 24 ?? ?? ?? ?? ?? 45 33 C0 48 C7 44 24 ?? ?? ?? ?? ?? 89 7C 24");
			return (address == 0) ? 0 : Marshal.ReadInt32(address + 4);
		}
		catch
		{
			return 0;
		}
	}

	private sealed class CompSig
	{
		private readonly string _signature;

		internal CompSig(string signature)
		{
			_signature = signature;
		}

		internal T? GetDelegate<T>() where T : Delegate
		{
			try
			{
				nint address = Service.Scanner.ScanText(_signature);
				return (address == 0) ? null : Marshal.GetDelegateForFunctionPointer<T>(address);
			}
			catch
			{
				return null;
			}
		}
	}
}
