// TW-API13 compatibility layer for the small part of FFXIVClientStructs.Expansion
// used by DirectMovement.
//
// SOURCE TRACE / CAVEAT:
// Public upstream history for FFXIVClientStructs.Expansion starts at e56dd5b (2026-10-11,
// API15). There is no public 7.3/API13 tag or commit for this repository. The earliest
// available layout was used as the base (field offsets below are unchanged from e56dd5b
// to current main), NOT an unverified re-interpretation of API15. The MoveController layout
// and Character+0x1F0 link come from AtmoOmen/FFXIVClientStructs commit 58644ed (2026-06-06,
// "Add MoveController"); that type did not exist in the 7.3 standard FCS snapshot.
// These are therefore the strongest available historical anchors, but still require
// real TW-client address/offset validation.
#nullable enable
using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Dalamud.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using DeepDungeon.Fsd.Dalamud;

namespace FFXIVClientStructs.Expansion
{
    public static class ExpansionInterop
    {
        internal static bool Initialized { get; private set; }

        /// <summary>
        /// Minimal replacement for the generated initializer. All signatures are resolved lazily
        /// so an unresolved address disables only its consumer instead of crashing startup.
        /// </summary>
        public static unsafe void Initialize(nint searchBase)
        {
            Initialized = true;
            var instance = FFXIVClientStructs.Expansion.FFXIV.Client.Game.Control.PlayerMoveControllerWalk.Instance();
            Service.Log?.Info($"[DDH TW][Expansion] Initialize searchBase=0x{searchBase:X} PlayerMoveControllerWalk=0x{(nint)instance:X} ({(instance != null ? "resolved" : "unresolved; DirectMovement native motion will degrade")})");
        }

        public static unsafe void Uninitialize()
        {
            Initialized = false;
            FFXIVClientStructs.Expansion.FFXIV.Client.Game.Control.PlayerMoveControllerWalk.Reset();
        }
    }
}

namespace FFXIVClientStructs.Expansion.FFXIV.Client.Game
{
    // Layout: FFXIVClientStructs.Expansion @ e56dd5b, Native/CameraExtra.cs.
    // Size 0x2B0 and DirH=0x140 are cross-checked against vnavmesh v0.5.2.2
    // (Movement/OverrideCamera.cs CameraEx) and BossMod 7.3.8.4 CameraX (size; its
    // commented-out debug DirH=0x130 is stale, so vnavmesh is the active reference).
    [StructLayout(LayoutKind.Explicit, Size = 0x2B0)]
    public struct CameraExtra
    {
        [FieldOffset(320)] public float DirH;
        [FieldOffset(324)] public float DirV;
        [FieldOffset(328)] public float InputDeltaHAdjusted;
        [FieldOffset(332)] public float InputDeltaVAdjusted;
        [FieldOffset(336)] public float InputDeltaH;
        [FieldOffset(340)] public float InputDeltaV;
        [FieldOffset(344)] public float DirVMin;
        [FieldOffset(348)] public float DirVMax;
    }
}

namespace FFXIVClientStructs.Expansion.FFXIV.Client.Game.Control
{
    // Layout: FFXIVClientStructs.Expansion @ e56dd5b, Native/PlayerController/PlayerMoveControllerWalk.cs.
    [StructLayout(LayoutKind.Explicit, Size = 320)]
    public unsafe partial struct PlayerMoveControllerWalk
    {
        [FieldOffset(16)] public Vector3 MovementDirection;
        [FieldOffset(32)] public PlayerController* Parent;
        [FieldOffset(56)] public float SpeedMultiplier;
        [FieldOffset(60)] public bool IsAutoRunForward;
        [FieldOffset(61)] public bool IsAutoRunStrafe;
        [FieldOffset(62)] public bool IsCameraRelativeMode;
        [FieldOffset(64)] public bool IsJumping;
        [FieldOffset(68)] public float CurrentSpeed;
        [FieldOffset(88)] public float BaseMovementSpeed;
        [FieldOffset(136)] public bool IsMovementInput;
        [FieldOffset(144)] public float MovementDirRelToCharacterFacing;
        [FieldOffset(148)] public byte IsForced;
        [FieldOffset(160)] public Vector3 MovementDirectionWorld;
        [FieldOffset(176)] public float RotationDirection;

        private static nint _instance;
        private static nint _targetSpeedAddress;
        private static bool _targetSpeedResolved;
        private static bool _loggedUnavailable;

        private const string InstanceSignature = "48 8D 0D ?? ?? ?? ?? 45 0F 28 D4";
        private const string TargetSpeedSignature = "E8 ?? ?? ?? ?? 0F 28 F0 E9 ?? ?? ?? ?? 8B 81";

        private static long _retryAt;
        internal static string MotionState { get; private set; } = "pending";
        internal static string SpeedState { get; private set; } = "pending";

        // The scanner returns addresses in the original image even when scanning a copy.
        private static bool InSection(nint address, long offset, int size, int length)
        {
            long delta = address.ToInt64() - Service.Scanner.Module.BaseAddress.ToInt64() - offset;
            return delta >= 0 && length > 0 && delta <= (long)size - length;
        }

        public static PlayerMoveControllerWalk* Instance()
        {
            if (_instance == 0 && Environment.TickCount64 < _retryAt) return null;
            try
            {
                var scan = Service.Scanner;
                if (_instance == 0)
                {
                    _retryAt = Environment.TickCount64 + 5000;
                    // API 13 starts instruction decoding at offset, not at disp32.
                    nint p = scan.GetStaticAddressFromSig(InstanceSignature, 0);
                    if (p == 0 || (p & 7) != 0 || !InSection(p - 16, scan.DataSectionOffset, scan.DataSectionSize, sizeof(PlayerController)))
                        throw new InvalidOperationException("walk candidate outside data section or misaligned");
                    _instance = p;
                }
                var walk = (PlayerMoveControllerWalk*)_instance;
                // Verify the embedded walk controller belongs to its parent before every write.
                if ((nint)walk->Parent != _instance - 16 || !float.IsFinite(walk->BaseMovementSpeed)
                    || !float.IsFinite(walk->CurrentSpeed) || !float.IsFinite(walk->RotationDirection))
                {
                    MotionState = "blocked: parent/layout not confirmed";
                    WarnOnce(MotionState);
                    return null;
                }
                if (MotionState != "parent matched")
                {
                    MotionState = "parent matched";
                    Service.Log?.Info($"[DDH TW] walk parent matched, baseSpeed={walk->BaseMovementSpeed}, speed={walk->CurrentSpeed}");
                }
                return walk;
            }
            catch (Exception ex)
            {
                _instance = 0;
                MotionState = "unavailable: " + ex.Message;
                WarnOnce(MotionState);
                return null;
            }
        }

        public static nint GetTargetSpeedAddressForDiagnostics()
        {
            if (_targetSpeedResolved) return _targetSpeedAddress;
            _targetSpeedResolved = true;
            try
            {
                var scan = Service.Scanner;
                // ScanText already resolves a leading E8/E9 in Dalamud 13.
                nint p = scan.ScanText(TargetSpeedSignature);
                if (p == 0 || !InSection(p, scan.TextSectionOffset, scan.TextSectionSize, 1))
                    throw new InvalidOperationException("speed candidate outside text section");
                _targetSpeedAddress = p;
                SpeedState = "located, not sampled";
            }
            catch (Exception ex)
            {
                SpeedState = "fallback: " + ex.Message;
                WarnOnce(SpeedState);
            }
            return _targetSpeedAddress;
        }

        public float GetTargetSpeed()
        {
            nint address = GetTargetSpeedAddressForDiagnostics();
            if (address == 0) return CurrentSpeed;
            try
            {
                float speed = ((delegate* unmanaged<PlayerMoveControllerWalk*, float>)address)((PlayerMoveControllerWalk*)Unsafe.AsPointer(ref this));
                if (!float.IsFinite(speed)) throw new InvalidOperationException("non-finite target speed");
                if (SpeedState != "sampled")
                {
                    SpeedState = "sampled";
                    Service.Log?.Info($"[DDH TW] target speed sample={speed}");
                }
                return speed;
            }
            catch (Exception ex)
            {
                SpeedState = "fallback: " + ex.Message;
                _targetSpeedAddress = 0;
                WarnOnce(SpeedState);
                return CurrentSpeed;
            }
        }

        internal static void Reset()
        {
            _instance = nint.Zero;
            _targetSpeedAddress = nint.Zero;
            _targetSpeedResolved = false;
            _retryAt = 0;
            MotionState = SpeedState = "pending";
            _loggedUnavailable = false;
        }

        private static void WarnOnce(string message)
        {
            if (_loggedUnavailable) return;
            _loggedUnavailable = true;
            try { Service.Log?.Warning("[DDH TW][Expansion] " + message); } catch { }
        }
    }

    // Only the fields DDH reads are declared. Layout: FFXIVClientStructs.Expansion @ e56dd5b.
    [StructLayout(LayoutKind.Explicit, Size = 1424)]
    public unsafe partial struct PlayerController
    {
        [FieldOffset(804)] public float VerticalVelocity;
    }
}

namespace FFXIVClientStructs.FFXIV.Client.Game.Control.MoveControl
{
    // Layout: AtmoOmen/FFXIVClientStructs commit 58644ed ("Add MoveController").
    // Character.MoveController is at Character+0x1F0 in that same commit.
    [StructLayout(LayoutKind.Explicit, Size = 0x440)]
    public unsafe struct MoveController
    {
        [FieldOffset(0x3E0)] public BattleChara* OwnerObject;
    }
}

namespace DeepDungeon.Fsd.Dalamud
{
    internal static unsafe class NativeMoveControlCompat
    {
        // Character.MoveController offset as added in AtmoOmen/FFXIVClientStructs 58644ed.
        // The 7.3 FCS snapshot did not expose this member, so this is an unverified 7.3 link.
        private const int MoveControllerOffset = 0x1F0;

        public static FFXIVClientStructs.FFXIV.Client.Game.Control.MoveControl.MoveController* Get(
            FFXIVClientStructs.FFXIV.Client.Game.Character.Character* character)
            => character == null ? null : (FFXIVClientStructs.FFXIV.Client.Game.Control.MoveControl.MoveController*)((byte*)character + MoveControllerOffset);
    }
}
