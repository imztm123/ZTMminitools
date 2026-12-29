using FFXIVClientStructs.FFXIV.Client.Game;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Navigation;

internal static class CameraInputCompat
{
    public static int GetCameraInputSource() => (int)Camera.GetCameraInputSource();
}
