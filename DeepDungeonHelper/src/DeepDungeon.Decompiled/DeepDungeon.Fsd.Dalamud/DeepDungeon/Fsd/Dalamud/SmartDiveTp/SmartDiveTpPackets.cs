using System;
using System.Numerics;

namespace DeepDungeon.SmartDiveTp
{
    /// <summary>
    /// Exact packet layouts from XTP 7.0.0.29 TeleportProtected.
    /// </summary>
    public static class SmartDiveTpPackets
    {
        public const int DiveTpPacketSize = 80;
        public const int DiveStartPacketSize = 48;

        // XTP writes 48 into offset 8 of both packets (not the 80-byte packet's total length).
        public const uint PacketLengthField = 48u;
        public const byte DiveTpMarker0 = 95;
        public const byte DiveTpMarker1 = 2;

        /// <summary>
        /// Equivalent of XTP's (ushort)Clamp((rotation + PI) * 10430.22f, 0, 65535).
        /// </summary>
        public static ushort QuantizeRotation(float rotation)
        {
            float scaled = (rotation + (float)Math.PI) * 10430.22f;
            if (scaled <= 0f)
            {
                return 0;
            }

            if (scaled >= 65535f)
            {
                return 65535;
            }

            return (ushort)scaled;
        }

        /// <summary>
        /// 80-byte packet used when the player is not currently in ConditionFlag.Diving.
        /// </summary>
        public static byte[] BuildDiveTpPacket(
            int diveEndOpcode,
            Vector3 target,
            float rotation,
            bool mounted)
        {
            if (diveEndOpcode == 0)
            {
                return Array.Empty<byte>();
            }

            byte[] packet = new byte[DiveTpPacketSize];
            WriteInt32(packet, 0, diveEndOpcode);
            packet[8] = (byte)PacketLengthField;
            packet[32] = DiveTpMarker0;
            packet[33] = DiveTpMarker1;
            WriteUInt32(packet, 36, QuantizeRotation(rotation));
            WriteUInt32(packet, 40, mounted ? 1u : 0u);
            WriteSingle(packet, 52, target.X);
            WriteSingle(packet, 56, target.Y);
            WriteSingle(packet, 60, target.Z);
            return packet;
        }

        /// <summary>
        /// 48-byte packet used while ConditionFlag.Diving is active.
        /// </summary>
        public static byte[] BuildDiveStartPacket(
            int diveStartOpcode,
            Vector3 target,
            float rotation)
        {
            if (diveStartOpcode == 0)
            {
                return Array.Empty<byte>();
            }

            byte[] packet = new byte[DiveStartPacketSize];
            WriteInt32(packet, 0, diveStartOpcode);
            WriteUInt32(packet, 8, PacketLengthField);
            WriteSingle(packet, 32, rotation);
            WriteSingle(packet, 36, target.X);
            WriteSingle(packet, 40, target.Y);
            WriteSingle(packet, 44, target.Z);
            return packet;
        }

        public static byte[] SelectPacket(
            int diveStartOpcode,
            int diveEndOpcode,
            in SmartDivePlayerState player,
            Vector3 target)
        {
            return player.Diving
                ? BuildDiveStartPacket(diveStartOpcode, target, player.Rotation)
                : BuildDiveTpPacket(diveEndOpcode, target, player.Rotation, player.Mounted);
        }

        private static void WriteInt32(byte[] buffer, int offset, int value)
        {
            Buffer.BlockCopy(BitConverter.GetBytes(value), 0, buffer, offset, 4);
        }

        private static void WriteUInt32(byte[] buffer, int offset, uint value)
        {
            Buffer.BlockCopy(BitConverter.GetBytes(value), 0, buffer, offset, 4);
        }

        private static void WriteSingle(byte[] buffer, int offset, float value)
        {
            Buffer.BlockCopy(BitConverter.GetBytes(value), 0, buffer, offset, 4);
        }
    }
}
