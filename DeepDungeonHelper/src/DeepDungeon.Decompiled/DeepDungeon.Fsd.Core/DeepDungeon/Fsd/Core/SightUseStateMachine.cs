namespace DeepDungeon.Fsd.Core;

public static class SightUseStateMachine
{
	public static SightUseState MarkAttempted(SightUseState state)
	{
		if (state != SightUseState.None)
		{
			return state;
		}
		return SightUseState.Attempted;
	}

	public static SightUseState MarkConfirmed(SightUseState state)
	{
		return SightUseState.Confirmed;
	}

	public static bool PreventsAutomaticUse(SightUseState state)
	{
		if (state != SightUseState.Attempted)
		{
			return state == SightUseState.Confirmed;
		}
		return true;
	}
}
