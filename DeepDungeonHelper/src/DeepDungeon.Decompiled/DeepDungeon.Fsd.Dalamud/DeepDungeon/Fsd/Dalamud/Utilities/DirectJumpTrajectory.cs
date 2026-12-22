using System;
using System.Numerics;

namespace DeepDungeon.Fsd.Dalamud.Utilities;

public readonly record struct DirectJumpTrajectory(float VerticalSpeed, float Gravity, float RequestDelay)
{
	public static DirectJumpTrajectory Observed => new DirectJumpTrajectory(10.495f, 30.461f, 0.0992f);

	public float MaximumRise => VerticalSpeed * VerticalSpeed / (2f * Gravity);

	public float ApexTime => RequestDelay + VerticalSpeed / Gravity;

	public float Height(float requestTime)
	{
		float num = Math.Max(0f, requestTime - RequestDelay);
		return VerticalSpeed * num - 0.5f * Gravity * num * num;
	}

	public float LandingTime(float rise)
	{
		float num = VerticalSpeed * VerticalSpeed - 2f * Gravity * rise;
		if (!(num >= 0f))
		{
			return float.NaN;
		}
		return RequestDelay + (VerticalSpeed + MathF.Sqrt(num)) / Gravity;
	}

	public Vector3 Position(Vector3 origin, Vector2 velocity, float time)
	{
		return origin + new Vector3(velocity.X * time, Height(time), velocity.Y * time);
	}
}
