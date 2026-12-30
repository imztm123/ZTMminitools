using System;
using System.Runtime.InteropServices;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Application.Network;
using OmenTools.Interop.Game.Models;

namespace DeepDungeon.Fsd.Dalamud;

public unsafe delegate bool ZoneSendPacketDelegate(ZoneClient* client, nint packet, uint a3, uint a4, bool a5);

public static unsafe class ZoneSendPacketCompat
{
    // API15 ZoneClient.SendPacket signature. API13 FCS exposes ZoneClient as an empty struct;
    // scanning is the fallback and the result stays on the pending TW verification list.
    private const string Signature = "48 83 EC ?? 48 8B 89 ?? ?? ?? ?? 48 85 C9 74 ?? 44 89 44 24 ?? 4C 8D 44 24 ?? 44 89 4C 24 ?? 44 0F B6 4C 24 ?? ?? ?? ??";
    private static nint _address;
    private static bool _tried;
    private static string? _lastError;

    public static Hook<ZoneSendPacketDelegate> TryHook(ZoneSendPacketDelegate detour)
    {
        if (!_tried)
        {
            _tried = true;
            try { _address = new CompSig(Signature).ScanText(); if (_address == nint.Zero) _lastError = "signature not found"; }
            catch (Exception ex) { _lastError = ex.Message; try { Service.Log?.Warning("[DDH TW][ZoneClient] SendPacket scan failed: " + ex.Message); } catch { } }
        }
        if (_address == nint.Zero)
            throw new InvalidOperationException("ZoneClient.SendPacket signature is unavailable on this client build.");
        return Service.GameInteropProvider.HookFromAddress(_address, detour);
    }

    public static nint ResolveAddressForDiagnostics(out string? error)
    {
        if (!_tried)
        {
            _tried = true;
            try { _address = new CompSig(Signature).ScanText(); if (_address == nint.Zero) _lastError = "signature not found"; }
            catch (Exception ex) { _lastError = ex.Message; }
        }
        error = _address == nint.Zero ? (_lastError ?? "signature not found") : null;
        return _address;
    }

    public static bool TrySend(nint zoneClient, byte[] packet, out string? error)
    {
        nint address = ResolveAddressForDiagnostics(out error);
        if (address == nint.Zero)
        {
            error ??= "ZoneClient.SendPacket signature is unavailable on this client build.";
            return false;
        }

        try
        {
            var send = Marshal.GetDelegateForFunctionPointer<ZoneSendPacketDelegate>(address);
            fixed (byte* payload = packet)
            {
                bool sent = send((ZoneClient*)zoneClient, (nint)payload, 0u, 0u, false);
                if (!sent) error = "ZoneClient.SendPacket returned false";
                else error = null;
                return sent;
            }
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name + ": " + ex.Message;
            return false;
        }
    }
}
