// TW-API13 compatibility layer.
// This is a deliberately small, self-maintained subset of the OmenTools surface used by DDH.
// It is compiled only for the TW region; CN/Global keep using the pinned OmenTools package.
// Upstream references (mechanism / scanning logic):
// - OmenTools API13-era source: KanameMadoka520/OmenTools @ 4b2af07 (last API13 opcode table before 7.4)
//   UpstreamOpcode was not a static table: CompSig.ScanText() -> Marshal.ReadInt32(addr + offset).
// - Chat sending uses the standard FFXIVClientStructs UIModule.ProcessChatBoxEntry member function.
#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Dalamud.Hooking;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using FFXIVClientStructs.Expansion.FFXIV.Client.Game;
using OmenTools.Interop.Game.Models;
using DeepDungeon.Fsd.Dalamud;

namespace OmenTools
{
    // Only used as type markers by DDH's DServiceInitOptions.Disable<T>() calls.
    public sealed class ItemSourceManager { }
    public sealed class LogMessageManager { }
    public sealed class TargetManager { }
    public sealed class UseActionManager { }

    public sealed class DServiceInitOptions
    {
        public DServiceInitOptions Disable<T>() => this;
    }

    /// <summary>TW-only minimal service façade replacing the OmenTools DService infrastructure.</summary>
    public static class DService
    {
        private static readonly InstanceState State = new();
        private static bool _initialized;

        public static bool IsInitialized => _initialized;
        public static InstanceState Instance() => State;

        public static void Init(IDalamudPluginInterface pluginInterface, Func<DServiceInitOptions>? options = null)
        {
            _ = pluginInterface ?? throw new ArgumentNullException(nameof(pluginInterface));
            _ = options?.Invoke();
            _initialized = true;
        }

        public static void Uninit()
        {
            _initialized = false;
        }

        public sealed class InstanceState
        {
            public IGameConfig GameConfig => Service.GameConfig;
            public ICondition Condition => Service.Condition;
            public ISigScanner SigScanner => Service.Scanner;
            public IObjectTable ObjectTable => Service.GameObjects;
            public HookService Hook { get; } = new();
            public IDalamudPluginInterface PI => Service.PluginInterface;
        }

        public sealed class HookService
        {
            public Hook<T> HookFromMemberFunction<T>(Type memberFunctions, string name, T detour)
                where T : Delegate
            {
                PropertyInfo property = memberFunctions.GetProperty(name, BindingFlags.Public | BindingFlags.Static)
                    ?? throw new MissingMemberException(memberFunctions.FullName, name);
                object? value = property.GetValue(null);
                nint address = value switch
                {
                    nint p => p,
                    Delegate d => Marshal.GetFunctionPointerForDelegate(d),
                    _ => throw new MissingMemberException(memberFunctions.FullName, name),
                };
                if (address == nint.Zero)
                    throw new InvalidOperationException($"{memberFunctions.Name}.{name} has no native address.");
                return Service.GameInteropProvider.HookFromAddress(address, detour);
            }
        }
    }
}

namespace OmenTools.OmenService.Abstractions
{
    public abstract class OmenServiceBase<T> where T : new()
    {
        private static readonly T Value = new();
        public static T Instance() => Value;
    }
}

namespace OmenTools.OmenService
{
    public sealed class ChatManager
    {
        /// <summary>
        /// API13 uses the standard FFXIVClientStructs UIModule.ProcessChatBoxEntry
        /// (member-function pointer resolved from the client binary), not a handwritten signature.
        /// </summary>
        public unsafe void SendMessage(string message, bool saveToHistory = false)
        {
            if (string.IsNullOrEmpty(message))
                return;
            UIModule* module = UIModule.Instance();
            if (module == null)
                throw new InvalidOperationException("UIModule is unavailable.");
            byte[] bytes = Encoding.UTF8.GetBytes(message + "\0");
            Utf8String* text = Utf8String.FromSequence(bytes);
            if (text == null)
                throw new InvalidOperationException("Could not allocate chat command buffer.");
            try
            {
                module->ProcessChatBoxEntry(text, (nint)text, saveToHistory);
            }
            finally
            {
                text->Dtor(true);
            }
        }
    }

    public static class InstancesManager
    {
        public static unsafe string CurrentVersion
        {
            get
            {
                try
                {
                    return Framework.Instance()->GameVersionString.ToString();
                }
                catch
                {
                    return "unknown";
                }
            }
        }
    }
}

namespace OmenTools.Interop.Game.Models
{
    public sealed class CompSig
    {
        public string Signature { get; }
        public CompSig(string signature) => Signature = signature.Trim();

        public nint ScanText()
        {
            if (Service.Scanner == null)
                throw new InvalidOperationException("SigScanner is unavailable.");
            return Service.Scanner.ScanText(Signature);
        }

        public T GetDelegate<T>() where T : Delegate
        {
            nint address = ScanText();
            if (address == nint.Zero)
                throw new InvalidOperationException("Signature not found: " + Signature);
            return Marshal.GetDelegateForFunctionPointer<T>(address);
        }

        public Hook<T> GetHook<T>(T detour) where T : Delegate
        {
            nint address = ScanText();
            if (address == nint.Zero)
                throw new InvalidOperationException("Signature not found: " + Signature);
            return Service.GameInteropProvider.HookFromAddress(address, detour);
        }
    }

    public unsafe class AtkValueArray : IDisposable
    {
        public AtkValueArray(params object[] values)
        {
            Length = values.Length;
            Address = Marshal.AllocHGlobal(Length * sizeof(AtkValue));
            Pointer = (AtkValue*)Address;
            new Span<AtkValue>(Pointer, Length).Clear();
            try
            {
                for (int i = 0; i < Length; i++) Encode(i, values[i]);
            }
            catch { Dispose(); throw; }
        }

        public nint Address { get; }
        public AtkValue* Pointer { get; }
        public int Length { get; }
        public static implicit operator AtkValue*(AtkValueArray array) => array.Pointer;

        private bool _disposed;
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            for (int i = 0; i < Length; i++)
            {
                if (Pointer[i].Type == FFXIVClientStructs.FFXIV.Component.GUI.ValueType.String)
                    Marshal.FreeHGlobal((nint)Pointer[i].String.Value);
            }
            Marshal.FreeHGlobal(Address);
        }

        private void Encode(int index, object value)
        {
            switch (value)
            {
                case uint u:
                    Pointer[index] = new AtkValue { Type = FFXIVClientStructs.FFXIV.Component.GUI.ValueType.UInt, UInt = u };
                    break;
                case int i:
                    Pointer[index] = new AtkValue { Type = FFXIVClientStructs.FFXIV.Component.GUI.ValueType.Int, Int = i };
                    break;
                case float f:
                    Pointer[index] = new AtkValue { Type = FFXIVClientStructs.FFXIV.Component.GUI.ValueType.Float, Float = f };
                    break;
                case bool b:
                    Pointer[index] = new AtkValue { Type = FFXIVClientStructs.FFXIV.Component.GUI.ValueType.Bool, Byte = Convert.ToByte(b) };
                    break;
                case string s:
                    byte[] bytes = Encoding.UTF8.GetBytes(s + "\0");
                    nint allocated = Marshal.AllocHGlobal(bytes.Length);
                    Marshal.Copy(bytes, 0, allocated, bytes.Length);
                    Pointer[index] = new AtkValue { Type = FFXIVClientStructs.FFXIV.Component.GUI.ValueType.String, String = (byte*)allocated };
                    break;
                case AtkValue v when v.Type != FFXIVClientStructs.FFXIV.Component.GUI.ValueType.String:
                    Pointer[index] = v;
                    break;
                default:
                    throw new ArgumentException($"Unable to convert {value?.GetType()} to AtkValue.");
            }
        }
    }
}

namespace OmenTools.Interop.Game.Helpers
{
    public static class AddonHelper
    {
        public static unsafe bool TryGetByName<T>(string name, out T* addon) where T : unmanaged
        {
            addon = Service.GameGui.GetAddonByName<T>(name);
            return addon != null;
        }
    }
}

namespace OmenTools.Extensions
{
    public static unsafe class AtkUnitBaseExtension
    {
        extension(scoped ref AtkUnitBase addon)
        {
            public bool IsAddonAndNodesReady()
            {
                fixed (AtkUnitBase* p = &addon)
                    return p != null && p->IsVisible && p->IsFullyLoaded();
            }
        }
    }

    public static unsafe class AgentExtension
    {
        public static bool SendEvent(this AgentId agentId, ulong eventKind, params object[] eventParams)
        {
            var module = AgentModule.Instance();
            if (module == null) return false;
            var agent = module->GetAgentByInternalId(agentId);
            if (agent == null) return false;
            AtkValue result = default;
            using AtkValueArray values = new(eventParams);
            agent->ReceiveEvent(&result, values.Pointer, (uint)eventParams.Length, eventKind);
            return true;
        }
    }

    public static unsafe class AtkComponentExtension
    {
        extension(scoped ref AtkComponentButton target)
        {
            public void Click()
            {
                fixed (AtkComponentButton* button = &target)
                {
                    if (button == null) return;
                    AtkComponentNode* ownerNode = button->OwnerNode;
                    if (ownerNode == null) return;
                    AtkEvent* evt = ownerNode->AtkResNode.AtkEventManager.Event;
                    if (evt == null) return;
                    var owner = GetOwnerAddon((AtkResNode*)ownerNode);
                    if (owner != null) owner->ReceiveEvent(evt->State.EventType, (int)evt->Param, evt);
                }
            }
        }

        private static AtkUnitBase* GetOwnerAddon(AtkResNode* node)
            => node == null ? null : RaptureAtkUnitManager.Instance()->GetAddonByNode(node);
    }

    public static class Utf8StringExtension
    {
        public static string ExtractText(this FFXIVClientStructs.FFXIV.Client.System.String.Utf8String value)
            => value.ToString();
    }
}

namespace OmenTools.Info.Models
{
    public readonly struct Angle(float radians)
    {
        public float Rad { get; init; } = radians;
        public float Deg => Rad * (180f / MathF.PI);

        public static Angle FromDirection(Vector2 dir) => new(MathF.Atan2(dir.X, dir.Y));
        public static Angle FromDirectionXZ(Vector3 dir) => new(MathF.Atan2(dir.X, dir.Z));

        public static unsafe bool TryGetDirectionToDestination(Vector3 desiredPosition, bool allowVertical,
            out (Angle H, Angle V) direction, float precision = 0.1f)
        {
            direction = default;
            IPlayerCharacter? localPlayer = Service.LocalPlayer;
            if (localPlayer == null)
                return false;
            Vector3 dist = desiredPosition - localPlayer.Position;
            if (dist.LengthSquared() <= precision * precision)
                return false;
            Angle dirH = FromDirectionXZ(dist);
            Angle dirV = allowVertical ? FromDirection(new Vector2(dist.Y, new Vector2(dist.X, dist.Z).Length())) : default;
            bool legacyMove = DService.Instance().GameConfig.UiControl.TryGetUInt("MoveMode", out uint mode) && mode == 1;
            Angle refDir = legacyMove
                ? new Angle(((CameraExtra*)CameraManager.Instance()->GetActiveCamera())->DirH + MathF.PI)
                : new Angle(localPlayer.Rotation);
            direction = (dirH - refDir, dirV);
            return true;
        }

        public Vector2 ToDirection() => new(MathF.Sin(Rad), MathF.Cos(Rad));
        public static Angle operator +(Angle a, Angle b) => new(a.Rad + b.Rad);
        public static Angle operator -(Angle a, Angle b) => new(a.Rad - b.Rad);
        public override string ToString() => Deg.ToString("f0");
        public override bool Equals(object? obj) => obj is Angle a && Rad == a.Rad;
        public override int GetHashCode() => Rad.GetHashCode();
        public static bool operator ==(Angle a, Angle b) => a.Rad == b.Rad;
        public static bool operator !=(Angle a, Angle b) => a.Rad != b.Rad;
    }
}

namespace OmenTools.Info.Game.Packets.Upstream
{
    /// <summary>
    /// API13/7.3 opcode resolution. Upstream OmenTools does not use a static opcode table:
    /// it resolves each instruction with CompSig.ScanText() and reads an int32 at a fixed
    /// displacement. The two 7.3 signatures below are from the last API13-era table
    /// (KanameMadoka520/OmenTools, commit 4b2af07, immediately before the 7.4 signature update).
    /// Both the CN and Global candidates are tried because the client build is not known at compile time.
    /// </summary>
    public static class UpstreamOpcode
    {
        private const string PositionUpdateCn = "C7 44 24 ?? ?? ?? ?? ?? F7 D9";
        private const string PositionUpdateGlobal = "C7 44 24 ?? ?? ?? ?? ?? 44 8B CB 48 C7 44 24";
        private const string PositionUpdateInstance = "C7 44 24 ?? ?? ?? ?? ?? 48 8D 54 24 ?? 48 C7 44 24 ?? ?? ?? ?? ?? 0F 11 44 24";
        private const int Displacement = 0x4;

        public static int PositionUpdateOpcode { get; private set; }
        public static int PositionUpdateInstanceOpcode { get; private set; }
        public static string ResolutionSource { get; private set; } = "unresolved";
        public static string ResolutionDetail { get; private set; } = "";

        static UpstreamOpcode()
        {
            try
            {
                string? posEnv = Environment.GetEnvironmentVariable("DDH_TW_OPCODE_POSITION_UPDATE");
                string? instEnv = Environment.GetEnvironmentVariable("DDH_TW_OPCODE_POSITION_UPDATE_INSTANCE");
                if (!string.IsNullOrWhiteSpace(posEnv) || !string.IsNullOrWhiteSpace(instEnv))
                {
                    if (int.TryParse(posEnv, out int posOverride) && int.TryParse(instEnv, out int instOverride)
                        && Valid(posOverride) && Valid(instOverride) && posOverride != instOverride)
                    {
                        PositionUpdateOpcode = posOverride;
                        PositionUpdateInstanceOpcode = instOverride;
                        ResolutionSource = "environment-override";
                        ResolutionDetail = $"DDH_TW_OPCODE_POSITION_UPDATE={posOverride}, DDH_TW_OPCODE_POSITION_UPDATE_INSTANCE={instOverride}";
                        Log();
                        return;
                    }
                    ResolutionDetail = "invalid/partial environment override; falling back to 7.3 signature scan";
                }

                if (!TryRead(PositionUpdateGlobal, out int globalPos))
                    TryRead(PositionUpdateCn, out globalPos);
                if (!TryRead(PositionUpdateInstance, out int instancePos))
                    instancePos = 0;

                bool ok = Valid(globalPos) && Valid(instancePos) && globalPos != instancePos;
                PositionUpdateOpcode = ok ? globalPos : 0;
                PositionUpdateInstanceOpcode = ok ? instancePos : 0;
                ResolutionSource = ok ? "7.3-signature-scan" : "unresolved";
                ResolutionDetail = $"position={globalPos}, instance={instancePos}, signatures: global={PositionUpdateGlobal}, cn={PositionUpdateCn}, instance={PositionUpdateInstance}";
                Log();
            }
            catch (Exception ex)
            {
                PositionUpdateOpcode = 0;
                PositionUpdateInstanceOpcode = 0;
                ResolutionSource = "exception";
                ResolutionDetail = ex.ToString();
                Log();
            }
        }

        private static bool Valid(int value) => value > 0 && value <= ushort.MaxValue;

        private static bool TryRead(string signature, out int value)
        {
            value = 0;
            try
            {
                nint address = new CompSig(signature).ScanText();
                if (address == nint.Zero)
                    return false;
                value = Marshal.ReadInt32(address + Displacement);
                return Valid(value);
            }
            catch
            {
                return false;
            }
        }

        private static void Log()
        {
            try
            {
                Service.Log?.Info($"[DDH][UpstreamOpcode] PositionUpdate={PositionUpdateOpcode} PositionUpdateInstance={PositionUpdateInstanceOpcode} source={ResolutionSource} detail={ResolutionDetail}");
            }
            catch
            {
                // Logging must never break opcode resolution.
            }
        }
    }

}
