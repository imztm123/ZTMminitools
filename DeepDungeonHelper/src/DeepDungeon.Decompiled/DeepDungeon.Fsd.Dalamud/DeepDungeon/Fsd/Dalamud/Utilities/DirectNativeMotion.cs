using System.Numerics;

namespace DeepDungeon.Fsd.Dalamud.Utilities;

public readonly record struct DirectNativeMotion(float Speed, float TargetSpeed, float BaseSpeed, Vector3 Direction, float VerticalSpeed, bool Jumping, bool HasInput);
