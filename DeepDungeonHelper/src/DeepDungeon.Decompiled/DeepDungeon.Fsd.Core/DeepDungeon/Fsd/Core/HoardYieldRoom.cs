using System;

namespace DeepDungeon.Fsd.Core;

public sealed class HoardYieldRoom
{
	public int LayoutIndex { get; init; }

	public int RoomIndex { get; init; }

	public HoardYieldCandidate[] Candidates { get; init; } = Array.Empty<HoardYieldCandidate>();
}
