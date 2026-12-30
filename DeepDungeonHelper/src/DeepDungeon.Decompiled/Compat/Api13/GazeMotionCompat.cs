namespace DeepDungeon.Fsd.Dalamud;

// The API 13 host has no typed owner link to validate the movement container.
// Only use AutoFaceTargetPosition and the standard SetRotation fallback on TW.
internal static class GazeMotionCompat
{
    internal static bool Available => false;
    internal static float? Read(nint address) => null;
    internal static bool Correct(nint address, float observed, float heading) => false;
}
