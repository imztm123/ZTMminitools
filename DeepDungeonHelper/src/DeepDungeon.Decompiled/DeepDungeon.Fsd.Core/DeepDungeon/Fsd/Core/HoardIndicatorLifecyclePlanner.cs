namespace DeepDungeon.Fsd.Core;

public static class HoardIndicatorLifecyclePlanner
{
	public static HoardIndicatorLifecycleDecision Decide(in HoardIndicatorLifecycleSnapshot snapshot)
	{
		bool flag = !snapshot.HoardOpenedThisFloor && snapshot.ObservedHoardCount > snapshot.FloorHoardBaseline;
		return new HoardIndicatorLifecycleDecision(flag, !snapshot.HoardOpenedThisFloor && !flag);
	}
}
