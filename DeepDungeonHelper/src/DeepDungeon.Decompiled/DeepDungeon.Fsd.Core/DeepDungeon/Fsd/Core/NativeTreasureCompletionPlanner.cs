namespace DeepDungeon.Fsd.Core;

public static class NativeTreasureCompletionPlanner
{
	private const byte UnopenedState = 0;

	private const byte OpeningState = 1;

	private const byte OpenedState = 2;

	private const byte FadingOutState = 4;

	private const byte FadedOutState = 5;

	private const byte OpenedFlag = 1;

	public static bool IsOpenedState(byte state, byte flags)
	{
		return state == OpenedState || state == FadingOutState || state == FadedOutState || (flags & OpenedFlag) != 0;
	}

	public static NativeTreasureCompletionDecision Decide(in NativeTreasureCompletionSnapshot snapshot)
	{
		if (!snapshot.InteractionActive)
		{
			return new NativeTreasureCompletionDecision(NativeTreasureCompletionStatus.NoInteraction, Complete: false);
		}
		if (!snapshot.EvidencePresent)
		{
			return new NativeTreasureCompletionDecision(NativeTreasureCompletionStatus.Missing, Complete: false);
		}
		if (snapshot.EvidenceEntityId != snapshot.ExpectedEntityId)
		{
			return new NativeTreasureCompletionDecision(NativeTreasureCompletionStatus.WrongEntity, Complete: false);
		}
		if (!snapshot.NativeStateAvailable)
		{
			return new NativeTreasureCompletionDecision(NativeTreasureCompletionStatus.Unavailable, Complete: false);
		}
		if (snapshot.EvidenceSequence <= snapshot.EvidenceSequenceAtStart)
		{
			return new NativeTreasureCompletionDecision(NativeTreasureCompletionStatus.Stale, Complete: false);
		}
		return snapshot.CompletionKind switch
		{
			NativeTreasureCompletionKind.TreasureState => IsOpenedState(snapshot.State, snapshot.Flags) ? new NativeTreasureCompletionDecision(NativeTreasureCompletionStatus.Accepted, Complete: true) : new NativeTreasureCompletionDecision(NativeTreasureCompletionStatus.Unopened, Complete: false, ShouldRetry(in snapshot)), 
			NativeTreasureCompletionKind.EventObjectTargetable => (!snapshot.IsTargetable) ? new NativeTreasureCompletionDecision(NativeTreasureCompletionStatus.Accepted, Complete: true) : new NativeTreasureCompletionDecision(NativeTreasureCompletionStatus.Targetable, Complete: false, ShouldRetry(in snapshot)), 
			_ => new NativeTreasureCompletionDecision(NativeTreasureCompletionStatus.Unavailable, Complete: false), 
		};
	}

	private static bool ShouldRetry(in NativeTreasureCompletionSnapshot snapshot)
	{
		if (snapshot.RetryIncompleteInteraction && snapshot.RetryAfterSeconds > 0.0)
		{
			return snapshot.InteractionElapsedSeconds >= snapshot.RetryAfterSeconds;
		}
		return false;
	}
}
