using System;
using System.Numerics;

namespace DeepDungeon.Fsd.Dalamud.Utilities;

public sealed class DirectJumpObservation
{
	private float startHeight;

	private float stableHeight;

	private float peakHeight;

	private double stableSince;

	public bool TookOff { get; private set; }

	public bool Landed { get; private set; }

	public void Begin(Vector3 position, double now)
	{
		startHeight = (stableHeight = (peakHeight = position.Y));
		stableSince = now;
		bool tookOff = (Landed = false);
		TookOff = tookOff;
	}

	public void Update(Vector3 position, bool airborne, double now)
	{
		if (MathF.Abs(position.Y - stableHeight) > 0.02f)
		{
			stableHeight = position.Y;
			stableSince = now;
		}
		TookOff |= position.Y > startHeight + 0.3f;
		peakHeight = Math.Max(peakHeight, position.Y);
		bool flag = DirectMovementCollision.FloorContact(position);
		Landed = TookOff && (((peakHeight > startHeight + 0.25f && peakHeight - position.Y > 0.1f) & flag) || (!airborne && (flag || now - stableSince > 0.12)));
	}
}
