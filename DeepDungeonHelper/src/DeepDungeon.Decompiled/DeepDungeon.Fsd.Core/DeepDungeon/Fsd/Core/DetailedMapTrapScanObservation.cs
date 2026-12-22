using System;

namespace DeepDungeon.Fsd.Core;

public sealed class DetailedMapTrapScanObservation
{
	public DetailedMapTrapScanState State { get; init; }

	public DetailedMapRevealSource RevealSource { get; init; }

	public DetailedMapObservedPosition[] Traps { get; init; } = Array.Empty<DetailedMapObservedPosition>();
}
