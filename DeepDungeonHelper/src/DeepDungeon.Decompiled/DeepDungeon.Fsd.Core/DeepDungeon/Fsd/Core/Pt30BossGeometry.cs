using System;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace DeepDungeon.Fsd.Core;

public static class Pt30BossGeometry
{
	public const float BossEngageArrivalRadius = 0.8f;

	private const float ArenaWallMargin = 0.4f;

	private const float ProbeRadius = 0.45f;

	private const float BossEngageRadius = 14.8f;

	private const float OrbitRadiusTarget = 16.5f;

	private const float OrbitRadiusMin = 15.2f;

	private const float OrbitRadiusMax = 17.8f;

	private const float OrbitLookaheadDistance = 10f;

	private const float OrbitSegmentProbeDistance = 5f;

	private const float OrbitRadialCorrectionMax = 0.45f;

	private static readonly Vector2 ArenaCenter = new Vector2(-300f, -300f);

	private static readonly Vector2 EastLobeCenter = new Vector2(-283.5185f, -300f);

	private static readonly Vector2 WestLobeCenter = new Vector2(-316.48102f, -300f);

	private static readonly Vector2 SouthSpokeCenter = new Vector2(-300f, -281.5f);

	private static readonly Vector2 NorthSpokeCenter = new Vector2(-300f, -318.5f);

	public static bool TryFindBossEngageDestination(Vector2 playerPosition, out Vector2 destination)
	{
		Vector2 value = playerPosition - ArenaCenter;
		if (value.LengthSquared() < 0.01f)
		{
			value = SouthSpokeCenter - ArenaCenter;
		}
		Vector2 vector = Vector2.Normalize(value);
		Vector2[] array = new Vector2[5]
		{
			ArenaCenter + vector * 14.8f,
			new Vector2(-300f, -285.2f),
			new Vector2(-300f, -314.8f),
			new Vector2(-285.2f, -300f),
			new Vector2(-314.8f, -300f)
		};
		foreach (Vector2 vector2 in array)
		{
			if (IsInsideArena(vector2))
			{
				destination = vector2;
				return true;
			}
		}
		destination = default;
		return false;
	}

	public static bool TryFindOrbitDestination(Vector2 playerPosition, int orbitDirection, out Vector2 destination)
	{
		int num = ((orbitDirection == 0) ? ChooseOrbitDirection(playerPosition) : Math.Sign(orbitDirection));
		if (TryFindTangentDestination(playerPosition, num, out destination))
		{
			return true;
		}
		Vector2 vector = playerPosition - ArenaCenter;
		if (vector.LengthSquared() < 0.01f)
		{
			vector = Vector2.UnitY;
		}
		float num2 = MathF.Atan2(vector.Y, vector.X);
		float value = vector.Length();
		float[] array = new float[4]
		{
			16.5f,
			Math.Clamp(value, 15.2f, 17.8f),
			16f,
			17.2f
		};
		float[] array2 = new float[4] { 30f, 24f, 18f, 12f };
		foreach (float degrees in array2)
		{
			float x = num2 + (float)num * DegreesToRadians(degrees);
			Vector2 vector2 = new Vector2(MathF.Cos(x), MathF.Sin(x));
			for (int j = 0; j < array.Length; j++)
			{
				Vector2 vector3 = ArenaCenter + vector2 * array[j];
				if (IsInsideArena(vector3))
				{
					destination = vector3;
					return true;
				}
			}
		}
		destination = default;
		return false;
	}

	public static int ChooseOrbitDirection(Vector2 playerPosition)
	{
		int result = 1;
		int num = int.MinValue;
		int[] array = new int[2] { 1, -1 };
		foreach (int num2 in array)
		{
			if (TryFindTangentDestination(playerPosition, num2, out var destination))
			{
				int num3 = ComputeMarginScore(destination);
				if (num3 > num)
				{
					num = num3;
					result = num2;
				}
			}
		}
		return result;
	}

	public static bool IsInsideArena(Vector2 point)
	{
		if (IsInsideDonut(point, ArenaCenter, 14.4f, 18.6f))
		{
			return true;
		}
		if (IsInsideCircle(point, EastLobeCenter, 7.1f))
		{
			return true;
		}
		if (IsInsideCircle(point, WestLobeCenter, 7.1f))
		{
			return true;
		}
		if (IsInsideRect(point, SouthSpokeCenter, 4.6f, 9.1f))
		{
			return true;
		}
		if (IsInsideRect(point, NorthSpokeCenter, 4.6f, 9.1f))
		{
			return true;
		}
		return false;
	}

	private static int ComputeMarginScore(Vector2 candidate)
	{
		int num = 0;
		InlineArray9<Vector2> buffer = default;
		buffer[0] = Vector2.Zero;
		buffer[1] = new Vector2(0.45f, 0f);
		buffer[2] = new Vector2(-0.45f, 0f);
		buffer[3] = new Vector2(0f, 0.45f);
		buffer[4] = new Vector2(0f, -0.45f);
		buffer[5] = new Vector2(0.315f, 0.315f);
		buffer[6] = new Vector2(-0.315f, 0.315f);
		buffer[7] = new Vector2(0.315f, -0.315f);
		buffer[8] = new Vector2(-0.315f, -0.315f);
		ReadOnlySpan<Vector2> readOnlySpan = buffer;
		for (int i = 0; i < readOnlySpan.Length; i++)
		{
			Vector2 vector = readOnlySpan[i];
			if (IsInsideArena(candidate + vector))
			{
				num++;
			}
		}
		return num;
	}

	private static bool TryFindTangentDestination(Vector2 playerPosition, int orbitDirection, out Vector2 destination)
	{
		Vector2 value = playerPosition - ArenaCenter;
		if (value.LengthSquared() < 0.01f)
		{
			value = Vector2.UnitY;
		}
		Vector2 vector = Vector2.Normalize(value);
		Vector2 vector2 = new Vector2(0f - vector.Y, vector.X) * Math.Sign((orbitDirection == 0) ? 1 : orbitDirection);
		float num = value.Length();
		float num2 = Math.Clamp((16.5f - num) / 4f, -0.45f, 0.45f);
		Vector2 vector3 = Vector2.Normalize(vector2 + vector * num2);
		float[] array = new float[3] { 10f, 8f, 6f };
		foreach (float num3 in array)
		{
			Vector2 vector4 = playerPosition + vector3 * num3;
			if (IsInsideArena(vector4) && IsSegmentInsideArena(playerPosition, vector4, Math.Min(num3, 5f)))
			{
				destination = vector4;
				return true;
			}
		}
		destination = default;
		return false;
	}

	private static bool IsSegmentInsideArena(Vector2 from, Vector2 to, float probeDistance)
	{
		Vector2 vector = to - from;
		float num = vector.Length();
		if (num < 0.01f)
		{
			return IsInsideArena(from);
		}
		Vector2 vector2 = vector / num;
		float num2 = Math.Min(num, probeDistance);
		for (float num3 = 0.75f; num3 <= num2; num3 += 0.75f)
		{
			if (!IsInsideArena(from + vector2 * num3))
			{
				return false;
			}
		}
		return true;
	}

	private static bool IsInsideCircle(Vector2 point, Vector2 center, float radius)
	{
		return Vector2.DistanceSquared(point, center) <= radius * radius;
	}

	private static bool IsInsideDonut(Vector2 point, Vector2 center, float innerRadius, float outerRadius)
	{
		float num = Vector2.DistanceSquared(point, center);
		if (num >= innerRadius * innerRadius)
		{
			return num <= outerRadius * outerRadius;
		}
		return false;
	}

	private static bool IsInsideRect(Vector2 point, Vector2 center, float halfWidth, float halfHeight)
	{
		float num = MathF.Abs(point.X - center.X);
		float num2 = MathF.Abs(point.Y - center.Y);
		if (num <= halfWidth)
		{
			return num2 <= halfHeight;
		}
		return false;
	}

	private static float DegreesToRadians(float degrees)
	{
		return degrees * ((float)Math.PI / 180f);
	}
}
