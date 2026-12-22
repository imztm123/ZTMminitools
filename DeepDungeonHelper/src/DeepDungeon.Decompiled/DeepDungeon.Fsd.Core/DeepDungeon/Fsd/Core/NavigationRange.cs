using System;
using System.Numerics;

namespace DeepDungeon.Fsd.Core;

public readonly record struct NavigationRange(float Radius, NavigationDistanceMetric Metric = NavigationDistanceMetric.Horizontal)
{
	public float StandingRadius => Math.Max(0f, Radius - 0.1f);

	public float StoppingRadius
	{
		get
		{
			if (!(Radius <= 0.1f))
			{
				return StandingRadius;
			}
			return Radius;
		}
	}

	public const float MovementTolerance = 0.1f;

	public static readonly NavigationRange Point = new NavigationRange(0.1f);

	public float DistanceSquared(Vector3 position, Vector3 target)
	{
		Vector3 vector = position - target;
		return vector.X * vector.X + vector.Z * vector.Z + ((Metric == NavigationDistanceMetric.Spatial) ? (vector.Y * vector.Y) : 0f);
	}

	public float Distance(Vector3 position, Vector3 target)
	{
		return MathF.Sqrt(DistanceSquared(position, target));
	}

	public bool Contains(Vector3 position, Vector3 target)
	{
		return Within(position, target, Radius);
	}

	public bool HasArrived(Vector3 position, Vector3 target)
	{
		return Within(position, target, StoppingRadius);
	}

	public bool CanStandAt(Vector3 position, Vector3 target)
	{
		return Within(position, target, StandingRadius);
	}

	private bool Within(Vector3 position, Vector3 target, float radius)
	{
		if (float.IsFinite(Radius) && Radius >= 0f && float.IsFinite(radius) && float.IsFinite(position.X) && float.IsFinite(position.Y) && float.IsFinite(position.Z) && float.IsFinite(target.X) && float.IsFinite(target.Y) && float.IsFinite(target.Z))
		{
			return DistanceSquared(position, target) <= radius * radius;
		}
		return false;
	}
}
