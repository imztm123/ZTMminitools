// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Dalamud.moveHelper;
using System.Collections.Generic;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal sealed class CoordPipeline
{
	private readonly FloorObservation _obs = new FloorObservation();

	private readonly MovementArbiter _arbiter = new MovementArbiter();

	private Vector3? _idleAnchor;

	private readonly EncounterDriver _encounter = new EncounterDriver();

	private readonly List<(FloorOperation op, MoveClaim claim)> _claims = new List<(FloorOperation, MoveClaim)>(8);

	private readonly Action<string, object> _record;

	private readonly Func<bool>? _hoardMode;

	private readonly Func<Vector3, Vector3, ChestOffsetRaiseGateResult>? _evaluateChestOffsetRaise;

	private readonly CoordTickThrottle _coordTickThrottle = new CoordTickThrottle();

	private FloorOperation? _objectiveOp;

	private DateTime _lastTickUtc = DateTime.MinValue;

	private float _lastDt;

	private FloorOperation? _lastWinner;

	private readonly HashSet<FloorOperation> _lastMasked = new HashSet<FloorOperation>(4);

	private float _objectiveMaskedSec;

	private int _lastFloor = -1;

	private INativeBoundary? _lastBoundary;

	private SiteWorkToken _boundToken;

	private ObjectiveSite? _boundSite;

	private readonly Dictionary<SiteWorkToken, FloorOperation> _workOperations = new Dictionary<SiteWorkToken, FloorOperation>();

	private FloorFacts _lastFacts;

	private FloorObjectiveKind _selectedObjective;

	internal ExitPassageOp PassageOperation => _objectiveOp as ExitPassageOp;

	internal string PassageProblem => PassageOperation?.PartyProblem ?? (_objectiveOp as SiteWorkOp)?.PassageProblem;

	internal bool ChestInteractionProtected => _objectiveOp is OpenChestOp openChest && openChest.ProtectsCommit;

	internal FloorObjectiveKind CurrentObjective => _objectiveOp?.Objective ?? FloorObjectiveKind.None;

	internal bool HasObjectiveOperation => _objectiveOp != null;

	internal FloorObjectiveKind SelectedObjective => _selectedObjective;

	internal string? SprintTask => (_lastWinner ?? _objectiveOp ?? _encounter.Current)?.GetType().Name;

	internal OpenChestOp? ActiveChestOp => _objectiveOp as OpenChestOp;

	internal ChestInteractionAttempt? ActiveChestAttempt => _objectiveOp?.ActiveChestAttempt;

	internal string MovementOwner => _lastWinner?.Describe() ?? "none";

	internal FloorOperation? CurrentEncounterOp => _encounter.Current;

	internal OpStatus EncounterStatus => _encounter.LastReported;

	internal ulong EncounterId => _encounter.EncounterId;

	internal CoordPipeline(Action<string, object> recordEvent, Func<bool>? hoardMode = null, Func<Vector3, Vector3, ChestOffsetRaiseGateResult>? evaluateChestOffsetRaise = null)
	{
		_record = recordEvent;
		_hoardMode = hoardMode;
		_evaluateChestOffsetRaise = evaluateChestOffsetRaise;
	}

	internal bool Handles(bool isBossFloor, bool isTerminalFloor)
	{
		if (!isBossFloor)
		{
			return !isTerminalFloor;
		}
		return false;
	}

	internal void Tick(int floor, int rawRoomIndex, DateTime now, Vector3 playerPos, bool inCombat, bool playerDead, bool passageOpen, bool planForHazards, Vector3? passageDestination, Vector3? passageRoomCenter, int passageRoomIndex, FloorObjectEvidenceSnapshot? evidence, INativeBoundary native, Vector3? passageActorPosition = null)
	{
		_lastBoundary = native;
		if (floor != _lastFloor)
		{
			bool flag = _objectiveOp != null && !string.IsNullOrEmpty(_boundToken.Key) && _workOperations.TryGetValue(_boundToken, out FloorOperation value) && value == _objectiveOp;
			foreach (FloorOperation value2 in _workOperations.Values)
			{
				value2.OnPermanentRetire();
			}
			_workOperations.Clear();
			if (!flag)
			{
				_objectiveOp?.OnRetired();
			}
			_objectiveOp = null;
			_boundToken = default;
			_boundSite = null;
			_claims.Clear();
			_lastWinner = null;
			_lastMasked.Clear();
			_objectiveMaskedSec = 0f;
			_idleAnchor = null;
			_coordTickThrottle.Reset();
			_lastFloor = floor;
		}
		FloorFacts facts = (_lastFacts = _obs.Assemble(floor, rawRoomIndex, now, playerPos, inCombat, playerDead, passageOpen, evidence, passageDestination, passageRoomCenter, passageRoomIndex, passageActorPosition));
		float num = ((_lastTickUtc == DateTime.MinValue) ? 0f : Math.Clamp((float)(now - _lastTickUtc).TotalSeconds, 0f, 0.5f));
		_lastTickUtc = now;
		_claims.Clear();
		SiteSearchBoundary search = native.Search;
		if (search != null)
		{
			EnsureWorkOp(search, in facts);
		}
		_selectedObjective = _objectiveOp?.Objective ?? FloorObjectiveKind.None;
		bool commitProtected = false;
		if (_objectiveOp != null)
		{
			OpStatus opStatus = _objectiveOp.Tick(in facts, native, now, AuthorityFor(_objectiveOp));
			if (opStatus == OpStatus.Running)
			{
				commitProtected = _objectiveOp.ProtectsCommit;
				_claims.Add((_objectiveOp, _objectiveOp.Claim));
			}
			else
			{
				RetireObjectiveOp(opStatus, native);
			}
		}
		SiteSearchBoundary search2 = native.Search;
		if (search2 != null)
		{
			search2.CommitProtected = commitProtected;
		}
		FloorOperation floorOperation = _arbiter.Resolve(_claims);
		NavResult navResult = ExecuteFloorMovement(native, floorOperation?.Claim.Verb, planForHazards && !playerDead, playerPos);
		NavOutcome outcome = navResult.Outcome;
		if (outcome == NavOutcome.Arrived && floorOperation?.Claim.Verb is ChestTargetVerb)
		{
			floorOperation.OnNavArrived();
		}
		Action<string, object> record;
		string op;
		string dest;
		string? reason;
		string pos;
		object head2;
		if (outcome == NavOutcome.Failed || outcome == NavOutcome.Unreachable)
		{
			if (outcome == NavOutcome.Failed)
			{
				if (floorOperation is SiteWorkOp { SiteKind: ObjectiveSiteKind.Candidate } probe && native.LastNavFailure == HoardApproach.Blocked)
					probe.OnNoProbeStand(now);
				else
					floorOperation?.OnNavFailed(now);
			}
			record = _record;
			op = floorOperation?.GetType().Name;
			dest = ((floorOperation?.Claim.Verb is GoToVerb goToVerb) ? $"{goToVerb.Dest.X:0.0},{goToVerb.Dest.Z:0.0}" : floorOperation?.Claim.Verb?.GetType().Name);
			reason = ((outcome == NavOutcome.Unreachable) ? "region-unreachable" : native.LastNavFailure);
			pos = $"{facts.PlayerPosition.X:0.0},{facts.PlayerPosition.Z:0.0}";
			SiteSearchBoundary search3 = native.Search;
			if (search3 != null)
			{
				ObjectiveSite? head = search3.Head;
				if (head.HasValue)
				{
					ObjectiveSite valueOrDefault = head.GetValueOrDefault();
					head2 = $"{valueOrDefault.Kind}:{valueOrDefault.Key} @{valueOrDefault.Position.X:0.0},{valueOrDefault.Position.Z:0.0}";
					goto IL_048b;
				}
			}
			head2 = null;
			goto IL_048b;
		}
		goto IL_0495;
		IL_0495:
		NavigationRegionExhaustion exhaustion = navResult.Exhaustion;
		if (exhaustion != null && floorOperation is OpenChestOp openChestOp)
		{
			if (!openChestOp.OnNavUnreachable(exhaustion, now, native, facts.InCombat, facts.PlayerDead))
			{
				RetireObjectiveOp(OpStatus.Failed, native);
			}
		}
		_lastWinner = floorOperation;
		_lastDt = num;
		_lastMasked.Clear();
		foreach (var (floorOperation2, moveClaim) in _claims)
		{
			if (floorOperation2 != floorOperation && moveClaim.Verb != null)
			{
				_lastMasked.Add(floorOperation2);
			}
		}
		if (_objectiveOp != null && _lastMasked.Contains(_objectiveOp))
		{
			_objectiveMaskedSec += num;
		}
		Action<string, object> record2 = _record;
		string objective = _selectedObjective.ToString();
		string op2 = _objectiveOp?.GetType().Name;
		string opState = _objectiveOp?.Describe();
		string pos2 = $"{facts.PlayerPosition.X:0.0},{facts.PlayerPosition.Z:0.0}";
		SiteSearchBoundary search4 = native.Search;
		object head3;
		if (search4 != null)
		{
			ObjectiveSite? head = search4.Head;
			if (head.HasValue)
			{
				ObjectiveSite valueOrDefault2 = head.GetValueOrDefault();
				head3 = $"{valueOrDefault2.Kind}:{valueOrDefault2.Key} @{valueOrDefault2.Position.X:0.0},{valueOrDefault2.Position.Z:0.0} d={Vector3.Distance(facts.PlayerPosition, valueOrDefault2.Position):0.0}";
				goto IL_06d8;
			}
		}
		head3 = null;
		goto IL_06d8;
		IL_06d8:
		string headText = head3 as string;
		string stateKey = CoordTickThrottle.BuildStateKey(
			floor,
			facts.RoomIndex,
			objective,
			op2,
			native.LastNavFailure,
			inCombat,
			planForHazards,
			opState,
			headText);
		if (_coordTickThrottle.ShouldWrite(now, stateKey, facts.PlayerPosition))
		{
			record2("coord-tick", new
			{
				floor = floor,
				objective = objective,
				op = op2,
				opState = opState,
				pos = pos2,
				head = headText,
				movementCommand = floorOperation?.Claim.Verb?.GetType().Name,
				movementOutcome = outcome.ToString(),
				partySize = FixedPartyRuntimeBridge.TeamSize,
				leaderWaitOutside = FixedPartyRuntimeBridge.LeaderWaitOutside,
				passage = PassageOperation?.WaitEvidence,
				waitingForUnlock = search?.WaitingForUnlock == true,
				navFailure = native.LastNavFailure,
				mechanicEngaged = planForHazards,
				maskedSec = _objectiveMaskedSec,
				room = facts.RoomIndex,
				inCombat = inCombat
			});
		}
		return;
		IL_048b:
		record("nav-fail", new
		{
			op = op,
			dest = dest,
			reason = reason,
			pos = pos,
			head = (string)head2,
			playerY = Service.LocalPlayer?.Position.Y,
			currentYOffset = CombatPositionNavigation.CurrentYOffset,
			navmeshReady = VNav.NavmeshReady()
		});
		goto IL_0495;
		OpAuthority AuthorityFor(FloorOperation? floorOperation3)
		{
			return new OpAuthority(floorOperation3 != null && _lastWinner == floorOperation3, (floorOperation3 != null && _lastWinner == floorOperation3) ? _lastDt : 0f, (floorOperation3 != null && _lastMasked.Contains(floorOperation3)) ? _lastDt : 0f);
		}
	}

	internal NavResult ExecuteFloorMovement(INativeBoundary native, IClaimVerb? verb, bool planForHazards, Vector3 playerPos)
	{
		if (planForHazards && (verb == null || verb is HoldVerb))
		{
			_idleAnchor.GetValueOrDefault();
			if (!_idleAnchor.HasValue)
			{
				_idleAnchor = playerPos;
			}
			return new NavResult(native.Navigate(_idleAnchor.Value, 0.1f));
		}
		_idleAnchor = null;
		return native.Execute(verb);
	}

	internal void TickEncounter(int floor, int rawRoomIndex, DateTime now, Vector3 playerPos, bool inCombat, bool playerDead, EncounterPlanningSnapshot? snapshot, FloorObjectEvidenceSnapshot? evidence, INativeBoundary native)
	{
		FloorFacts facts = (_lastFacts = _obs.Assemble(floor, rawRoomIndex, now, playerPos, inCombat, playerDead, passageOpen: false, evidence));
		_lastBoundary = native;
		float lastDt = ((_lastTickUtc == DateTime.MinValue) ? 0f : Math.Clamp((float)(now - _lastTickUtc).TotalSeconds, 0f, 0.5f));
		_lastTickUtc = now;
		EngageBossOp engageBossOp = _encounter.EnsureOp(snapshot, out var newIdentity) as EngageBossOp;
		if (newIdentity)
		{
			native.CancelMovement();
		}
		engageBossOp?.Observe(snapshot);
		OpAuthority authority = new OpAuthority(engageBossOp != null && _lastWinner == engageBossOp, (engageBossOp != null && _lastWinner == engageBossOp) ? _lastDt : 0f, (engageBossOp != null && _lastMasked.Contains(engageBossOp)) ? _lastDt : 0f);
		OpStatus opStatus = engageBossOp?.Tick(in facts, native, now, in authority) ?? OpStatus.Running;
		if (_encounter.Observe(opStatus))
		{
			_record("coord-encounter-state", new
			{
				encounter = _encounter.EncounterId,
				status = opStatus.ToString(),
				navFailure = native.LastNavFailure
			});
		}
		_claims.Clear();
		if (engageBossOp != null && opStatus == OpStatus.Running && engageBossOp.Claim.Verb != null)
		{
			_claims.Add((engageBossOp, engageBossOp.Claim));
		}
		FloorOperation floorOperation = (_lastWinner = _arbiter.Resolve(_claims));
		_lastMasked.Clear();
		if (engageBossOp != null && floorOperation != engageBossOp && engageBossOp.Claim.Verb != null)
		{
			_lastMasked.Add(engageBossOp);
		}
		if (native.Execute(floorOperation?.Claim.Verb).Outcome == NavOutcome.Failed)
		{
			floorOperation?.OnNavFailed(now);
		}
		_lastDt = lastDt;
	}

	internal void SuspendEncounter()
	{
		_claims.Clear();
		_lastWinner = null;
		_lastMasked.Clear();
		_lastDt = 0f;
		_lastTickUtc = DateTime.MinValue;
		_encounter.Current?.OnSuspended();
	}

	internal void RetireEncounter()
	{
		if (_encounter.Current != null)
		{
			SuspendEncounter();
		}
		_encounter.Retire();
	}

    internal void ParkForRevival()
    {
        _objectiveOp?.OnSuspended();
        _objectiveOp=null;
        _boundSite=null;
        _boundToken=default;
        _selectedObjective=FloorObjectiveKind.None;
        _lastWinner=null;
        _claims.Clear();
        _lastMasked.Clear();
        _objectiveMaskedSec=0;
        _lastTickUtc=DateTime.MinValue;
        _idleAnchor=null;
        _coordTickThrottle.Reset();
    }

	private void EnsureWorkOp(SiteSearchBoundary sb, in FloorFacts facts)
	{
		// A silver chest can disappear from the route for a few frames while a
		// demiclone is summoned. Keep the bounded retry attached to that chest.
		if (_objectiveOp is OpenChestOp { ActiveChestAttempt: { NeedsCapacityRetry: true, EntityId: not 0 } }
			&& !facts.PlayerDead) return;
		ObjectiveSite? head = sb.Head;
		SiteWorkToken headToken = sb.HeadToken;
		if (!head.HasValue || headToken.Key.Length == 0)
		{
			if (_objectiveOp != null)
			{
				_objectiveOp.OnSuspended();
				_objectiveOp = null;
			}
			_boundToken = default;
			_boundSite = null;
			sb.CommitProtected = false;
			return;
		}
		if (_objectiveOp != null && _boundToken == headToken && _boundSite?.Kind == head.Value.Kind)
		{
			sb.CommitProtected = _objectiveOp.ProtectsCommit;
			return;
		}
		if (_objectiveOp != null)
		{
			_objectiveOp.OnSuspended();
			_objectiveOp = null;
			_lastBoundary?.CancelMovement();
		}
		_objectiveMaskedSec = 0f;
		if (!_workOperations.TryGetValue(headToken, out FloorOperation value) || value == null)
		{
			value = head.Value.Kind switch
			{
				ObjectiveSiteKind.ConfirmedChest => (FloorOperation)new OpenChestOp(new ChestInteractionTarget(head.Value.Position, head.Value.Chest), headToken, head.Value.Chest == FloorChestKind.Banded ? 1 : 6, sb.TakeChestOvercapObservation(headToken.Key), sb.GetHoardChestRetryEntry(head.Value), _hoardMode, _record, () => sb.IsHoardTarget(head.Value), evaluateChestOffsetRaise: _evaluateChestOffsetRaise), 
				ObjectiveSiteKind.Passage => new ExitPassageOp(facts.PassageDestination ?? head.Value.Position, facts.Floor, (facts.PassageRoomIndex >= 0) ? facts.PassageRoomIndex : head.Value.RoomIndex, () => _lastFacts.PassageRoomCenter, () => _lastFacts.PassageDestination, () => _lastFacts.PassageActorPosition, head.Value.ActorId), 
				ObjectiveSiteKind.Quota => new ChaseMobsOp(FloorObjectiveKind.FinishCombatBeforePassage, _record),
				_ => new SiteWorkOp(head.Value, headToken, () => sb.KnowledgeHoardAcquired), 
			};
			_workOperations[headToken] = value;
		}
		_objectiveOp = value;
		_objectiveOp.OnResumed(DateTime.UtcNow);
		_boundToken = headToken;
		_boundSite = head;
		sb.CommitProtected = _objectiveOp?.ProtectsCommit ?? false;
	}

	internal void Reset()
	{
		bool flag = _objectiveOp != null && !string.IsNullOrEmpty(_boundToken.Key) && _workOperations.TryGetValue(_boundToken, out FloorOperation value) && value == _objectiveOp;
		foreach (FloorOperation value2 in _workOperations.Values)
		{
			value2.OnPermanentRetire();
		}
		_workOperations.Clear();
		if (!flag)
		{
			_objectiveOp?.OnRetired();
		}
		_objectiveOp = null;
		_boundToken = default;
		_boundSite = null;
		_claims.Clear();
		_lastWinner = null;
		_lastMasked.Clear();
		_objectiveMaskedSec = 0f;
		_coordTickThrottle.Reset();
		_lastTickUtc = DateTime.MinValue;
		_encounter.Retire();
		_lastBoundary?.CancelMovement();
	}

	private void RetireObjectiveOp(OpStatus status, INativeBoundary? native)
	{
		if(_objectiveOp?.ActiveChestAttempt is { Gold: { } receipt } attempt && receipt.IsOwner(attempt))
            receipt.Report("end-"+status);
        SiteWorkToken boundToken = _boundToken;
		INativeBoundary nativeBoundary = native ?? _lastBoundary;
		if (!string.IsNullOrEmpty(_boundToken.Key))
		{
			SiteSearchBoundary siteSearchBoundary = nativeBoundary?.Search;
			if (siteSearchBoundary != null && _boundSite.HasValue)
			{
				ObjectiveSite site = _boundSite.GetValueOrDefault();
				SiteWorkOutcome siteWorkOutcome = status switch
				{
					OpStatus.Succeeded => SiteWorkOutcome.Completed, 
					OpStatus.Failed => SiteWorkOutcome.Failed, 
					OpStatus.PolicySkipped => SiteWorkOutcome.PolicySkipped, 
					_ => SiteWorkOutcome.Cancelled, 
				};
				HoardInterruptionFlags interruptionFlags = (_objectiveOp as OpenChestOp)?.LastInterruptionFlags ?? HoardInterruptionFlags.None;
				siteSearchBoundary.ReportWorkOutcome(_boundToken, site, siteWorkOutcome, _objectiveOp?.Failure, _objectiveOp?.ActiveChestAttempt, (_objectiveOp as OpenChestOp)?.Exhaustion, interruptionFlags);
			}
		}
		if (!string.IsNullOrEmpty(_boundToken.Key))
		{
			_workOperations.Remove(_boundToken);
		}
		_boundToken = default;
		_boundSite = null;
		_record("coord-op-retired", new
		{
			op = _objectiveOp?.GetType().Name,
			objective = _objectiveOp?.Objective.ToString(),
			status = status.ToString(),
			failure = _objectiveOp?.Failure?.ToString(),
			attempts = _objectiveOp?.Attempts,
			key = boundToken.Key,
			attempt = boundToken.Attempt,
			state = _objectiveOp?.Describe(),
			interactionCalls = _objectiveOp?.ActiveChestAttempt?.InteractionCallCount,
			nativeDispatches = _objectiveOp?.ActiveChestAttempt?.NativeDispatchCount,
			lastNativeReturn = _objectiveOp?.ActiveChestAttempt?.LastNativeReturn,
			lastInteractionRejection = _objectiveOp?.ActiveChestAttempt?.LastRejectionReason
		});
		_objectiveOp?.OnRetired();
		_objectiveOp = null;
	}
}
