namespace DeepDungeon.Fsd.Core;

public static class NaturalPassageAccelerationPolicy
{
	public static NaturalPassageAccelerationAction Decide(in NaturalPassageAccelerationSnapshot snapshot)
	{
		if (!snapshot.EntryWindowOpen || snapshot.PassageOpen || !snapshot.CanDispatch || !snapshot.PassageDispatchSafe || !snapshot.PtStoneSupported || !snapshot.PtStoneUsableThisFloor)
		{
			return NaturalPassageAccelerationAction.None;
		}
		if (snapshot.MazerootAttemptedOrAdopted)
		{
			return NaturalPassageAccelerationAction.None;
		}
		if (snapshot.PoisonfruitStock > 0 && !snapshot.PoisonfruitAttemptedThisFloor)
		{
			return NaturalPassageAccelerationAction.DispatchPoisonfruit;
		}
		if (snapshot.PoisonfruitAttemptedThisFloor)
		{
			return NaturalPassageAccelerationAction.None;
		}
		if (snapshot.MazerootStock > 0)
		{
			return NaturalPassageAccelerationAction.DispatchMazeroot;
		}
		return NaturalPassageAccelerationAction.None;
	}
}
