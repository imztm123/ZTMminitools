namespace DeepDungeon.Fsd.Core;

public sealed class DetailedMapTerminalObservation
{
	public DetailedMapTerminalState State { get; init; }

	public string Reason { get; init; } = string.Empty;
}
