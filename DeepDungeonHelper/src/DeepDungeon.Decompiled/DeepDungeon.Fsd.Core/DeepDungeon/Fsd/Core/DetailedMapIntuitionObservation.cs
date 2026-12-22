namespace DeepDungeon.Fsd.Core;

public sealed class DetailedMapIntuitionObservation
{
	public DetailedMapIntuitionState State { get; init; }

	public RawWorldPosition? IndicatorPosition { get; init; }
}
