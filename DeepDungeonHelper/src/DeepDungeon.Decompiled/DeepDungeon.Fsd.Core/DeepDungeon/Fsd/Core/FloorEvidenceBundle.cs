using System;

namespace DeepDungeon.Fsd.Core;

public sealed class FloorEvidenceBundle
{
	public const int CurrentSchemaVersion = 3;

	public int SchemaVersion { get; set; } = 3;

	public string CollectorVersion { get; set; } = string.Empty;

	public string GameBuild { get; set; } = string.Empty;

	public string FloorInstanceId { get; set; } = string.Empty;

	public uint DungeonId { get; set; }

	public byte Floor { get; set; }

	public int FloorSetStart { get; set; }

	public uint TerritoryId { get; set; }

	public int ActiveLayoutIndex { get; set; }

	public FloorEvidenceAcquisitionMode AcquisitionMode { get; set; }

	public FloorRoomBinding[] RoomBindings { get; set; } = Array.Empty<FloorRoomBinding>();

	public FloorEvidenceSemanticEvent[] SemanticEvents { get; set; } = Array.Empty<FloorEvidenceSemanticEvent>();

	public InheritedIntuitionResolutionObservation InheritedIntuitionResolution { get; set; } = new InheritedIntuitionResolutionObservation();

	public FloorEvidenceEffectTransition[] EffectTransitions { get; set; } = Array.Empty<FloorEvidenceEffectTransition>();

	public SightResearchDecisionObservation SightResearchDecision { get; set; } = new SightResearchDecisionObservation();

	public ControlledSurveyObservation ControlledSurvey { get; set; } = new ControlledSurveyObservation();

	public ExactHoardPositionObservation[] ExactHoardObservations { get; set; } = Array.Empty<ExactHoardPositionObservation>();

	public ActiveTrapPositionObservation[] ActiveTrapObservations { get; set; } = Array.Empty<ActiveTrapPositionObservation>();

	public FloorObjectVisibilityTransition[] ObjectVisibilityTransitions { get; set; } = Array.Empty<FloorObjectVisibilityTransition>();

	public FloorRoomVisit[] RoomVisits { get; set; } = Array.Empty<FloorRoomVisit>();

	public FloorEvidenceCoverage Coverage { get; set; } = new FloorEvidenceCoverage();

	public int FinalizedRelativeMilliseconds { get; set; }

	public string TerminationReason { get; set; } = string.Empty;
}
