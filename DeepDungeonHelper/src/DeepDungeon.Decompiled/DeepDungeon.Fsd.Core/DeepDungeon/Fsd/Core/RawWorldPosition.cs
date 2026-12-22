namespace DeepDungeon.Fsd.Core;

public readonly record struct RawWorldPosition(float X, float Y, float Z)
{
	public static bool CanonicallyEquals(in RawWorldPosition left, in RawWorldPosition right)
	{
		float num = left.X - right.X;
		float num2 = left.Y - right.Y;
		float num3 = left.Z - right.Z;
		return num * num + num2 * num2 + num3 * num3 <= 0.0100002f;
	}
}
