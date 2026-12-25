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

	private readonly NavigateOp _nav;

	private readonly int _floor;

	private readonly ulong _actorId;

	private readonly int _passageRoom;

	private readonly Func<Vector3?> _walkingTarget;

	private readonly Func<Vector3?> _actorTarget;

	private Stage _stage;

	private float _transitionWaitSeconds;

	private bool _pushCompleted;

	private bool _partyWaitLogged;

	private float _unobservedSeconds;

	private long? _evidenceWhenUnobserved;

	private Vector3 _pushTarget;

	private const int OpPriority = 10;

	private const int MaxNavAttempts = 8;

	private static readonly NavigationRange TriggerRange = new NavigationRange(1.5f);

	internal override bool ProtectsCommit => _stage != Stage.Approach;

	internal Vector3 Destination => _nav.Destination;

	internal override string Describe()
	{
		return $"room={_passageRoom} ph={_stage} nav={_nav.Attempts}/{_nav.MaxAttempts} dest={_nav.Destination} wait={_transitionWaitSeconds:0.0} unobserved={_unobservedSeconds:0.0} pushed={_pushCompleted}";
	}

	internal ExitPassageOp(Vector3 passageDestination, int floor, int passageRoom, Func<Vector3?> repositionAnchor, Func<Vector3?> passageTarget, Func<Vector3?> passageActorTarget, ulong actorId)
		: base(FloorObjectiveKind.EnterPassage, 10, 8)
	{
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
		Vector3 vector = _walkingTarget() ?? _nav.Destination;
		Vector3? vector2 = _actorTarget();
		if (_actorId != 0L)
		{
			FloorObjectEvidenceSnapshot evidence = facts.Evidence;
			if ((object)evidence != null && evidence.Available)
			{
				foreach (FloorObjectEvidence passageActor in evidence.PassageActors)
				{
					if (passageActor.GameObjectId != _actorId)
					{
						continue;
					}
					if (NativePassageAvailability.IsRemoved(passageActor.BaseId, passageActor.SharedTimelineState))
					{
						Failure = FailureKind.PassageRemoved;
						return OpStatus.Failed;
					}
					if (!NativePassageAvailability.IsAvailable(passageActor.BaseId, passageActor.SharedTimelineState))
					{
						vector2 = null;
					}
					break;
				}
			}
		}
		switch (_stage)
		{
		case Stage.Approach:
		{
			_nav.Retarget(vector, 0.1f);
			OpStatus opStatus2 = _nav.Tick(in facts, native, now, in authority);
			if (opStatus2 == OpStatus.Failed)
			{
				Failure = _nav.Failure;
				return OpStatus.Failed;
			}
			Claim = _nav.Claim;
			if (opStatus2 == OpStatus.Succeeded)
			{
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
			if (FixedPartyRuntimeBridge.PassageWaitingForLivingPartyMembers?.Invoke(target) == true)
			{
				// Fixed-party members still alive elsewhere in the duty are not a
				// navigation failure. Do not accumulate the solo 8s push/fail timer.
				if (!_partyWaitLogged)
				{
					_partyWaitLogged = true;
					SetStatusForLog("fixed-party-passage-wait");
				}
				return OpStatus.Running;
			}
			_partyWaitLogged = false;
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
			if (_transitionWaitSeconds > 8f)
			{
				if (_pushCompleted)
				{
					Failure = FailureKind.PassageNoTransfer;
					return OpStatus.Failed;
				}
				Vector3 value = vector2.Value;
				Vector3 value2 = new Vector3(value.X - facts.PlayerPosition.X, 0f, value.Z - facts.PlayerPosition.Z);
				value2 = ((!(value2.LengthSquared() < 0.25f)) ? (Vector3.Normalize(value2) * 1.5f) : new Vector3(0f, 0f, 1.5f));
				_pushTarget = new Vector3(value.X, vector.Y, value.Z) + value2;
				_stage = Stage.PushThrough;
			}
			return OpStatus.Running;
		}
		case Stage.PushThrough:
		{
			_nav.Retarget(_pushTarget, 0.1f);
			OpStatus opStatus = _nav.Tick(in facts, native, now, in authority);
			if (opStatus == OpStatus.Failed)
			{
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

	private void SetStatusForLog(string reason)
	{
		Service.Log.Info($"[FixedParty] {reason} floor={_floor} room={_passageRoom}");
	}

	internal override void OnNavFailed(DateTime now)
	{
		_nav.OnNavFailed(now);
	}
}
