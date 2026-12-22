using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed class RunFloorStateCumulativePublisher
{
	public RunFloorStateTelemetry LastPublished { get; private set; }

	public RunFloorStateCumulativePublisher(RunFloorStateTelemetry initial)
	{
		ArgumentNullException.ThrowIfNull(initial, "initial");
		if (initial.Trigger != RunFloorStateTrigger.StableSetup)
		{
			throw new InvalidDataException("A cumulative floor-state publisher must begin from stable setup.");
		}
		LastPublished = CloneState(initial);
	}

	public RunFloorStateTelemetry? PublishFactual(DateTime timestampUtc, FloorsetHoardOpportunity floorsetHoardOpportunity, bool hoardOpenedThisFloor, RawWorldPosition? exactHoardIndicator, RawWorldPosition? visibleBanded, IReadOnlyList<RawWorldPosition> observedSightTraps, Func<RunFloorStateTelemetry, RawWorldPosition[], RunFloorCandidateFact[]> rebuildCandidates)
	{
		ArgumentNullException.ThrowIfNull(observedSightTraps, "observedSightTraps");
		ArgumentNullException.ThrowIfNull(rebuildCandidates, "rebuildCandidates");
		RunFloorStateTelemetry lastPublished = LastPublished;
		RawWorldPosition[] array = observedSightTraps.ToArray();
		bool num = exactHoardIndicator.HasValue && (!lastPublished.ExactHoardIndicator.HasValue || !RawWorldPosition.CanonicallyEquals(lastPublished.ExactHoardIndicator.Value, exactHoardIndicator.Value));
		bool flag = visibleBanded.HasValue && (!lastPublished.VisibleBanded.HasValue || !RawWorldPosition.CanonicallyEquals(lastPublished.VisibleBanded.Value, visibleBanded.Value));
		bool flag2 = !FloorExplorationController.CanonicalPositionSetsEqual(lastPublished.ObservedSightTraps, array);
		bool flag3 = lastPublished.FloorsetHoardOpportunity != floorsetHoardOpportunity;
		bool flag4 = hoardOpenedThisFloor && !lastPublished.HoardOpenedThisFloor;
		bool hoardOpenedThisFloor2 = lastPublished.HoardOpenedThisFloor | hoardOpenedThisFloor;
		if (!num && !flag && !flag2 && !flag3 && !flag4)
		{
			return null;
		}
		RunFloorCandidateFact[] candidates = lastPublished.Candidates;
		if (flag2)
		{
			candidates = rebuildCandidates(lastPublished, array) ?? throw new InvalidOperationException("A Sight factual refresh returned no candidate snapshot.");
		}
		RunFloorStateTelemetry runFloorStateTelemetry = new RunFloorStateTelemetry
		{
			TimestampUtc = timestampUtc,
			Trigger = RunFloorStateTrigger.FactualChanged,
			JobId = lastPublished.JobId,
			DungeonId = lastPublished.DungeonId,
			TerritoryId = lastPublished.TerritoryId,
			FloorsetStart = lastPublished.FloorsetStart,
			Floor = lastPublished.Floor,
			FloorGeneration = lastPublished.FloorGeneration,
			ControlledSurvey = lastPublished.ControlledSurvey,
			ActiveLayoutIndex = lastPublished.ActiveLayoutIndex,
			DetailedMapActive = lastPublished.DetailedMapActive,
			YieldAvailable = lastPublished.YieldAvailable,
			FloorsetHoardOpportunity = floorsetHoardOpportunity,
			HoardOpenedThisFloor = hoardOpenedThisFloor2,
			CatalogReleaseId = lastPublished.CatalogReleaseId,
			CatalogModelSha256 = lastPublished.CatalogModelSha256,
			HoardYieldSha256 = lastPublished.HoardYieldSha256,
			HoardExistsProbability = lastPublished.HoardExistsProbability,
			OriginRoomIndex = lastPublished.OriginRoomIndex,
			Origin = lastPublished.Origin,
			Rooms = lastPublished.Rooms,
			RoomEdges = lastPublished.RoomEdges,
			Candidates = candidates,
			ObservedSightTraps = array,
			ExactHoardIndicator = (exactHoardIndicator ?? lastPublished.ExactHoardIndicator),
			VisibleBanded = (visibleBanded ?? lastPublished.VisibleBanded),
			VisibleChests = lastPublished.VisibleChests,
			RetainedRoute = lastPublished.RetainedRoute,
			RetainedRouteUnavailableReason = lastPublished.RetainedRouteUnavailableReason
		};
		LastPublished = CloneState(runFloorStateTelemetry);
		return runFloorStateTelemetry;
	}

	private static RunFloorStateTelemetry CloneState(RunFloorStateTelemetry source)
	{
		return new RunFloorStateTelemetry
		{
			TimestampUtc = source.TimestampUtc,
			Trigger = source.Trigger,
			JobId = source.JobId,
			DungeonId = source.DungeonId,
			TerritoryId = source.TerritoryId,
			FloorsetStart = source.FloorsetStart,
			Floor = source.Floor,
			FloorGeneration = source.FloorGeneration,
			ControlledSurvey = source.ControlledSurvey,
			ActiveLayoutIndex = source.ActiveLayoutIndex,
			DetailedMapActive = source.DetailedMapActive,
			YieldAvailable = source.YieldAvailable,
			FloorsetHoardOpportunity = source.FloorsetHoardOpportunity,
			HoardOpenedThisFloor = source.HoardOpenedThisFloor,
			CatalogReleaseId = source.CatalogReleaseId,
			CatalogModelSha256 = source.CatalogModelSha256,
			HoardYieldSha256 = source.HoardYieldSha256,
			HoardExistsProbability = source.HoardExistsProbability,
			OriginRoomIndex = source.OriginRoomIndex,
			Origin = source.Origin,
			Rooms = source.Rooms.ToArray(),
			RoomEdges = source.RoomEdges.ToArray(),
			Candidates = source.Candidates.ToArray(),
			ObservedSightTraps = source.ObservedSightTraps.ToArray(),
			ExactHoardIndicator = source.ExactHoardIndicator,
			VisibleBanded = source.VisibleBanded,
			VisibleChests = source.VisibleChests.ToArray(),
			RetainedRoute = source.RetainedRoute.ToArray(),
			RetainedRouteUnavailableReason = source.RetainedRouteUnavailableReason
		};
	}
}
