using System;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal sealed class ExitPassageOp : FloorOperation
{
	private enum Stage
	{
		Approach,
		WaitForTransition,
		PushThrough
	}

	private NavigateOp _nav;
	private readonly Func<Vector3?> _repositionAnchor;
	private readonly Vector3 _initialTarget;
	private readonly PassageMovementGuard _movement = new();

	private readonly int _floor;

	private readonly ulong _actorId;

	private readonly int _passageRoom;

	private readonly Func<Vector3?> _walkingTarget;

	private readonly Func<Vector3?> _actorTarget;

	private Stage _stage;

	private float _transitionWaitSeconds;

	private bool _pushCompleted;

	private float _partyWaitSeconds;
	private ushort? _lampState;
	private uint? _lampBaseId;
	internal object WaitEvidence => new { baseId = _lampBaseId, actorId = _actorId, state = _lampState,
		partyWait = _partyWaitSeconds, waiting = WaitingForParty, waitingForLamp = WaitingForLamp,
		stage = _stage.ToString(), actorDistanceXZ = _actorDistance, inTrigger = _insideTrigger,
		replans = _movement.Replans, transferWait = _transitionWaitSeconds, entry = _stage == Stage.WaitForTransition ? _arrivalReason : null };
	private float? _actorDistance;
	private bool _insideTrigger;
	private string _arrivalReason = "none";
	private bool _waitingForLamp;

	internal bool WaitingForParty { get; private set; }
	internal bool WaitingForLamp => WaitingForParty && _waitingForLamp;
	internal string PartyProblem { get; private set; }

	private float _unobservedSeconds;

	private long? _evidenceWhenUnobserved;

	private Vector3 _pushTarget;

	private const int OpPriority = 10;

	private const int MaxNavAttempts = 8;

	private static readonly NavigationRange TriggerRange = HohLanternPolicy.Trigger;
	internal static readonly NavigationRange PartyRange = new(3.5f);
	// A grid step plus the controller's stop tolerance can miss the 0.1m
	// point even when standing well inside the real 1.5m trigger.
	private static readonly NavigationRange PartyCenter = new(0.5f);

	internal override bool ProtectsCommit => _stage != Stage.Approach;

	internal Vector3 Destination => _nav.Destination;

	internal override string Describe()
	{
		return $"room={_passageRoom} ph={_stage} nav={_nav.Attempts}/{_nav.MaxAttempts} dest={_nav.Destination} wait={_transitionWaitSeconds:0.0} unobserved={_unobservedSeconds:0.0} pushed={_pushCompleted} partyWait={_partyWaitSeconds:0.0} waiting={WaitingForParty} baseId={_lampBaseId} actor={_actorId} state={_lampState} pendingLamp={_waitingForLamp} replans={_movement.Replans}";
	}

	internal ExitPassageOp(Vector3 passageDestination, int floor, int passageRoom, Func<Vector3?> repositionAnchor, Func<Vector3?> passageTarget, Func<Vector3?> passageActorTarget, ulong actorId)
		: base(FloorObjectiveKind.EnterPassage, 10, 8)
	{
		_initialTarget = passageDestination;
		_repositionAnchor = repositionAnchor;
		_nav = new NavigateOp(passageDestination, 10, 8, 0.1f, repositionAnchor);
		_floor = floor;
		_passageRoom = passageRoom;
		_walkingTarget = passageTarget;
		_actorTarget = passageActorTarget;
		_actorId = actorId;
	}

	internal override OpStatus Tick(in FloorFacts facts, INativeBoundary native, DateTime now, in OpAuthority authority)
	{
		if (facts.Floor != _floor)
		{
			return OpStatus.Succeeded;
		}
		Vector3 vector = _walkingTarget() ?? _initialTarget;
		bool party = FixedPartyRuntimeBridge.TeamSize > 1;
		_lampState = null;
		_lampBaseId = null;
		_actorDistance = null;
		_insideTrigger = false;
		_waitingForLamp = false;
		Vector3? vector2 = _actorTarget();
		if (_actorId != 0L)
		{
			if (party) vector2 = null; // Require this observation to match our lamp.
			FloorObjectEvidenceSnapshot evidence = facts.Evidence;
			if ((object)evidence != null && evidence.Available)
			{
				foreach (FloorObjectEvidence passageActor in evidence.PassageActors)
				{
					if (passageActor.GameObjectId != _actorId)
					{
						continue;
					}
					_lampState = passageActor.SharedTimelineState;
					_lampBaseId = passageActor.BaseId;
					// A Palace lamp is a valid destination while the party is
					// fighting (16). Start the transfer clock only once ready (4).
					_waitingForLamp = party && passageActor.BaseId == 2007188 && _lampState != 4;
					if (party)
					{
						vector2 = passageActor.Position;
						float distance = NavigationRange.Point.Distance(facts.PlayerPosition, passageActor.Position);
						_actorDistance = float.IsFinite(distance) ? distance : null;
						_insideTrigger = TriggerRange.Contains(facts.PlayerPosition, passageActor.Position);
					}
					if (NativePassageAvailability.IsRemoved(passageActor.BaseId, passageActor.SharedTimelineState))
					{
						Failure = FailureKind.PassageRemoved;
						return OpStatus.Failed;
					}
					if (party && facts.PassageOpen && NativePassageAvailability.IsPendingLamp(passageActor.BaseId, passageActor.SharedTimelineState))
					{
						// Keep the operation, but never press into a state-16 lantern or accrue transfer time.
						_waitingForLamp = WaitingForParty = true;
						_stage = Stage.Approach;
						_transitionWaitSeconds = _unobservedSeconds = 0;
						_evidenceWhenUnobserved = null;
						_pushCompleted = false;
						if (!facts.InCombat && !facts.PlayerDead) _partyWaitSeconds += authority.HeldDt;
						if (_partyWaitSeconds >= 180f)
							PartyProblem = "等待灯笼就绪已超过 3 分钟，出口仍暂时不可用，请检查队伍和传送点状态。";
						Claim = MoveClaim.Hold(Priority);
						return OpStatus.Running;
					}
					if (!NativePassageAvailability.IsAvailable(passageActor.BaseId, passageActor.SharedTimelineState))
					{
						vector2 = null;
					}
					break;
				}
			}
		}
		if (party && facts.PassageOpen && _actorId != 0 && !vector2.HasValue)
		{
			// The driver normally chooses another goal after the observation window.
			// Never push toward stale coordinates if the object table stops refreshing.
			_stage = Stage.Approach;
			_waitingForLamp = WaitingForParty = true;
			_transitionWaitSeconds = 0;
			_pushCompleted = false;
			if (!facts.InCombat && !facts.PlayerDead) _unobservedSeconds += authority.HeldDt;
			if (_unobservedSeconds >= 60f) PartyProblem = "出口物件已消失，等待重新观测超过 60 秒，请检查传送点。";
			Claim = MoveClaim.Hold(Priority);
			return OpStatus.Running;
		}
		Vector3 center = vector2 ?? vector;
		bool near = PartyRange.Contains(facts.PlayerPosition, center);
		bool liveApproach = party && _actorId != 0 && _lampBaseId.HasValue && vector2.HasValue &&
			facts.PassageOpen && !facts.InCombat && !facts.PlayerDead;
		bool inside = liveApproach && _insideTrigger;
		bool waiting = party && near && !facts.InCombat && !facts.PlayerDead
			&& (_waitingForLamp || FixedPartyRuntimeBridge.PassageWaitingForLivingPartyMembers?.Invoke(center) != false);
		if (party && (!vector2.HasValue || facts.InCombat || facts.PlayerDead || !facts.PassageOpen))
		{
			_transitionWaitSeconds = 0f;
			_pushCompleted = false;
			if (_stage == Stage.PushThrough) _stage = Stage.Approach;
		}
		if (vector2.HasValue)
		{
			_unobservedSeconds = 0f;
			_evidenceWhenUnobserved = null;
		}
		WaitingForParty = false;
		if (waiting)
		{
			// Only a continuous interval with everybody present can count
			// towards a failed transfer. Cancel stale push-through attempts.
			_transitionWaitSeconds = 0f;
			_pushCompleted = false;
			_partyWaitSeconds += authority.HeldDt;
			if (_stage == Stage.PushThrough) _stage = Stage.Approach;
			if (_partyWaitSeconds >= 180f)
			{
				WaitingForParty = true;
				PartyProblem = _waitingForLamp
					? "传送点等待超时，请检查队伍战斗状态和灯笼是否就绪。"
					: "等待队友集合已超过 3 分钟，请检查队友位置和战斗状态。";
				Claim = MoveClaim.Hold(Priority);
				return OpStatus.Running;
			}
		}
		switch (_stage)
		{
		case Stage.Approach:
		{
			if (inside && PartyCenter.Contains(facts.PlayerPosition, center))
				return BeginPartyWait(waiting, "near-center");
			if (waiting && vector2.HasValue && FixedPartyRuntimeBridge.LeaderWaitOutside && _partyWaitSeconds < 8f)
			{
				WaitingForParty = true;
				Claim = MoveClaim.Hold(Priority);
				return OpStatus.Running;
			}
			var survey = _lampBaseId == HohLanternPolicy.Lamp ? native.Search?.Lanterns : null;
			bool preferred = !waiting && survey?.IsPreferred(_actorId) == true;
			if ((party || preferred) && _movement.Stalled(facts, native, authority, vector, 0.1f))
			{
				// Prefer centering while moving. Once stalled within the known
				// trigger, let the transfer timer decide instead of abandoning it.
				if (inside) return BeginPartyWait(waiting, "in-trigger-stall");
				if (!preferred) return Replan(native, now, vector);
				survey!.NavigationStalled(_actorId);
				native.CancelMovement();
				Claim = MoveClaim.Hold(Priority);
				return OpStatus.Running;
			}
			_nav.Retarget(vector, 0.1f);
			OpStatus opStatus2 = _nav.Tick(in facts, native, now, in authority);
			if (opStatus2 == OpStatus.Failed)
			{
				if (inside && _nav.Failure == FailureKind.Unreachable)
					return BeginPartyWait(waiting, "in-trigger-path-end");
				if (party && _nav.Failure == FailureKind.Unreachable)
					return Replan(native, now, vector);
				Failure = _nav.Failure;
				return OpStatus.Failed;
			}
			Claim = _nav.Claim;
			if (opStatus2 == OpStatus.Succeeded)
			{
				_arrivalReason = "navigation";
				_stage = Stage.WaitForTransition;
			}
			return OpStatus.Running;
		}
		case Stage.WaitForTransition:
		{
			Vector3 target = vector2 ?? vector;
			if (!TriggerRange.Contains(facts.PlayerPosition, target))
			{
				_stage = Stage.Approach;
				_transitionWaitSeconds = 0f;
				goto case Stage.Approach;
			}
			Claim = MoveClaim.Hold(Priority);
			if (waiting && vector2.HasValue)
			{
				WaitingForParty = true;
				return OpStatus.Running;
			}
			if (!vector2.HasValue)
			{
				FloorObjectEvidenceSnapshot evidence2 = facts.Evidence;
				if ((object)evidence2 == null || !evidence2.Available)
				{
					return OpStatus.Running;
				}
				_evidenceWhenUnobserved.GetValueOrDefault();
				if (!_evidenceWhenUnobserved.HasValue)
				{
					long refreshSequence = evidence2.RefreshSequence;
					_evidenceWhenUnobserved = refreshSequence;
				}
				if (!facts.InCombat && !facts.PlayerDead)
				{
					_unobservedSeconds += authority.HeldDt;
				}
				if (_unobservedSeconds <= 8f || evidence2.RefreshSequence <= _evidenceWhenUnobserved.Value)
				{
					return OpStatus.Running;
				}
				Failure = FailureKind.PassageUnobserved;
				return OpStatus.Failed;
			}
			_unobservedSeconds = 0f;
			_evidenceWhenUnobserved = null;
			if (!facts.InCombat && !facts.PlayerDead)
			{
				_transitionWaitSeconds += authority.HeldDt;
			}
			if (party && !facts.PassageOpen)
			{
				_transitionWaitSeconds = 0f;
				return OpStatus.Running;
			}
			if (_transitionWaitSeconds > (party ? 15f : 8f))
			{
				if (_pushCompleted)
				{
					if (party)
					{
						// Do not blacklist a live lamp and exhaust map search while a
						// party is assembling or the server is confirming transfer.
						PartyProblem = "队伍集合后重新进圈仍未传送，请检查传送点和队员状态。";
						return OpStatus.Running;
					}
					Failure = FailureKind.PassageNoTransfer;
					return OpStatus.Failed;
				}
				Vector3 value = vector2.Value;
				Vector3 value2 = new Vector3(value.X - facts.PlayerPosition.X, 0f, value.Z - facts.PlayerPosition.Z);
				// Leave the 1.5m trigger even with navigation stopping tolerance.
				float step = party ? 2f : 1.5f;
				value2 = (value2.LengthSquared() >= 0.25f ? Vector3.Normalize(value2) : Vector3.UnitZ) * step;
				_pushTarget = new Vector3(value.X, vector.Y, value.Z) + value2;
				_stage = Stage.PushThrough;
			}
			return OpStatus.Running;
		}
		case Stage.PushThrough:
		{
			// The recovery leg has to leave the actual ring, not hit a
			// mathematically exact point outside it. Never shortcut inside.
			if (liveApproach && _actorDistance.HasValue && !_insideTrigger &&
				PartyCenter.Contains(facts.PlayerPosition, _pushTarget))
			{
				_movement.Arrived();
				_stage = Stage.Approach;
				_transitionWaitSeconds = 0f;
				_pushCompleted = true;
				Claim = MoveClaim.Hold(Priority);
				return OpStatus.Running;
			}
			if (party && _movement.Stalled(facts, native, authority, _pushTarget, 0.1f))
				return Replan(native, now, _pushTarget);
			_nav.Retarget(_pushTarget, 0.1f);
			OpStatus opStatus = _nav.Tick(in facts, native, now, in authority);
			if (opStatus == OpStatus.Failed)
			{
				if (party && _nav.Failure == FailureKind.Unreachable)
					return Replan(native, now, _pushTarget);
				Failure = _nav.Failure;
				return OpStatus.Failed;
			}
			Claim = _nav.Claim;
			if (opStatus == OpStatus.Succeeded)
			{
				_stage = Stage.Approach;
				_transitionWaitSeconds = 0f;
				_pushCompleted = true;
			}
			return OpStatus.Running;
		}
		default:
			return OpStatus.Running;
		}
	}

	private OpStatus BeginPartyWait(bool waiting, string reason)
	{
		_stage = Stage.WaitForTransition;
		_arrivalReason = reason;
		WaitingForParty = waiting;
		_transitionWaitSeconds = 0;
		_movement.Arrived();
		Claim = MoveClaim.Hold(Priority);
		return OpStatus.Running;
	}

	private OpStatus Replan(INativeBoundary native, DateTime now, Vector3 destination)
	{
		// A failed path is not evidence that the lamp is invalid.
		native.CancelMovement();
		_nav = new NavigateOp(destination, OpPriority, MaxNavAttempts, 0.1f, _repositionAnchor);
		if (_movement.RegisterFailure())
			PartyProblem = "前往传送点时多次重算路线仍无法移动，请检查角色位置和寻路状态。";
		else if (_movement.Replans == 2 && _stage == Stage.Approach)
			_nav.OnNavFailed(now); // Try the room anchor before approaching again.
		Claim = MoveClaim.Hold(Priority);
		return OpStatus.Running;
	}

	internal override void OnNavFailed(DateTime now)
	{
		_nav.OnNavFailed(now);
	}
}
