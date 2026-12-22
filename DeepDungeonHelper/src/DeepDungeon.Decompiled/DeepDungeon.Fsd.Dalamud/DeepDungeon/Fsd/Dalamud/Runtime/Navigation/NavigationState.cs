namespace DeepDungeon.Fsd.Dalamud.Runtime.Navigation;

public enum NavigationState
{
	Moving,
	Arrived,
	StuckRepathing,
	StuckGiveUp,
	Failed
}
