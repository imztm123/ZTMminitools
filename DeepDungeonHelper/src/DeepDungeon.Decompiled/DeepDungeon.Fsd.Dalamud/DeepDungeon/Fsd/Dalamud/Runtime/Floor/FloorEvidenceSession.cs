using System;
using System.Collections.Generic;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Map;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using OmenTools.OmenService;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed class FloorEvidenceSession
{
	private readonly record struct VisibilityObjectKey(FloorObjectVisibilityType Type, ulong GameObjectId, uint BaseId, int X, int Y, int Z)
	{
		public static VisibilityObjectKey From(FloorObjectVisibilityType type, in FloorObjectEvidence evidence)
		{
			return new VisibilityObjectKey(type, evidence.GameObjectId, evidence.BaseId, (int)MathF.Round(evidence.Position.X * 10f), (int)MathF.Round(evidence.Position.Y * 10f), (int)MathF.Round(evidence.Position.Z * 10f));
		}
	}

	private sealed class VisibleObjectState(FloorObjectVisibilityType type, FloorObjectEvidence evidence, int lastSeenRelativeMilliseconds)
	{
		public FloorObjectVisibilityType Type { get; } = type;

		public FloorObjectEvidence Evidence { get; set; } = evidence;

		public int LastSeenRelativeMilliseconds { get; set; } = lastSeenRelativeMilliseconds;
	}

	private const string RoomBindingSource = "generated-room-center-v1";

	private readonly long _startedAtMilliseconds = Environment.TickCount64;

	private readonly List<FloorEvidenceSemanticEvent> _semanticEvents = new List<FloorEvidenceSemanticEvent>();

	private readonly List<FloorEvidenceEffectTransition> _effectTransitions = new List<FloorEvidenceEffectTransition>();

	private readonly List<ExactHoardPositionObservation> _hoards = new List<ExactHoardPositionObservation>();

	private readonly List<ActiveTrapPositionObservation> _traps = new List<ActiveTrapPositionObservation>();

	private readonly List<FloorObjectVisibilityTransition> _visibilityTransitions = new List<FloorObjectVisibilityTransition>();

	private readonly Dictionary<VisibilityObjectKey, VisibleObjectState> _visibleObjects = new Dictionary<VisibilityObjectKey, VisibleObjectState>();

	private readonly List<VisibilityObjectKey> _visibilityRemovalBuffer = new List<VisibilityObjectKey>();

	private readonly List<FloorRoomVisit> _roomVisits = new List<FloorRoomVisit>();

	private bool? _lastIntuitionActive;

	private int _lastIntuitionStock = -1;

	private bool? _lastSightConfirmed;

	private int _lastSightStock = -1;

	private int _completedObjectEvidenceScans;

	private int _firstObjectEvidenceRelativeMilliseconds = -1;

	private int _lastObjectEvidenceRelativeMilliseconds;

	private bool _objectEvidenceUnavailable;

	private bool _finalized;

	public FloorEvidenceBundle Bundle { get; }

	public FloorEvidenceSession(string collectorVersion, uint dungeonId, byte floor, uint territoryId, int activeLayoutIndex, FloorEvidenceAcquisitionMode acquisitionMode, FloorRoomBinding[] roomBindings)
	{
		Bundle = new FloorEvidenceBundle
		{
			CollectorVersion = collectorVersion,
			GameBuild = InstancesManager.CurrentVersion,
			FloorInstanceId = Guid.NewGuid().ToString("N"),
			DungeonId = dungeonId,
			Floor = floor,
			FloorSetStart = (floor - 1) / 10 * 10 + 1,
			TerritoryId = territoryId,
			ActiveLayoutIndex = activeLayoutIndex,
			AcquisitionMode = acquisitionMode,
			RoomBindings = roomBindings
		};
	}

	public void ObserveInheritedIntuitionResolution(InheritedIntuitionResolutionSource source, int elapsedMilliseconds, int windowMilliseconds)
	{
		if (!_finalized)
		{
			Bundle.InheritedIntuitionResolution.Source = source;
			Bundle.InheritedIntuitionResolution.ElapsedMilliseconds = Math.Max(0, elapsedMilliseconds);
			Bundle.InheritedIntuitionResolution.ResolutionWindowMilliseconds = Math.Max(0, windowMilliseconds);
		}
	}

	public unsafe static FloorRoomBinding[] BuildRoomBindings(InstanceContentDeepDungeon* dd, IReadOnlyList<int> reachableRooms)
	{
		List<FloorRoomBinding> list = new List<FloorRoomBinding>(reachableRooms.Count);
		for (int i = 0; i < reachableRooms.Count; i++)
		{
			int num = reachableRooms[i];
			if (MapPos.TryGetRoomCenter(dd, num, out var center))
			{
				list.Add(new FloorRoomBinding
				{
					RoomIndex = num,
					ConnectionFlags = (uint)dd->MapData[num],
					RoomCenter = ToRawPosition(center),
					BindingSource = "generated-room-center-v1"
				});
			}
		}
		return list.ToArray();
	}

	public void ObserveSemanticMessage(uint messageId, bool accepted)
	{
		if (!_finalized)
		{
			_semanticEvents.Add(new FloorEvidenceSemanticEvent
			{
				MessageId = messageId,
				RelativeMilliseconds = RelativeMilliseconds(),
				Accepted = accepted
			});
		}
	}

	public void ObserveEffectStates(bool intuitionActive, int intuitionStock, bool sightConfirmed, int sightStock, string source)
	{
		if (!_finalized)
		{
			int relativeMilliseconds = RelativeMilliseconds();
			if (_lastIntuitionActive != intuitionActive || _lastIntuitionStock != intuitionStock)
			{
				_lastIntuitionActive = intuitionActive;
				_lastIntuitionStock = intuitionStock;
				_effectTransitions.Add(new FloorEvidenceEffectTransition
				{
					Effect = FloorEvidenceEffect.Intuition,
					RelativeMilliseconds = relativeMilliseconds,
					Active = intuitionActive,
					Stock = intuitionStock,
					Source = source
				});
			}
			if (_lastSightConfirmed != sightConfirmed || _lastSightStock != sightStock)
			{
				_lastSightConfirmed = sightConfirmed;
				_lastSightStock = sightStock;
				_effectTransitions.Add(new FloorEvidenceEffectTransition
				{
					Effect = FloorEvidenceEffect.Sight,
					RelativeMilliseconds = relativeMilliseconds,
					Active = sightConfirmed,
					Stock = sightStock,
					Source = source
				});
			}
			SightResearchDecisionObservation sightResearchDecision = Bundle.SightResearchDecision;
			if (sightResearchDecision.ActionDispatched && sightResearchDecision.RevealResource == SightResearchRevealResource.Sight && (!sightResearchDecision.SightStockAfter.HasValue || sightStock != sightResearchDecision.SightStockBefore))
			{
				sightResearchDecision.SightStockAfter = sightStock;
			}
		}
	}

	public void ObserveResearchDecision(SightResearchDecision decision, int resourceStock, SightResearchRevealResource existingRevealResource = SightResearchRevealResource.None)
	{
		if (_finalized)
		{
			return;
		}
		SightResearchDecisionObservation sightResearchDecision = Bundle.SightResearchDecision;
		if (!sightResearchDecision.ActionDispatched)
		{
			sightResearchDecision.Kind = decision.Kind;
			SightResearchRevealResource sightResearchRevealResource = ((decision.RevealResource != SightResearchRevealResource.None) ? decision.RevealResource : existingRevealResource);
			if (sightResearchRevealResource != SightResearchRevealResource.None)
			{
				sightResearchDecision.RevealResource = sightResearchRevealResource;
			}
			sightResearchDecision.Eligible = decision.ShouldCollectJointScan;
			sightResearchDecision.Reason = decision.Reason;
			sightResearchDecision.DecisionRelativeMilliseconds = RelativeMilliseconds();
			if (!sightResearchDecision.ActionAttempted)
			{
				sightResearchDecision.ResourceStockBefore = resourceStock;
			}
			if (decision.ShouldCollectJointScan && Bundle.AcquisitionMode == FloorEvidenceAcquisitionMode.NaturalGameplay)
			{
				Bundle.AcquisitionMode = FloorEvidenceAcquisitionMode.AutomaticCommunitySurvey;
			}
		}
	}

	public void ObserveResearchAction(bool dispatched, SightResearchRevealResource resource, int resourceStockBefore)
	{
		if (!_finalized)
		{
			SightResearchDecisionObservation sightResearchDecision = Bundle.SightResearchDecision;
			sightResearchDecision.ActionAttempted = true;
			sightResearchDecision.ActionDispatched |= dispatched;
			sightResearchDecision.ActionRelativeMilliseconds = RelativeMilliseconds();
			sightResearchDecision.RevealResource = resource;
			sightResearchDecision.ResourceStockBefore = resourceStockBefore;
			if (resource == SightResearchRevealResource.Sight)
			{
				sightResearchDecision.SightStockBefore = resourceStockBefore;
			}
		}
	}

	public void ObserveResearchAuthoritativeRevealConfirmed()
	{
		if (!_finalized)
		{
			SightResearchDecisionObservation sightResearchDecision = Bundle.SightResearchDecision;
			if (!sightResearchDecision.AuthoritativeRevealConfirmed)
			{
				sightResearchDecision.AuthoritativeRevealConfirmed = true;
				sightResearchDecision.AuthoritativeRevealRelativeMilliseconds = RelativeMilliseconds();
			}
		}
	}

	public void ObserveResearchJointScanComplete()
	{
		if (!_finalized)
		{
			SightResearchDecisionObservation sightResearchDecision = Bundle.SightResearchDecision;
			sightResearchDecision.AuthoritativeRevealConfirmed = true;
			sightResearchDecision.JointScanComplete = true;
		}
	}

	public unsafe void ObserveObjectEvidence(InstanceContentDeepDungeon* dd, FloorObjectEvidenceSnapshot snapshot)
	{
		if (_finalized)
		{
			return;
		}
		int num = RelativeMilliseconds();
		if (!snapshot.Available)
		{
			_objectEvidenceUnavailable = true;
			return;
		}
		_completedObjectEvidenceScans++;
		if (_firstObjectEvidenceRelativeMilliseconds < 0)
		{
			_firstObjectEvidenceRelativeMilliseconds = num;
		}
		_lastObjectEvidenceRelativeMilliseconds = num;
		if (snapshot.PlayerPosition.HasValue)
		{
			ObserveVisibilityTransitions(snapshot, snapshot.PlayerPosition.Value, num);
		}
		for (int i = 0; i < snapshot.HoardIndicators.Count; i++)
		{
			FloorObjectEvidence evidence = snapshot.HoardIndicators[i].Object;
			ObserveHoard(dd, evidence, ExactHoardObservationSource.Indicator, num);
		}
		for (int j = 0; j < snapshot.Chests.Count; j++)
		{
			FloorChestEvidence floorChestEvidence = snapshot.Chests[j];
			if (floorChestEvidence.Kind == FloorChestKind.Banded)
			{
				ObserveHoard(dd, floorChestEvidence.Object, ExactHoardObservationSource.Banded, num);
			}
		}
		for (int k = 0; k < snapshot.SightTrapIndicators.Count; k++)
		{
			ObserveTrap(dd, snapshot.SightTrapIndicators[k], num);
		}
	}

	public void ObserveRoomVisit(int roomIndex)
	{
		if (_finalized || roomIndex < 0)
		{
			return;
		}
		int num = RelativeMilliseconds();
		for (int i = 0; i < _roomVisits.Count; i++)
		{
			if (_roomVisits[i].RoomIndex == roomIndex)
			{
				_roomVisits[i].LastSeenRelativeMilliseconds = num;
				return;
			}
		}
		_roomVisits.Add(new FloorRoomVisit
		{
			RoomIndex = roomIndex,
			FirstSeenRelativeMilliseconds = num,
			LastSeenRelativeMilliseconds = num
		});
	}

	public bool HasVisitedRoom(int roomIndex)
	{
		for (int i = 0; i < _roomVisits.Count; i++)
		{
			if (_roomVisits[i].RoomIndex == roomIndex)
			{
				return true;
			}
		}
		return false;
	}

	public FloorEvidenceBundle Finalize(string terminationReason)
	{
		if (_finalized)
		{
			throw new InvalidOperationException("Floor evidence session " + Bundle.FloorInstanceId + " was finalized twice.");
		}
		_finalized = true;
		Bundle.SemanticEvents = _semanticEvents.ToArray();
		Bundle.EffectTransitions = _effectTransitions.ToArray();
		Bundle.ExactHoardObservations = _hoards.ToArray();
		Bundle.ActiveTrapObservations = _traps.ToArray();
		Bundle.ObjectVisibilityTransitions = _visibilityTransitions.ToArray();
		Bundle.RoomVisits = _roomVisits.ToArray();
		Bundle.Coverage = new FloorEvidenceCoverage
		{
			CompletedObjectEvidenceScans = _completedObjectEvidenceScans,
			FirstObjectEvidenceRelativeMilliseconds = Math.Max(0, _firstObjectEvidenceRelativeMilliseconds),
			LastObjectEvidenceRelativeMilliseconds = _lastObjectEvidenceRelativeMilliseconds,
			ObjectEvidenceUnavailable = _objectEvidenceUnavailable
		};
		Bundle.FinalizedRelativeMilliseconds = RelativeMilliseconds();
		Bundle.TerminationReason = terminationReason;
		return Bundle;
	}

	private unsafe void ObserveHoard(InstanceContentDeepDungeon* dd, FloorObjectEvidence evidence, ExactHoardObservationSource source, int relativeMilliseconds)
	{
		RawWorldPosition right = ToRawPosition(evidence.Position);
		for (int i = 0; i < _hoards.Count; i++)
		{
			ExactHoardPositionObservation exactHoardPositionObservation = _hoards[i];
			if (exactHoardPositionObservation.Source == source && (exactHoardPositionObservation.GameObjectId == evidence.GameObjectId || RawWorldPosition.CanonicallyEquals(exactHoardPositionObservation.RawWorldPosition, in right)))
			{
				exactHoardPositionObservation.LastSeenRelativeMilliseconds = relativeMilliseconds;
				exactHoardPositionObservation.ObservationCount++;
				return;
			}
		}
		int roomIndex = ResolveRoom(evidence.Position);
		_hoards.Add(new ExactHoardPositionObservation
		{
			RawWorldPosition = right,
			RoomIndex = roomIndex,
			RoomCenter = TryGetRoomCenter(dd, roomIndex),
			Source = source,
			BaseId = evidence.BaseId,
			GameObjectId = evidence.GameObjectId,
			FirstSeenRelativeMilliseconds = relativeMilliseconds,
			LastSeenRelativeMilliseconds = relativeMilliseconds,
			ObservationCount = 1
		});
	}

	private unsafe void ObserveTrap(InstanceContentDeepDungeon* dd, FloorObjectEvidence evidence, int relativeMilliseconds)
	{
		RawWorldPosition right = ToRawPosition(evidence.Position);
		for (int i = 0; i < _traps.Count; i++)
		{
			ActiveTrapPositionObservation activeTrapPositionObservation = _traps[i];
			if (activeTrapPositionObservation.GameObjectId == evidence.GameObjectId || RawWorldPosition.CanonicallyEquals(activeTrapPositionObservation.RawWorldPosition, in right))
			{
				activeTrapPositionObservation.LastSeenRelativeMilliseconds = relativeMilliseconds;
				activeTrapPositionObservation.ObservationCount++;
				return;
			}
		}
		int roomIndex = ResolveRoom(evidence.Position);
		_traps.Add(new ActiveTrapPositionObservation
		{
			RawWorldPosition = right,
			RoomIndex = roomIndex,
			RoomCenter = TryGetRoomCenter(dd, roomIndex),
			Source = ActiveTrapObservationSource.Sight,
			BaseId = evidence.BaseId,
			GameObjectId = evidence.GameObjectId,
			FirstSeenRelativeMilliseconds = relativeMilliseconds,
			LastSeenRelativeMilliseconds = relativeMilliseconds,
			ObservationCount = 1
		});
	}

	private void ObserveVisibilityTransitions(FloorObjectEvidenceSnapshot snapshot, Vector3 playerPosition, int relativeMilliseconds)
	{
		_visibilityRemovalBuffer.Clear();
		foreach (KeyValuePair<VisibilityObjectKey, VisibleObjectState> visibleObject in _visibleObjects)
		{
			_visibilityRemovalBuffer.Add(visibleObject.Key);
		}
		for (int i = 0; i < snapshot.HoardIndicators.Count; i++)
		{
			ObserveVisibleObject(FloorObjectVisibilityType.HoardIndicator, snapshot.HoardIndicators[i].Object, playerPosition, relativeMilliseconds);
		}
		for (int j = 0; j < snapshot.SightTrapIndicators.Count; j++)
		{
			ObserveVisibleObject(FloorObjectVisibilityType.SightTrap, snapshot.SightTrapIndicators[j], playerPosition, relativeMilliseconds);
		}
		for (int k = 0; k < _visibilityRemovalBuffer.Count; k++)
		{
			VisibilityObjectKey key = _visibilityRemovalBuffer[k];
			if (_visibleObjects.Remove(key, out VisibleObjectState value))
			{
				_visibilityTransitions.Add(BuildVisibilityTransition(value.Type, FloorObjectVisibilityTransitionKind.Disappeared, value.Evidence, playerPosition, relativeMilliseconds, value.LastSeenRelativeMilliseconds));
			}
		}
	}

	private void ObserveVisibleObject(FloorObjectVisibilityType type, FloorObjectEvidence evidence, Vector3 playerPosition, int relativeMilliseconds)
	{
		VisibilityObjectKey visibilityObjectKey = VisibilityObjectKey.From(type, in evidence);
		_visibilityRemovalBuffer.Remove(visibilityObjectKey);
		if (_visibleObjects.TryGetValue(visibilityObjectKey, out VisibleObjectState value))
		{
			value.Evidence = evidence;
			value.LastSeenRelativeMilliseconds = relativeMilliseconds;
		}
		else
		{
			_visibleObjects.Add(visibilityObjectKey, new VisibleObjectState(type, evidence, relativeMilliseconds));
			_visibilityTransitions.Add(BuildVisibilityTransition(type, FloorObjectVisibilityTransitionKind.Appeared, evidence, playerPosition, relativeMilliseconds, relativeMilliseconds));
		}
	}

	private FloorObjectVisibilityTransition BuildVisibilityTransition(FloorObjectVisibilityType type, FloorObjectVisibilityTransitionKind transition, FloorObjectEvidence evidence, Vector3 playerPosition, int relativeMilliseconds, int lastSeenRelativeMilliseconds)
	{
		float num = evidence.Position.X - playerPosition.X;
		float num2 = evidence.Position.Y - playerPosition.Y;
		float num3 = evidence.Position.Z - playerPosition.Z;
		return new FloorObjectVisibilityTransition
		{
			Type = type,
			Transition = transition,
			BaseId = evidence.BaseId,
			GameObjectId = evidence.GameObjectId,
			ObjectKind = evidence.ObjectKind,
			NativeCurrentDistance = evidence.NativeCurrentDistance,
			ObjectPosition = ToRawPosition(evidence.Position),
			PlayerPosition = ToRawPosition(playerPosition),
			DistanceXz = MathF.Sqrt(num * num + num3 * num3),
			Distance3d = MathF.Sqrt(num * num + num2 * num2 + num3 * num3),
			RelativeMilliseconds = relativeMilliseconds,
			LastSeenRelativeMilliseconds = lastSeenRelativeMilliseconds
		};
	}

	private int ResolveRoom(Vector3 position)
	{
		int result = -1;
		float num = float.MaxValue;
		for (int i = 0; i < Bundle.RoomBindings.Length; i++)
		{
			FloorRoomBinding floorRoomBinding = Bundle.RoomBindings[i];
			RawWorldPosition roomCenter = floorRoomBinding.RoomCenter;
			float num2 = position.X - roomCenter.X;
			float num3 = position.Z - roomCenter.Z;
			float num4 = num2 * num2 + num3 * num3;
			if (num4 < num)
			{
				num = num4;
				result = floorRoomBinding.RoomIndex;
			}
		}
		return result;
	}

	private unsafe RawWorldPosition? TryGetRoomCenter(InstanceContentDeepDungeon* dd, int roomIndex)
	{
		if (roomIndex < 0 || !MapPos.TryGetRoomCenter(dd, roomIndex, out var center))
		{
			return null;
		}
		return ToRawPosition(center);
	}

	private int RelativeMilliseconds()
	{
		return (int)Math.Clamp(Environment.TickCount64 - _startedAtMilliseconds, 0L, 2147483647L);
	}

	private static RawWorldPosition ToRawPosition(Vector3 position)
	{
		return new RawWorldPosition(position.X, position.Y, position.Z);
	}
}
