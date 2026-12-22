using System;

namespace DeepDungeon.Fsd.Core;

public sealed class DetailedMapFloorEvidence
{
	public string CollectorVersion { get; init; } = string.Empty;

	public string ScenarioKey { get; init; } = string.Empty;

	public string FloorInstanceId { get; init; } = string.Empty;

	public byte Floor { get; init; }

	public uint TerritoryId { get; init; }

	public int ActiveLayoutIndex { get; init; }

	public FloorEvidenceAcquisitionMode AcquisitionMode { get; init; }

	public string? CatalogReleaseUsed { get; init; }

	public DetailedMapRoomBinding[] RoomBindings { get; init; } = Array.Empty<DetailedMapRoomBinding>();

	public DetailedMapTerminalObservation Terminal { get; init; } = new DetailedMapTerminalObservation();

	public DetailedMapIntuitionObservation Intuition { get; init; } = new DetailedMapIntuitionObservation();

	public DetailedMapTrapScanObservation TrapScan { get; init; } = new DetailedMapTrapScanObservation();

	public DetailedMapObservedPosition[] ExactHoards { get; init; } = Array.Empty<DetailedMapObservedPosition>();

	public DetailedMapPairEligibility PairEligibility { get; init; } = new DetailedMapPairEligibility();
}
