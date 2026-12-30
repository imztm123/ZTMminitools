// API13 fallbacks for packet structs that only appear in API15 FCS metadata.
// Only the fields read by DDH are modelled. Layouts are from the API15 FCS
// definitions; they must be confirmed against the TW binary (see report).
#nullable enable
using System;
using System.Runtime.InteropServices;
using OmenTools.Interop.Game.Models;

namespace FFXIVClientStructs.FFXIV.Client.Game.Network
{
    [StructLayout(LayoutKind.Explicit, Size = 32)]
    public unsafe struct ActorCastPacket
    {
        [FieldOffset(0)] public ushort SpellId;
        [FieldOffset(2)] public byte ActionType;
        [FieldOffset(3)] public byte OmenDelay;
        [FieldOffset(4)] public uint ActionId;
        [FieldOffset(8)] public float CastTime;
        [FieldOffset(12)] public uint TargetEntityId;
        [FieldOffset(16)] public ushort RotationInt;
        [FieldOffset(18)] public bool Interruptible;
        [FieldOffset(20)] public uint BallistaEntityId;
        [FieldOffset(24)] private ushort _position0;
        [FieldOffset(26)] private ushort _position1;
        [FieldOffset(28)] private ushort _position2;

        public Span<ushort> PositionInt => MemoryMarshal.CreateSpan(ref _position0, 3);
    }

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    public struct MapEffectPacket
    {
        [FieldOffset(0)] public uint EventId;
        [FieldOffset(4)] public ushort State;
        [FieldOffset(6)] public ushort TimelineIndex;
        [FieldOffset(8)] public byte Index;
    }
}

namespace DeepDungeon.Fsd.Dalamud
{
    using FFXIVClientStructs.FFXIV.Client.Game.Network;

    internal unsafe delegate void ActorCastPacketHandler(uint entityId, ActorCastPacket* packet);

    internal static unsafe class ActorCastPacketCompat
    {
        // 7.3-confirmed signature from BossMod Reborn 7.3.8.4
        // (WorldStateGameSync.cs, ProcessPacketActorCast). API15 FCS exposes the
        // same prologue with a shorter tail; keep the longer 7.3 pattern first.
        private const string HandlerSignature = "40 53 57 48 81 EC ?? ?? ?? ?? 48 8B FA 8B D1";

        public static string? LastError { get; private set; }

        public static nint TryGetAddress()
        {
            try
            {
                nint address = new CompSig(HandlerSignature).ScanText();
                if (address == nint.Zero)
                {
                    LastError = "signature not found";
                    try { Service.Log?.Warning("[DDH TW][Packet] ActorCast handler signature not found; cast location capture disabled."); } catch { }
                    return nint.Zero;
                }
                LastError = null;
                return address;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                try { Service.Log?.Warning("[DDH TW][Packet] ActorCast handler scan failed: " + ex.Message); } catch { }
                return nint.Zero;
            }
        }
    }
}
