using System;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal abstract class FloorOperation
{
	public FloorObjectiveKind Objective { get; }

	public int Priority { get; }

	public int MaxAttempts { get; }

	public int Attempts { get; protected set; }

	public MoveClaim Claim { get; protected set; } = MoveClaim.None;

	public FailureKind? Failure { get; protected set; }

	internal virtual bool ProtectsCommit => false;

	internal virtual ChestInteractionAttempt? ActiveChestAttempt => null;

	protected FloorOperation(FloorObjectiveKind objective, int priority, int maxAttempts)
	{
		Objective = objective;
		Priority = priority;
		MaxAttempts = maxAttempts;
	}

	internal virtual string Describe()
	{
		return GetType().Name;
	}

	internal abstract OpStatus Tick(in FloorFacts facts, INativeBoundary native, DateTime now, in OpAuthority authority);

	internal virtual void OnPreempted()
	{
	}

	internal virtual void OnSuspended()
	{
		OnPreempted();
	}

	internal virtual void OnResumed(DateTime now)
	{
	}

	internal virtual void OnNavArrived()
	{
	}

	internal virtual void OnNavFailed(DateTime now)
	{
		int attempts = Attempts + 1;
		Attempts = attempts;
		if (Attempts >= MaxAttempts)
		{
			Failure = FailureKind.Unreachable;
		}
	}

	internal virtual void OnRetired()
	{
	}

	internal virtual void OnPermanentRetire()
	{
		OnRetired();
	}
}
