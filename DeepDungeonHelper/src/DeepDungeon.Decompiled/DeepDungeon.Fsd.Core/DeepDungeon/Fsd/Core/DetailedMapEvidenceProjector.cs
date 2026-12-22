using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DeepDungeon.Fsd.Core;

public static class DetailedMapEvidenceProjector
{
	public static bool TryProject(FloorEvidenceBundle source, string? catalogReleaseUsed, out DetailedMapFloorEvidence? evidence, out string rejectionReason)
	{
		ArgumentNullException.ThrowIfNull(source, "source");
		evidence = null;
		if (source.SchemaVersion != 3)
		{
			rejectionReason = $"unsupported-floor-evidence-schema-{source.SchemaVersion}";
			return false;
		}
		if (!DetailedMapScenarioCatalog.TryGetByScope(source.DungeonId, source.TerritoryId, source.FloorSetStart, source.Floor, out DetailedMapScenarioDefinition scenario))
		{
			rejectionReason = "unsupported-scenario-scope";
			return false;
		}
		try
		{
			DetailedMapRoomBinding[] array = (from binding in source.RoomBindings
				orderby binding.RoomIndex
				select new DetailedMapRoomBinding
				{
					RoomIndex = binding.RoomIndex,
					ConnectionFlags = binding.ConnectionFlags,
					RoomCenter = binding.RoomCenter
				}).ToArray();
			HashSet<int> roomIndexes = array.Select((DetailedMapRoomBinding binding) => binding.RoomIndex).ToHashSet();
			DetailedMapObservedPosition[] array2 = BuildUniquePositions(source.ExactHoardObservations.Select((ExactHoardPositionObservation observation) => new DetailedMapObservedPosition
			{
				Position = observation.RawWorldPosition,
				RoomIndex = observation.RoomIndex
			}));
			DetailedMapObservedPosition[] array3 = BuildUniquePositions(from observation in source.ExactHoardObservations
				where observation.Source == ExactHoardObservationSource.Indicator
				select new DetailedMapObservedPosition
				{
					Position = observation.RawWorldPosition,
					RoomIndex = observation.RoomIndex
				});
			DetailedMapObservedPosition[] array4 = BuildUniquePositions(source.ActiveTrapObservations.Select((ActiveTrapPositionObservation observation) => new DetailedMapObservedPosition
			{
				Position = observation.RawWorldPosition,
				RoomIndex = observation.RoomIndex
			}));
			var (detailedMapIntuitionState, text) = ResolveIntuitionState(source, array3.Length);
			int num;
			int num2;
			if (array.Length != 0 && !array2.Any((DetailedMapObservedPosition position) => !roomIndexes.Contains(position.RoomIndex)) && !array4.Any((DetailedMapObservedPosition position) => !roomIndexes.Contains(position.RoomIndex)) && array2.Length <= 1 && array3.Length <= 1 && (detailedMapIntuitionState != DetailedMapIntuitionState.HoardPresent || array3.Length == 1))
			{
				if (detailedMapIntuitionState == DetailedMapIntuitionState.NoHoard)
				{
					num = ((array2.Length != 0) ? 1 : 0);
					if (num != 0)
					{
						goto IL_0240;
					}
				}
				else
				{
					num = 0;
				}
				if (detailedMapIntuitionState != DetailedMapIntuitionState.Invalid)
				{
					num2 = ((array2.Length == 1) ? 1 : ((detailedMapIntuitionState != DetailedMapIntuitionState.NoHoard) ? 2 : 0));
					goto IL_0241;
				}
			}
			else
			{
				num = 1;
			}
			goto IL_0240;
			IL_0241:
			DetailedMapTerminalState detailedMapTerminalState = (DetailedMapTerminalState)num2;
			string reason;
			if (num != 0)
			{
				reason = "structural-inconsistency";
			}
			else
			{
				reason = ((array2.Length == 1) ? "exact-hoard-observed" : text);
			}
			(DetailedMapTrapScanState State, DetailedMapRevealSource Source) tuple2 = ResolveTrapScan(source);
			DetailedMapTrapScanState item = tuple2.State;
			DetailedMapRevealSource item2 = tuple2.Source;
			bool flag = source.AcquisitionMode == FloorEvidenceAcquisitionMode.ControlledReusableSaveSurvey && source.ControlledSurvey.FloorRole == ControlledSurveyFloorRole.SelectedTarget && source.ControlledSurvey.Outcome == ControlledPtSurveyTargetOutcome.PositiveCaptured;
			bool flag2 = source.AcquisitionMode == FloorEvidenceAcquisitionMode.AutomaticCommunitySurvey && source.SightResearchDecision.AuthoritativeRevealConfirmed && source.SightResearchDecision.JointScanComplete;
			bool flag3 = flag | flag2;
			bool flag4 = flag3 && detailedMapTerminalState == DetailedMapTerminalState.HoardPositive && array2.Length == 1;
			string reason2;
			if (flag4)
			{
				reason2 = (flag ? "controlled-positive-joint-complete" : "natural-positive-joint-complete");
			}
			else if (flag3)
			{
				reason2 = "joint-complete-structural-invalid";
			}
			else
			{
				reason2 = ((item == DetailedMapTrapScanState.Complete) ? "complete-scan-without-eligible-positive" : "joint-scan-incomplete");
			}
			evidence = new DetailedMapFloorEvidence
			{
				CollectorVersion = source.CollectorVersion,
				ScenarioKey = scenario.Key,
				FloorInstanceId = source.FloorInstanceId,
				Floor = source.Floor,
				TerritoryId = source.TerritoryId,
				ActiveLayoutIndex = source.ActiveLayoutIndex,
				AcquisitionMode = source.AcquisitionMode,
				CatalogReleaseUsed = (string.IsNullOrWhiteSpace(catalogReleaseUsed) ? null : catalogReleaseUsed),
				RoomBindings = array,
				Terminal = new DetailedMapTerminalObservation
				{
					State = detailedMapTerminalState,
					Reason = reason
				},
				Intuition = new DetailedMapIntuitionObservation
				{
					State = detailedMapIntuitionState,
					IndicatorPosition = ((detailedMapIntuitionState == DetailedMapIntuitionState.HoardPresent) ? new RawWorldPosition?(array3[0].Position) : ((RawWorldPosition?)null))
				},
				TrapScan = new DetailedMapTrapScanObservation
				{
					State = item,
					RevealSource = item2,
					Traps = array4
				},
				ExactHoards = array2,
				PairEligibility = new DetailedMapPairEligibility
				{
					Eligible = flag4,
					JointScanComplete = flag3,
					Reason = reason2
				}
			};
			DetailedMapEvidenceContract.Validate(new DetailedMapEvidenceBatch
			{
				Floors = new DetailedMapFloorEvidence[1] { evidence }
			});
			rejectionReason = string.Empty;
			return true;
			IL_0240:
			num2 = 3;
			goto IL_0241;
		}
		catch (Exception ex) when (ex is InvalidDataException || ex is ArgumentException)
		{
			evidence = null;
			rejectionReason = ex.Message;
			return false;
		}
	}

	private static (DetailedMapIntuitionState State, string Reason) ResolveIntuitionState(FloorEvidenceBundle source, int uniqueIndicatorCount)
	{
		ControlledPtSurveyTargetOutcome outcome = source.ControlledSurvey.Outcome;
		if (source.AcquisitionMode == FloorEvidenceAcquisitionMode.ControlledReusableSaveSurvey)
		{
			switch (outcome)
			{
			case ControlledPtSurveyTargetOutcome.IntuitionNegative:
				return (State: DetailedMapIntuitionState.NoHoard, Reason: "current-intuition-no-hoard");
			case ControlledPtSurveyTargetOutcome.InheritedNoHoardInferred:
				return (State: DetailedMapIntuitionState.NoHoard, Reason: "inherited-intuition-no-hoard");
			case ControlledPtSurveyTargetOutcome.PositiveJointSampleIncomplete:
			case ControlledPtSurveyTargetOutcome.PositiveCaptured:
				if (uniqueIndicatorCount != 1)
				{
					return (State: DetailedMapIntuitionState.Unresolved, Reason: "positive-without-unique-indicator");
				}
				return (State: DetailedMapIntuitionState.HoardPresent, Reason: "intuition-hoard-present");
			case ControlledPtSurveyTargetOutcome.InheritedStateInconsistent:
				return (State: DetailedMapIntuitionState.Invalid, Reason: "controlled-intuition-inconsistent");
			}
		}
		if (uniqueIndicatorCount == 1)
		{
			return (State: DetailedMapIntuitionState.HoardPresent, Reason: "exact-indicator-observed");
		}
		if (source.InheritedIntuitionResolution.Source == InheritedIntuitionResolutionSource.NoHoardInferred)
		{
			return (State: DetailedMapIntuitionState.NoHoard, Reason: "inherited-intuition-no-hoard");
		}
		InheritedIntuitionResolutionSource source2 = source.InheritedIntuitionResolution.Source;
		if (source2 == InheritedIntuitionResolutionSource.InvalidNoHoardMessage || source2 == InheritedIntuitionResolutionSource.RejectedEvidence)
		{
			return (State: DetailedMapIntuitionState.Invalid, Reason: "inherited-intuition-invalid");
		}
		bool flag = source.SemanticEvents.Any((FloorEvidenceSemanticEvent value) => value.MessageId == 7272 && value.Accepted);
		bool flag2 = source.SemanticEvents.Any((FloorEvidenceSemanticEvent value) => value.MessageId == 7273 && value.Accepted);
		if (flag & flag2)
		{
			return (State: DetailedMapIntuitionState.Invalid, Reason: "conflicting-intuition-messages");
		}
		if (flag2)
		{
			return (State: DetailedMapIntuitionState.NoHoard, Reason: "current-intuition-no-hoard");
		}
		if (flag)
		{
			return (State: DetailedMapIntuitionState.Unresolved, Reason: "positive-indicator-not-resolved");
		}
		return (State: DetailedMapIntuitionState.NotObserved, Reason: "intuition-not-observed");
	}

	private static (DetailedMapTrapScanState State, DetailedMapRevealSource Source) ResolveTrapScan(FloorEvidenceBundle source)
	{
		DetailedMapRevealSource detailedMapRevealSource = ((source.AcquisitionMode != FloorEvidenceAcquisitionMode.ControlledReusableSaveSurvey) ? (source.SightResearchDecision.RevealResource switch
		{
			SightResearchRevealResource.Sight => DetailedMapRevealSource.Sight, 
			SightResearchRevealResource.Mazeroot => DetailedMapRevealSource.Mazeroot, 
			_ => DetailedMapRevealSource.None, 
		}) : (source.ControlledSurvey.CaptureItem switch
		{
			ControlledPtSurveyItemAction.UseSight => DetailedMapRevealSource.Sight, 
			ControlledPtSurveyItemAction.UseMazeroot => DetailedMapRevealSource.Mazeroot, 
			_ => DetailedMapRevealSource.None, 
		}));
		DetailedMapRevealSource detailedMapRevealSource2 = detailedMapRevealSource;
		if (source.AcquisitionMode == FloorEvidenceAcquisitionMode.ControlledReusableSaveSurvey && source.ControlledSurvey.Outcome == ControlledPtSurveyTargetOutcome.PositiveCaptured)
		{
			return (State: DetailedMapTrapScanState.Complete, Source: detailedMapRevealSource2);
		}
		if (source.AcquisitionMode == FloorEvidenceAcquisitionMode.AutomaticCommunitySurvey && source.SightResearchDecision.AuthoritativeRevealConfirmed && source.SightResearchDecision.JointScanComplete)
		{
			return (State: DetailedMapTrapScanState.Complete, Source: detailedMapRevealSource2);
		}
		if (detailedMapRevealSource2 != DetailedMapRevealSource.None || source.ControlledSurvey.Outcome == ControlledPtSurveyTargetOutcome.PositiveJointSampleIncomplete)
		{
			return (State: DetailedMapTrapScanState.Incomplete, Source: detailedMapRevealSource2);
		}
		return (State: DetailedMapTrapScanState.NotAttempted, Source: DetailedMapRevealSource.None);
	}

	private static DetailedMapObservedPosition[] BuildUniquePositions(IEnumerable<DetailedMapObservedPosition> values)
	{
		List<DetailedMapObservedPosition> list = new List<DetailedMapObservedPosition>();
		foreach (DetailedMapObservedPosition value in from position in values
			orderby position.RoomIndex, position.Position.X, position.Position.Y, position.Position.Z
			select position)
		{
			if (!list.Any((DetailedMapObservedPosition existing) => existing.RoomIndex == value.RoomIndex && RawWorldPosition.CanonicallyEquals(existing.Position, value.Position)))
			{
				list.Add(value);
			}
		}
		return list.ToArray();
	}
}
