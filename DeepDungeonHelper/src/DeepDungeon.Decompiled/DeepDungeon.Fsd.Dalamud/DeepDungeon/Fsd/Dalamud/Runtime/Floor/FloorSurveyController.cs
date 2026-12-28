using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Dalamud.Runtime.Search;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed class FloorSurveyController : IDisposable
{
	private readonly record struct TrapWitnessKey(ulong GameObjectId, uint BaseId, int X, int Y, int Z)
	{
		public static TrapWitnessKey From(in FloorObjectEvidence evidence)
		{
			return new TrapWitnessKey(evidence.GameObjectId, evidence.BaseId, (int)MathF.Round(evidence.Position.X * 10f), (int)MathF.Round(evidence.Position.Y * 10f), (int)MathF.Round(evidence.Position.Z * 10f));
		}
	}

	public const int IntuitionResolutionWindowMilliseconds = 1500;

	private const float PassageDispatchExclusionRadius = 3f;

	private readonly long _generation;

	private readonly uint _dungeonId;

	private readonly byte _floor;

	private readonly bool _isNormal;

	private readonly DateTime _readyAtUtc;

	private readonly NormalFloorGraphSnapshot? _normalGraph;

	private readonly FloorObjectEvidenceTracker _objectEvidence;

	private readonly FloorItemExecutor _items;

	private readonly RunContext _ctx;

	private readonly PalantirProvider _palantir = new PalantirProvider();

	private readonly PomanderManager _pomanderManager;

	private readonly ChatWatchers? _chatWatchers;

	private readonly Func<FloorPhase> _getPhase;

	private readonly Func<bool> _readNativeIntuition;

	private readonly Action<string> _setStatus;

	private readonly Action<string, object> RecordReplayEvent;

	private readonly Action<string> RequestPlanRefresh;

	private bool _disposed;

	private bool _nativeIntuitionActive => _readNativeIntuition();

	public FloorEvidenceSession? EvidenceSession { get; private set; }

	private bool SightResearchDispatched { get; set; }

	private bool NaturalRevealInventoryBaselineEstablished { get; set; }

	private int NaturalPreviousSightStock { get; set; }

	private int NaturalPreviousMazerootStock { get; set; }

	private long NaturalPreviousSightLogSequence { get; set; }

	private long NaturalPreviousMazerootLogSequence { get; set; }

	private bool NaturalRevealDispatched { get; set; }

	private SightResearchRevealResource NaturalRevealResource { get; set; }

	private long NaturalSightLogSequenceAtDispatch { get; set; }

	private long NaturalMazerootLogSequenceAtDispatch { get; set; }

	private bool NaturalRevealConfirmed { get; set; }

	private long NaturalRevealConfirmationRefreshSequence { get; set; }

	private long NaturalRevealConfirmationFullScanCount { get; set; }

	private bool NaturalCandidateUniverseResolved { get; set; }

	private RawWorldPosition[] NaturalCandidateUniverse { get; set; } = Array.Empty<RawWorldPosition>();

	private HashSet<TrapWitnessKey> NaturalObservedTrapWitnesses { get; } = new HashSet<TrapWitnessKey>();

	private float NaturalMaximumTrapWitnessDistance { get; set; }

	private bool NaturalJointScanComplete { get; set; }

	public bool NaturalPoisonfruitAttempted { get; private set; }

	public bool NaturalMazerootAttemptedOrAdopted { get; private set; }

	private long InheritedIntuitionArmedAtMilliseconds { get; set; }

	public bool AwaitingInheritedIntuition
	{
		get
		{
			if (InheritedIntuitionArmedAtMilliseconds != 0L)
			{
				return !InheritedIntuitionDecision.HasValue;
			}
			return false;
		}
	}

	private InheritedIntuitionEvidenceKind InheritedIntuitionEvidence { get; set; }

	public InheritedIntuitionResolutionDecision? InheritedIntuitionDecision { get; private set; }

	public FloorSurveyController(long generation, uint dungeonId, byte floor, bool isNormal, DateTime readyAtUtc, NormalFloorGraphSnapshot? graph, FloorObjectEvidenceTracker evidence, FloorItemExecutor items, RunContext context, PomanderManager pomanders, ChatWatchers? watchers, Func<FloorPhase> getPhase, Func<bool> readNativeIntuition, Action<string> setStatus, Action<string, object> record, Action<string> requestRefresh)
	{
		_generation = generation;
		_dungeonId = dungeonId;
		_floor = floor;
		_isNormal = isNormal;
		_readyAtUtc = readyAtUtc;
		_normalGraph = graph;
		_objectEvidence = evidence;
		_items = items;
		_ctx = context;
		_pomanderManager = pomanders;
		_chatWatchers = watchers;
		_getPhase = getPhase;
		_readNativeIntuition = readNativeIntuition;
		_setStatus = setStatus;
		RecordReplayEvent = record;
		RequestPlanRefresh = requestRefresh;
	}

	public bool EntryIncenseWindowOpen()
	{
		if (_isNormal)
		{
			return FarmingItemPolicy.For(_ctx.FarmingPlan?.Mode).AllowsEntryIncense(_getPhase() == FloorPhase.FloorSetup, (DateTime.UtcNow - _readyAtUtc).TotalSeconds);
		}
		return false;
	}

	private bool IsSightUseBlocked()
	{
		return SightUseStateMachine.PreventsAutomaticUse(_chatWatchers?.SightState ?? SightUseState.None);
	}

	public void Dispose()
	{
		_disposed = true;
		EvidenceSession = null;
	}

	public void OpenEvidenceSession(FloorEvidenceSession session)
	{
		EvidenceSession = session;
	}

	public void BeginInheritedIntuition(long observedSince, bool hoardAlreadyObserved)
	{
		InheritedIntuitionArmedAtMilliseconds = observedSince;
		if (hoardAlreadyObserved)
		{
			InheritedIntuitionEvidence = InheritedIntuitionEvidenceKind.HoardPresent;
		}
	}

	public void ObserveConfirmedStone(FloorItemUsePurpose purpose)
	{
		switch (purpose)
		{
		case FloorItemUsePurpose.NaturalPoisonfruit:
			NaturalPoisonfruitAttempted = true;
			_objectEvidence.Invalidate();
			break;
		case FloorItemUsePurpose.NaturalPassageMazeroot:
			NaturalMazerootAttemptedOrAdopted = true;
			_objectEvidence.Invalidate();
			break;
		}
	}

	public void ObserveExhaustedItem(FloorItemUsePurpose purpose)
	{
		switch (purpose)
		{
		case FloorItemUsePurpose.NaturalPoisonfruit:
			NaturalPoisonfruitAttempted = true;
			break;
		case FloorItemUsePurpose.NaturalPassageMazeroot:
			NaturalMazerootAttemptedOrAdopted = true;
			break;
		}
	}

	public void InitializeNaturalInventory()
	{
		if (_isNormal)
		{
			NaturalRevealInventoryBaselineEstablished = true;
			NaturalPreviousSightStock = _pomanderManager.GetCount(1u);
			NaturalPreviousMazerootStock = (DungeonCatalog.SupportsNaturalPtStones(_dungeonId) ? _pomanderManager.GetStoneCount(2) : 0);
		}
	}

	public void ObserveInheritedMessage(bool positive)
	{
		if (InheritedIntuitionArmedAtMilliseconds != 0L && !InheritedIntuitionDecision.HasValue)
		{
			InheritedIntuitionEvidence = (positive ? InheritedIntuitionEvidenceKind.HoardPresent : InheritedIntuitionEvidenceKind.NoHoard);
		}
	}

	public unsafe void ObserveFloorEvidence(InstanceContentDeepDungeon* dd)
	{
		FloorEvidenceSession evidenceSession = EvidenceSession;
		FloorObjectEvidenceSnapshot current = _objectEvidence.Current;
		if (!(current == null))
		{
			int count = _pomanderManager.GetCount(13u);
			int count2 = _pomanderManager.GetCount(1u);
			int num = ((!_items.IsPomanderBlockedForFloor(1u)) ? count2 : 0);
			bool flag = DungeonCatalog.SupportsNaturalPtStones(dd->DeepDungeonId);
			bool flag2 = DeepDungeonFloorItemUsePolicy.CanUsePomanders(dd->DeepDungeonBanId);
			bool mazerootUsableThisFloor = DeepDungeonFloorItemUsePolicy.CanUsePtIncense(dd->DeepDungeonBanId);
			int mazerootStock = (flag ? _pomanderManager.GetStoneCount(2) : 0);
			int num2 = (flag ? _items.GetStoneCountAvailableForFloorUse(2) : 0);
			bool flag3 = current.SightTrapIndicators.Count > 0;
			if (flag3)
			{
				_chatWatchers?.ConfirmSightThisFloor("SightTrapIndicatorObserved");
			}
			ChatWatchers? chatWatchers = _chatWatchers;
			bool sightConfirmed = chatWatchers != null && chatWatchers.SightState == SightUseState.Confirmed;
			ObserveNaturalRevealInventory(count2, mazerootStock);
			TryAdoptExternalNaturalReveal(sightConfirmed);
			TryConfirmNaturalAuthoritativeReveal(flag3);
			evidenceSession?.ObserveEffectStates(_nativeIntuitionActive, count, sightConfirmed, count2, "scheduled-object-evidence-refresh");
			evidenceSession?.ObserveObjectEvidence(dd, current);
			FloorKnowledge? floor = _ctx.Knowledge.Floor;
			int num3;
			if (floor == null || !floor.ChatSaysHoard)
			{
				FloorKnowledge? floor2 = _ctx.Knowledge.Floor;
				num3 = ((floor2 != null && floor2.ChatSaysNoHoard) ? 2 : 0);
			}
			else
			{
				num3 = 1;
			}
			IntuitionFloorResolution intuitionResolution = (IntuitionFloorResolution)num3;
			Vector3? vector = TryResolveNaturalExactHoardPosition(dd, current, out var fromBandedChest);
			bool hasValue = vector.HasValue;
			bool acceptedIncomingEdgeKnown = vector.HasValue && HasAcceptedIncomingEdge(dd, vector.Value);
			SightResearchDecision decision = SightResearchPolicy.Decide(new SightResearchSnapshot(_isNormal && _floor == dd->Floor && _dungeonId == dd->DeepDungeonId, intuitionResolution, hasValue, acceptedIncomingEdgeKnown, IsSightUseBlocked() || !flag2, num, num2, NaturalRevealDispatched, NaturalRevealConfirmed, flag, mazerootUsableThisFloor, fromBandedChest, _pomanderManager.IsActive(1u)));
			int num4 = (decision.ShouldUseMazeroot ? num2 : num);
			evidenceSession?.ObserveResearchDecision(decision, num4, NaturalRevealResource);
			if (decision.ShouldCollectJointScan && vector.HasValue)
			{
				UpdateNaturalJointCapture(dd, current, vector.Value);
			}
			if (decision.ShouldUseReveal && _items.CanAttemptPomanderUse())
			{
				bool dispatched = ((!decision.ShouldUseSight) ? (num2 > 0 && TryUseNaturalMazeroot(dd, "automatic exact-hoard research")) : (_items.IsPomanderAvailableForFloorUse(1u) && _items.TryUsePomander(1u, dd, "automatic exact-hoard research")));
				evidenceSession?.ObserveResearchAction(dispatched, decision.RevealResource, num4);
			}
		}
	}

	private unsafe Vector3? TryResolveNaturalExactHoardPosition(InstanceContentDeepDungeon* dd, FloorObjectEvidenceSnapshot snapshot, out bool fromBandedChest)
	{
		fromBandedChest = false;
		if (snapshot.HoardIndicators.Count > 0)
		{
			return snapshot.HoardIndicators[0].Object.Position;
		}
		Vector3? vector = _ctx.Knowledge.Floor?.ExactHoardPosition;
		if (vector.HasValue)
		{
			return vector.GetValueOrDefault();
		}
		if (!BandedChestLocator.TryFindNearestToPlayer(snapshot, out var position) || !position.HasValue || !IsPalantirCandidatePosition(dd, position.Value))
		{
			return null;
		}
		fromBandedChest = true;
		return position.Value;
	}

	private unsafe bool IsPalantirCandidatePosition(InstanceContentDeepDungeon* dd, Vector3 position)
	{
		IReadOnlyList<int> readOnlyList = _normalGraph?.ReachableRooms;
		if (readOnlyList == null)
		{
			return false;
		}
		int roomIndexForPosition = RoomGraph.GetRoomIndexForPosition(dd, position, readOnlyList, -1);
		if (roomIndexForPosition < 0)
		{
			return false;
		}
		IReadOnlyList<Vector3> candidatePositionsForRoom = _palantir.GetCandidatePositionsForRoom(dd, roomIndexForPosition);
		if (candidatePositionsForRoom == null)
		{
			return false;
		}
		RawWorldPosition left = new RawWorldPosition(position.X, position.Y, position.Z);
		for (int i = 0; i < candidatePositionsForRoom.Count; i++)
		{
			Vector3 vector = candidatePositionsForRoom[i];
			if (RawWorldPosition.CanonicallyEquals(in left, new RawWorldPosition(vector.X, vector.Y, vector.Z)))
			{
				return true;
			}
		}
		return false;
	}

	private unsafe bool HasAcceptedIncomingEdge(InstanceContentDeepDungeon* dd, Vector3 exactHoardPosition)
	{
		DetailedMapCatalog detailedMapCatalog = _ctx?.DetailedMap.Catalog;
		IReadOnlyList<int> readOnlyList = _normalGraph?.ReachableRooms;
		if (detailedMapCatalog == null || readOnlyList == null)
		{
			return false;
		}
		int roomIndexForPosition = RoomGraph.GetRoomIndexForPosition(dd, exactHoardPosition, readOnlyList, -1);
		if (roomIndexForPosition < 0)
		{
			return false;
		}
		RawWorldPosition exactHoardPosition2 = new RawWorldPosition(exactHoardPosition.X, exactHoardPosition.Y, exactHoardPosition.Z);
		return DetailedMapResearchKnowledge.ResolveHoardPredecessor(detailedMapCatalog, dd->ActiveLayoutIndex, roomIndexForPosition, in exactHoardPosition2) != DetailedMapHoardPredecessorKnowledge.Unknown;
	}

	private void ObserveNaturalRevealInventory(int sightStock, int mazerootStock)
	{
		long naturalPreviousSightLogSequence = _chatWatchers?.SightLogSequence ?? 0;
		long naturalPreviousMazerootLogSequence = _chatWatchers?.MazerootLogSequence ?? 0;
		NaturalRevealInventoryDecision naturalRevealInventoryDecision = NaturalRevealInventoryPolicy.Decide(new NaturalRevealInventorySnapshot(NaturalRevealInventoryBaselineEstablished, NaturalPreviousSightStock, NaturalPreviousMazerootStock, sightStock, mazerootStock, NaturalRevealDispatched || NaturalRevealConfirmed || NaturalMazerootAttemptedOrAdopted, DungeonCatalog.SupportsNaturalPtStones(_dungeonId)));
		long naturalPreviousSightLogSequence2 = NaturalPreviousSightLogSequence;
		long naturalPreviousMazerootLogSequence2 = NaturalPreviousMazerootLogSequence;
		NaturalRevealInventoryBaselineEstablished = true;
		NaturalPreviousSightStock = sightStock;
		NaturalPreviousMazerootStock = mazerootStock;
		NaturalPreviousSightLogSequence = naturalPreviousSightLogSequence;
		NaturalPreviousMazerootLogSequence = naturalPreviousMazerootLogSequence;
		if (naturalRevealInventoryDecision.Kind == NaturalRevealInventoryDecisionKind.AdoptExternalPending)
		{
			NaturalRevealDispatched = true;
			NaturalRevealResource = naturalRevealInventoryDecision.Resource;
			if (naturalRevealInventoryDecision.Resource == SightResearchRevealResource.Mazeroot)
			{
				NaturalMazerootAttemptedOrAdopted = true;
			}
			NaturalSightLogSequenceAtDispatch = naturalPreviousSightLogSequence2;
			NaturalMazerootLogSequenceAtDispatch = naturalPreviousMazerootLogSequence2;
			NaturalRevealConfirmed = false;
			NaturalJointScanComplete = false;
			_chatWatchers?.MarkSightAttemptedThisFloor();
			RecordReplayEvent("external-reveal-pending", new
			{
				floor = _floor,
				revealSource = naturalRevealInventoryDecision.Resource.ToString()
			});
		}
	}

	private bool TryConfirmNaturalAuthoritativeReveal(bool sightTrapObserved)
	{
		if (NaturalRevealConfirmed)
		{
			return true;
		}
		if (!NaturalRevealDispatched)
		{
			return false;
		}
		if (!NaturalRevealInventoryPolicy.IsAuthoritativeConfirmation(NaturalRevealResource, (_chatWatchers?.SightLogSequence ?? 0) > NaturalSightLogSequenceAtDispatch, (_chatWatchers?.MazerootLogSequence ?? 0) > NaturalMazerootLogSequenceAtDispatch, sightTrapObserved, DungeonCatalog.SupportsNaturalPtStones(_dungeonId)))
		{
			return false;
		}
		NaturalRevealConfirmed = true;
		NaturalRevealConfirmationRefreshSequence = _objectEvidence.Current?.RefreshSequence ?? _objectEvidence.RefreshCount;
		NaturalRevealConfirmationFullScanCount = _objectEvidence.FullScanCount;
		EvidenceSession?.ObserveResearchAuthoritativeRevealConfirmed();
		return true;
	}

	private void TryAdoptExternalNaturalReveal(bool sightConfirmed)
	{
		if (NaturalRevealDispatched || NaturalRevealConfirmed || NaturalMazerootAttemptedOrAdopted || !sightConfirmed)
		{
			return;
		}
		bool flag = (_chatWatchers?.SightLogSequence ?? 0) > 0;
		bool flag2 = DungeonCatalog.SupportsNaturalPtStones(_dungeonId) && (_chatWatchers?.MazerootLogSequence ?? 0) > 0;
		SightResearchRevealResource sightResearchRevealResource;
		if (flag)
		{
			if (flag2)
			{
				goto IL_006f;
			}
			sightResearchRevealResource = SightResearchRevealResource.Sight;
		}
		else
		{
			if (!flag2)
			{
				goto IL_006f;
			}
			sightResearchRevealResource = SightResearchRevealResource.Mazeroot;
		}
		goto IL_0071;
		IL_006f:
		sightResearchRevealResource = SightResearchRevealResource.None;
		goto IL_0071;
		IL_0071:
		SightResearchRevealResource sightResearchRevealResource2 = sightResearchRevealResource;
		if (sightResearchRevealResource2 != SightResearchRevealResource.None)
		{
			NaturalRevealResource = sightResearchRevealResource2;
			if (sightResearchRevealResource2 == SightResearchRevealResource.Mazeroot)
			{
				NaturalMazerootAttemptedOrAdopted = true;
			}
			NaturalRevealConfirmed = true;
			NaturalRevealConfirmationRefreshSequence = _objectEvidence.Current?.RefreshSequence ?? _objectEvidence.RefreshCount;
			NaturalRevealConfirmationFullScanCount = _objectEvidence.FullScanCount;
			EvidenceSession?.ObserveResearchAuthoritativeRevealConfirmed();
		}
	}

	private unsafe void UpdateNaturalJointCapture(InstanceContentDeepDungeon* dd, FloorObjectEvidenceSnapshot snapshot, Vector3 exactHoardPosition)
	{
		if (NaturalJointScanComplete || !NaturalRevealConfirmed)
		{
			return;
		}
		FloorEvidenceSession? evidenceSession = EvidenceSession;
		if (evidenceSession == null || evidenceSession.Bundle.AcquisitionMode != FloorEvidenceAcquisitionMode.AutomaticCommunitySurvey)
		{
			return;
		}
		Vector3? playerPosition = snapshot.PlayerPosition;
		if (!playerPosition.HasValue)
		{
			return;
		}
		Vector3 valueOrDefault = playerPosition.GetValueOrDefault();
		if (!NaturalCandidateUniverseResolved)
		{
			IReadOnlyList<int> readOnlyList = _normalGraph?.ReachableRooms;
			if (readOnlyList == null)
			{
				return;
			}
			int roomIndexForPosition = RoomGraph.GetRoomIndexForPosition(dd, exactHoardPosition, readOnlyList, -1);
			if (roomIndexForPosition < 0)
			{
				return;
			}
			IReadOnlyList<Vector3> candidatePositionsForRoom = _palantir.GetCandidatePositionsForRoom(dd, roomIndexForPosition);
			if (candidatePositionsForRoom == null || candidatePositionsForRoom.Count == 0)
			{
				return;
			}
			RawWorldPosition[] array = new RawWorldPosition[candidatePositionsForRoom.Count];
			for (int i = 0; i < candidatePositionsForRoom.Count; i++)
			{
				Vector3 vector = candidatePositionsForRoom[i];
				array[i] = new RawWorldPosition(vector.X, vector.Y, vector.Z);
			}
			NaturalCandidateUniverse = array;
			NaturalCandidateUniverseResolved = true;
		}
		for (int j = 0; j < snapshot.SightTrapIndicators.Count; j++)
		{
			FloorObjectEvidence evidence = snapshot.SightTrapIndicators[j];
			if (NaturalObservedTrapWitnesses.Add(TrapWitnessKey.From(in evidence)))
			{
				float num = evidence.Position.X - valueOrDefault.X;
				float num2 = evidence.Position.Z - valueOrDefault.Z;
				NaturalMaximumTrapWitnessDistance = MathF.Max(NaturalMaximumTrapWitnessDistance, MathF.Sqrt(num * num + num2 * num2));
			}
		}
		float provenTrapLoadSafeRadius = SightResearchPolicy.GetProvenTrapLoadSafeRadius(NaturalMaximumTrapWitnessDistance);
		bool flag = NaturalObservedTrapWitnesses.Count > 0 && provenTrapLoadSafeRadius > 0f;
		RawWorldPosition playerPosition2 = new RawWorldPosition(valueOrDefault.X, valueOrDefault.Y, valueOrDefault.Z);
		bool flag2 = flag && SightResearchPolicy.AreAllCandidatesCovered(in playerPosition2, NaturalCandidateUniverse, provenTrapLoadSafeRadius);
		if (snapshot.Available && snapshot.RefreshSequence > NaturalRevealConfirmationRefreshSequence && _objectEvidence.FullScanCount > NaturalRevealConfirmationFullScanCount && flag && flag2)
		{
			NaturalJointScanComplete = true;
			EvidenceSession?.ObserveResearchJointScanComplete();
			RecordReplayEvent("natural-joint-scan-complete", new
			{
				floor = dd->Floor,
				revealSource = NaturalRevealResource.ToString(),
				safeRadius = provenTrapLoadSafeRadius,
				candidateCount = NaturalCandidateUniverse.Length
			});
		}
	}

	private void RegisterNaturalRevealDispatch(SightResearchRevealResource resource, long sightLogSequenceBeforeDispatch, long mazerootLogSequenceBeforeDispatch)
	{
		switch (resource)
		{
		case SightResearchRevealResource.Mazeroot:
			if (!DungeonCatalog.SupportsNaturalPtStones(_dungeonId))
			{
				return;
			}
			break;
		case SightResearchRevealResource.None:
			return;
		}
		NaturalRevealDispatched = true;
		NaturalRevealResource = resource;
		if (resource == SightResearchRevealResource.Mazeroot)
		{
			NaturalMazerootAttemptedOrAdopted = true;
		}
		NaturalSightLogSequenceAtDispatch = sightLogSequenceBeforeDispatch;
		NaturalMazerootLogSequenceAtDispatch = mazerootLogSequenceBeforeDispatch;
		NaturalRevealConfirmed = false;
		NaturalJointScanComplete = false;
		_objectEvidence.Invalidate();
	}

	public unsafe bool TryUseNaturalMazeroot(InstanceContentDeepDungeon* dd, string reason)
	{
		if (!DungeonCatalog.SupportsNaturalPtStones(dd->DeepDungeonId) || !DeepDungeonFloorItemUsePolicy.CanUsePtIncense(dd->DeepDungeonBanId) || !_items.CanAttemptPomanderUse() || _disposed || !EntryIncenseWindowOpen() || NaturalPoisonfruitAttempted || _items.GetStoneCountAvailableForFloorUse(2) <= 0)
		{
			return false;
		}
		if (!CanDispatchNaturalPassageOpeningStoneSafely(dd))
		{
			_setStatus("Waiting to use 敏慧 safely away from the passage");
			return false;
		}
		return _items.TryDispatchFloorStone(2, dd, reason, FloorItemUsePurpose.NaturalReveal);
	}

	internal unsafe bool CanDispatchNaturalPassageOpeningStoneSafely(InstanceContentDeepDungeon* dd)
	{
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null)
		{
			return false;
		}
		FloorObjectEvidenceSnapshot current = _objectEvidence.Current;
		int localPlayerRoomIndex = RoomGraph.GetLocalPlayerRoomIndex(dd);
		int passageRoomIndex = RoomGraph.GetPassageRoomIndex(dd);
		bool num = localPlayerRoomIndex >= 0 && passageRoomIndex >= 0;
		Vector3 dest = default;
		bool flag = (object)current != null && current.Available && PassageLocator.TryGetPassageActorPosition(current, out dest);
		float num2 = (flag ? Vector3.DistanceSquared(localPlayer.Position, dest) : 0f);
		if (!num || localPlayerRoomIndex == passageRoomIndex)
		{
			if (flag)
			{
				return num2 >= 9f;
			}
			return false;
		}
		return true;
	}

	public unsafe bool TryUseNaturalPassageAcceleration(InstanceContentDeepDungeon* dd)
	{
		if (DungeonCatalog.SupportsNaturalPtStones(dd->DeepDungeonId) && DeepDungeonFloorItemUsePolicy.CanUsePtIncense(dd->DeepDungeonBanId) && EntryIncenseWindowOpen())
		{
			RunContext ctx = _ctx;
			if (ctx == null || !ctx.Duty.PassageOpen)
			{
				int stoneCountAvailableForFloorUse = _items.GetStoneCountAvailableForFloorUse(1);
				int stoneCountAvailableForFloorUse2 = _items.GetStoneCountAvailableForFloorUse(2);
				bool flag = _items.CanAttemptPomanderUse();
				bool passageDispatchSafe = flag && CanDispatchNaturalPassageOpeningStoneSafely(dd);
				return NaturalPassageAccelerationPolicy.Decide(new NaturalPassageAccelerationSnapshot(EntryIncenseWindowOpen(), _ctx?.Duty.PassageOpen ?? false, stoneCountAvailableForFloorUse, NaturalPoisonfruitAttempted, stoneCountAvailableForFloorUse2, NaturalMazerootAttemptedOrAdopted, flag, passageDispatchSafe, DungeonCatalog.SupportsNaturalPtStones(dd->DeepDungeonId), DeepDungeonFloorItemUsePolicy.CanUsePtIncense(dd->DeepDungeonBanId))) switch
				{
					NaturalPassageAccelerationAction.DispatchMazeroot => TryUseNaturalPassageMazeroot(dd, "ordinary passage acceleration fallback"), 
					NaturalPassageAccelerationAction.DispatchPoisonfruit => _items.TryDispatchFloorStone(1, dd, "ordinary passage acceleration", FloorItemUsePurpose.NaturalPoisonfruit), 
					_ => false, 
				};
			}
		}
		return false;
	}

	private unsafe bool TryUseNaturalPassageMazeroot(InstanceContentDeepDungeon* dd, string reason)
	{
		if (NaturalMazerootAttemptedOrAdopted || !DungeonCatalog.SupportsNaturalPtStones(dd->DeepDungeonId) || !DeepDungeonFloorItemUsePolicy.CanUsePtIncense(dd->DeepDungeonBanId) || !_items.CanAttemptPomanderUse() || _disposed || !EntryIncenseWindowOpen() || NaturalPoisonfruitAttempted || _items.GetStoneCountAvailableForFloorUse(2) <= 0)
		{
			return false;
		}
		if (!CanDispatchNaturalPassageOpeningStoneSafely(dd))
		{
			_setStatus("Waiting to use passage accelerator safely away from the passage");
			return false;
		}
		return _items.TryDispatchFloorStone(2, dd, reason, FloorItemUsePurpose.NaturalPassageMazeroot);
	}

	public void CancelInheritedObservation()
	{
		InheritedIntuitionArmedAtMilliseconds = 0L;
	}

	public void ResolveInheritedIntuition()
	{
		if (!_isNormal || _disposed || InheritedIntuitionArmedAtMilliseconds == 0L || InheritedIntuitionDecision.HasValue)
		{
			return;
		}
		int elapsedMilliseconds = (int)Math.Clamp(Environment.TickCount64 - InheritedIntuitionArmedAtMilliseconds, 0L, 2147483647L);
		InheritedIntuitionResolutionDecision value = InheritedIntuitionResolutionPlanner.Decide(InheritedIntuitionEvidence, elapsedMilliseconds, 1500);
		if (value.Terminal)
		{
			InheritedIntuitionDecision = value;
			EvidenceSession?.ObserveInheritedIntuitionResolution(value.Source, value.ElapsedMilliseconds, 1500);
			if (value.NoHoard)
			{
				_ctx.Knowledge.Floor?.MarkInheritedNoHoard();
				RequestPlanRefresh("inherited-no-hoard-inferred");
			}
			else if (value.HoardPresent)
			{
				_objectEvidence.Invalidate();
				RequestPlanRefresh("inherited-hoard-present");
			}
			else if (value.IsError)
			{
				Service.Log.Error($"[FloorPhase] Inherited Intuition protocol anomaly on floor {_floor}: {value.Source}.");
			}
			RecordReplayEvent("inherited-intuition-resolved", new
			{
				floor = _floor,
				floorGeneration = _generation,
				dungeonId = _dungeonId,
				source = value.Source.ToString(),
				HoardPresent = value.HoardPresent,
				NoHoard = value.NoHoard,
				IsError = value.IsError,
				ElapsedMilliseconds = value.ElapsedMilliseconds,
				windowMilliseconds = 1500
			});
		}
	}

	public void ApplyConfirmedNaturalReveal(PendingFloorItemUse pending, SightResearchRevealResource resource)
	{
		SightResearchDispatched = true;
		RegisterNaturalRevealDispatch(resource, pending.SightLogSequenceBeforeDispatch, pending.MazerootLogSequenceBeforeDispatch);
	}
}
