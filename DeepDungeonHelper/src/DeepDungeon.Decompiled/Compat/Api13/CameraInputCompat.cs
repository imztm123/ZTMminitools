using System;
using OmenTools.Interop.Game.Models;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Navigation;

internal static unsafe class CameraInputCompat
{
    // API15 Camera.GetCameraInputSource; API13 does not expose it. Signature scan keeps
    // the manual-camera guard active where the 7.3 binary still matches this thunk.
    private const string Signature = "48 83 EC ?? 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 84 C0 74 ?? B8 ?? ?? ??";
    private static nint _address;
    private static bool _tried;
    private static string? _lastError;

    public static nint CurrentAddress => _address;
    public static string? LastError => _lastError;

    public static nint ResolveAddress()
    {
        if (!_tried)
        {
            _tried = true;
            try
            {
                nint address = new CompSig(Signature).ScanText();
                var scanner = Service.Scanner;
                long offset = address.ToInt64() - scanner.Module.BaseAddress.ToInt64() - scanner.TextSectionOffset;
                if (address == 0 || offset < 0 || offset >= scanner.TextSectionSize)
                    throw new InvalidOperationException("camera input function outside executable section");
                _address = address;
            }
            catch (Exception ex)
            {
                _address = nint.Zero;
                _lastError = ex.Message;
                try { Service.Log?.Warning("[DDH TW] Automatic camera suspended: " + ex.Message); } catch { }
            }
        }
        return _address;
    }

    // Unknown must surrender control to the player, just like manual input.
    public static int GetCameraInputSource()
    {
        if (ResolveAddress() == 0) return -1;
        try
        {
            return ((delegate* unmanaged<int>)_address)();
        }
        catch (Exception ex)
        {
            _address = nint.Zero;
            _lastError = ex.Message;
            Service.Log?.Warning("[DDH TW] Automatic camera suspended: " + ex.Message);
            return -1;
        }
    }
}
