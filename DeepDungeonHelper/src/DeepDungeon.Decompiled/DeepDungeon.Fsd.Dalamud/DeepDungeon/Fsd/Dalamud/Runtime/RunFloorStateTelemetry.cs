using System;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

public sealed class RunFloorStateTelemetry
{
	public DateTime TimestampUtc { get; init; }

	public RunFloorStateTrigger Trigger { get; init; }

	public uint JobId { get; init; }

	public uint DungeonId { get; init; }

	public uint TerritoryId { get; init; }

	public int FloorsetStart { get; init; }

	public byte Floor { get; init; }

	public long FloorGeneration { get; init; }

	public bool ControlledSurvey { get; init; }

	public int ActiveLayoutIndex { get; init; }

	public bool DetailedMapActive { get; init; }

	public bool YieldAvailable { get; init; }

	public FloorsetHoardOpportunity FloorsetHoardOpportunity { get; init; }

	public bool HoardOpenedThisFloor { get; init; }

	public string? CatalogReleaseId { get; init; }

	public string? CatalogModelSha256 { get; init; }

	public string? HoardYieldSha256 { get; init; }

	public double? HoardExistsProbability { get; init; }

	public int OriginRoomIndex { get; init; }

	public RawWorldPosition Origin { get; init; }

	public RunFloorRoomFact[] Rooms { get; init; } = Array.Empty<RunFloorRoomFact>();

	public RunFloorRoomEdge[] RoomEdges { get; init; } = Array.Empty<RunFloorRoomEdge>();

	public RunFloorCandidateFact[] Candidates { get; init; } = Array.Empty<RunFloorCandidateFact>();

	public RawWorldPosition[] ObservedSightTraps { get; init; } = Array.Empty<RawWorldPosition>();

	public RawWorldPosition? ExactHoardIndicator { get; init; }

	public RawWorldPosition? VisibleBanded { get; init; }

	public RunFloorVisibleChestFact[] VisibleChests { get; init; } = Array.Empty<RunFloorVisibleChestFact>();

	public RunFloorRoutePointFact[] RetainedRoute { get; init; } = Array.Empty<RunFloorRoutePointFact>();

	public string? RetainedRouteUnavailableReason { get; init; }
}
