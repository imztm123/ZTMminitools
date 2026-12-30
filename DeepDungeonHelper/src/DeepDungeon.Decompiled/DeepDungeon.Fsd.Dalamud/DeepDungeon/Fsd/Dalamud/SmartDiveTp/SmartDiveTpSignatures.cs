using System;
using System.Runtime.InteropServices;

namespace DeepDungeon.SmartDiveTp
{
    /// <summary>
    /// Signatures extracted from XTP 7.0.0.29 Teleport.Protected.dll.
    /// They are client/version sensitive; verify on DDH CN/Global/TW before enabling.
    /// </summary>
    public static class SmartDiveTpSignatures
    {
        public const string DiveStart =
            "C7 44 24 ?? ?? ?? ?? ?? 48 C7 44 24 ?? ?? ?? ?? ?? E8 ?? ?? ?? ?? B0";

        public const string DiveEnd =
            "C7 44 24 ?? ?? ?? ?? ?? 48 C7 44 24 ?? 30 00 00 00 89 6C 24 ?? 89 74 24 ?? 89 7C 24 ?? 89 44 24 ?? E8";

        /// <summary>XTP ScanFlyDivePointer signature; resolves the fly/dive coordinate struct pointer.</summary>
        public const string FlyDive =
            "4C 8D 35 ?? ?? ?? ?? 48 8B 09 48 8B F2 BF 01 00 00 00";

        /// <summary>XTP reads the opcode as int32 at the signature match address + 4.</summary>
        public static int ReadOpcode(IntPtr signatureMatchAddress)
        {
            if (signatureMatchAddress == IntPtr.Zero)
            {
                return 0;
            }

            return Marshal.ReadInt32(signatureMatchAddress, 4);
        }

        /// <summary>
        /// XTP ScanFlyDivePointer math:
        /// (match + 7) + int32(match + 3) + 21792 + 336.
        /// </summary>
        public static IntPtr ResolveFlyDivePointer(IntPtr signatureMatchAddress)
        {
            if (signatureMatchAddress == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }

            long match = signatureMatchAddress.ToInt64();
            long displacement = Marshal.ReadInt32(signatureMatchAddress, 3);
            return new IntPtr(match + 7 + displacement + 21792 + 336);
        }
    }
}
