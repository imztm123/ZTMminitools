// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-22.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal sealed class OpenChestOp : FloorOperation
{
	private const int OpPriority = 10;

	private const float MissingDistanceLimit = 10f;

	private readonly ChestInteractionTarget _waypoint;

	private readonly ChestInteractionAttempt _attempt;

	private readonly HoardChestRetryEntry? _hoardChest;

	private readonly NavigateOp _waypointNav;

	private NavigateOp? _unreachableFallbackNav;

	private DateTime _unreachableFallbackStartedAtUtc;

	private bool _unreachableFallbackUsed;

	private float _lastObservedChestRange = 2f;

	private Vector3? _lastObservedChestPosition;

	private DateTime _missingSince;

	private DateTime _pauseStartedAtUtc;

	private long _missingEvidenceSequence;

	private ChestTargetVerb? _arrived;

	private DateTime _preWaitSince;

	private DateTime _openWaitSince;

	private DateTime _awaySince;

	private DateTime _lastFailure;

	private float _approachSeconds;

	internal SiteWorkToken Token { get; }

	internal ChestInteractionTarget Waypoint => _waypoint;

	internal override ChestInteractionAttempt? ActiveChestAttempt => _attempt;

	internal NavigationRegionExhaustion? Exhaustion { get; private set; }

	internal HoardInterruptionFlags LastInterruptionFlags { get; private set; }

	internal override bool ProtectsCommit
	{
		get
		{
			if (_pauseStartedAtUtc != default(DateTime))
			{
				return false;
			}
			if (!Failure.HasValue)
			{
				if (!(_attempt.InteractionStartedAtUtc != default(DateTime)) && !(_preWaitSince != default(DateTime)))
				{
					return _openWaitSince != default(DateTime);
				}
				return true;
			}
			return false;
		}
	}

	internal OpenChestOp(ChestInteractionTarget waypoint, SiteWorkToken token = default(SiteWorkToken), int maxAttempts = 6, ChestInteractionAttempt? overcap = null, HoardChestRetryEntry? hoardChest = null)
		: base(FloorObjectiveKind.OpenVisibleBandedChest, 10, maxAttempts)
	{
		_waypoint = waypoint;
		Token = token;
		_hoardChest = hoardChest;
		_hoardChest?.ReopenIfCancelled();
		_attempt = new ChestInteractionAttempt(waypoint)
		{
			PendingGoldOvercapSlotIndex = overcap?.PendingGoldOvercapSlotIndex,
			PendingSilverOvercapStoneRowId = overcap?.PendingSilverOvercapStoneRowId
		};
		_waypointNav = new NavigateOp(waypoint.Position, 10, maxAttempts);
	}

	internal override void OnNavArrived()
	{
		_arrived = Claim.Verb as ChestTargetVerb?;
	}

	internal override void OnPreempted()
	{
		_arrived = null;
		_hoardChest?.MarkInactive();
	}

	internal override void OnRetired()
	{
		_unreachableFallbackNav = null;
		_unreachableFallbackStartedAtUtc = default(DateTime);
		_lastObservedChestPosition = null;
		_hoardChest?.MarkInactive();
		base.OnRetired();
	}

	internal bool OnNavUnreachable(NavigationRegionExhaustion exhaustion)
	{
		return OnNavUnreachable(exhaustion, default(DateTime));
	}

	internal bool OnNavUnreachable(NavigationRegionExhaustion exhaustion, DateTime now)
	{
		Exhaustion = exhaustion;
		if (_unreachableFallbackUsed)
		{
			_unreachableFallbackNav = null;
			_unreachableFallbackStartedAtUtc = default(DateTime);
			Claim = MoveClaim.None;
			Failure = FailureKind.Unreachable;
			return false;
		}
		_unreachableFallbackUsed = true;
		Vector3 fallbackTarget = _lastObservedChestPosition ?? _waypoint.Position;
		float fallbackRadius = Math.Clamp(_lastObservedChestRange - 0.3f, 0.8f, 1.2f);
		_unreachableFallbackNav = new NavigateOp(fallbackTarget, OpPriority, 1, fallbackRadius);
		_unreachableFallbackStartedAtUtc = now;
		return true;
	}

	private void StopUnreachableFallback()
	{
		_unreachableFallbackNav = null;
		_unreachableFallbackStartedAtUtc = default(DateTime);
		Claim = MoveClaim.None;
		Failure = FailureKind.Unreachable;
	}

	internal override void OnPermanentRetire()
	{
		base.OnPermanentRetire();
		_hoardChest?.MarkCancelled("pipeline-permanent-retire", DateTime.UtcNow, historical: true);
	}

	internal override void OnNavFailed(DateTime now)
	{
		if (_unreachableFallbackNav != null && Claim.Verb is GoToVerb)
		{
			_unreachableFallbackNav.OnNavFailed(now);
			return;
		}
		if (Claim.Verb is GoToVerb)
		{
			_waypointNav.OnNavFailed(now);
		}
		else if (Claim.Verb is ChestTargetVerb && !(now - _lastFailure < TimeSpan.FromSeconds(1L)))
		{
			_lastFailure = now;
			base.OnNavFailed(now);
		}
	}

	internal override string Describe()
	{
		if (!Failure.HasValue)
		{
			if (!(_awaySince != default(DateTime)))
			{
				if (!(_openWaitSince != default(DateTime)))
				{
					if (!(_preWaitSince != default(DateTime)))
					{
						return "OpenChest";
					}
					return "OpenChest(pre-wait)";
				}
				return "OpenChest(open-wait)";
			}
			return "OpenChest(reapproach)";
		}
		return $"OpenChest(failed:{Failure})";
	}

	internal override OpStatus Tick(in FloorFacts facts, INativeBoundary native, DateTime now, in OpAuthority authority)
	{
		ChestTargetVerb? arrived = _arrived;
		_arrived = null;
		Claim = MoveClaim.None;
		bool paused = IsPaused(in facts, in authority);
		LastInterruptionFlags = BuildInterruptionFlags(in facts, in authority);
		if (paused)
		{
			_pauseStartedAtUtc = ((_pauseStartedAtUtc == default(DateTime)) ? now : _pauseStartedAtUtc);
			_missingSince = default(DateTime);
			_hoardChest?.RecordInterruption(LastInterruptionFlags, "openchest-paused", now);
		}
		else if (_pauseStartedAtUtc != default(DateTime))
		{
			ShiftWaitTimers(now);
			_pauseStartedAtUtc = default(DateTime);
		}
		if (_hoardChest != null)
		{
			if (_hoardChest.State == HoardChestLifecycleState.ConfirmedCompleted)
			{
				return OpStatus.Succeeded;
			}
			if (_hoardChest.State == HoardChestLifecycleState.ExternallyCompleted || _hoardChest.State == HoardChestLifecycleState.ExhaustedUnconfirmed)
			{
				return OpStatus.PolicySkipped;
			}
			_hoardChest.MarkActive();
		}
		if (native.IsChestAccepted(_attempt, facts.Evidence, out var snapshot))
		{
			bool isOpeningBandedTreasure = _waypoint.Kind == FloorChestKind.Banded && snapshot.Evidence.NativeCompletionKind == NativeTreasureCompletionKind.TreasureState && !NativeTreasureCompletionPlanner.IsOpenedState((byte)snapshot.Evidence.State, (byte)snapshot.Evidence.Flags);
			if (!isOpeningBandedTreasure)
			{
				Failure = null;
				return OpStatus.Succeeded;
			}
		}
		if (Failure.HasValue)
		{
			return OpStatus.Failed;
		}
		if (paused)
		{
			if (facts.InCombat
				&& !facts.PlayerDead
				&& !MechanicExecutionState.MovementBlocked
				&& authority.MaskedDt <= 0f)
			{
				EnemyChaseTarget? chase = native.ChaseTarget(facts.PlayerPosition, allowNewTargets: false);
				if (chase.HasValue)
				{
					Claim = new MoveClaim(OpPriority, new AttackTargetVerb(chase.Value.GameObjectId, chase.Value.LivePosition), -1L);
				}
			}
			return OpStatus.Running;
		}
		if (_hoardChest != null)
		{
			if (_hoardChest.State == HoardChestLifecycleState.RetryPending)
			{
				if (now < _hoardChest.NextRetryAtUtc)
				{
					return OpStatus.Running;
				}
				_hoardChest.BeginAttemptIfReady(now);
			}
			if (!ShouldPauseActiveTime(in facts) && authority.HeldDt > 0f && _hoardChest.AddActiveTime(authority.HeldDt, now))
			{
				Failure = FailureKind.Terminal;
				return OpStatus.Failed;
			}
		}
		if (_unreachableFallbackNav != null)
		{
			if (_unreachableFallbackStartedAtUtc == default(DateTime))
			{
				_unreachableFallbackStartedAtUtc = now;
			}
			if ((now - _unreachableFallbackStartedAtUtc).TotalSeconds >= 12.0)
			{
				StopUnreachableFallback();
				return OpStatus.Failed;
			}
			OpStatus fallbackStatus = _unreachableFallbackNav.Tick(in facts, native, now, in authority);
			if (fallbackStatus == OpStatus.Succeeded)
			{
				_unreachableFallbackNav = null;
				_unreachableFallbackStartedAtUtc = default(DateTime);
				Claim = MoveClaim.None;
				native.ResetChestRegion();
				return OpStatus.Running;
			}
			if (fallbackStatus == OpStatus.Failed || _unreachableFallbackNav.Failure.HasValue)
			{
				StopUnreachableFallback();
				return OpStatus.Failed;
			}
			Claim = _unreachableFallbackNav.Claim;
			return OpStatus.Running;
		}
		ChestPositionObservation chestPositionObservation = native.ObserveChestPosition(_attempt, facts.Evidence);
		if (chestPositionObservation.Available)
		{
			_lastObservedChestRange = chestPositionObservation.Range.Radius;
			_lastObservedChestPosition = chestPositionObservation.Position;
			_missingSince = default(DateTime);
		}
		else
		{
			if (IsBandedMissingCompletionCandidate(in facts))
			{
				if (TryConfirmBandedChestMissing(in facts, now))
				{
					Failure = null;
					return OpStatus.Succeeded;
				}
				return OpStatus.Running;
			}
			_missingSince = default(DateTime);
			OpStatus opStatus = _waypointNav.Tick(in facts, native, now, in authority);
			bool nearWaypoint = Vector3.Distance(facts.PlayerPosition, _waypoint.Position) <= MissingDistanceLimit;
			if (nearWaypoint && (_openWaitSince != default(DateTime) || opStatus == OpStatus.Succeeded) && native.IsChestTargetMissing(_attempt, facts.Evidence))
			{
				Failure = FailureKind.Blocked;
				return OpStatus.Failed;
			}
			Claim = _waypointNav.Claim;
			if (opStatus == OpStatus.Failed)
			{
				Failure = _waypointNav.Failure;
			}
			if (OpenTimedOut(native, now))
			{
				return OpStatus.Failed;
			}
			if (opStatus != OpStatus.Failed)
			{
				return OpStatus.Running;
			}
			return opStatus;
		}
		ChestTargetVerb chestTargetVerb = new ChestTargetVerb(chestPositionObservation.GameObjectId, chestPositionObservation.Position, chestPositionObservation.Range);
		Claim = new MoveClaim(Priority, chestTargetVerb, -1L);
		ChestTargetVerb? chestTargetVerb2 = arrived;
		ChestTargetVerb chestTargetVerb3 = chestTargetVerb;
		if (!chestTargetVerb2.HasValue || chestTargetVerb2.GetValueOrDefault() != chestTargetVerb3 || !chestPositionObservation.InRange || chestPositionObservation.SightBlocked)
		{
			if (chestPositionObservation.WaitingForReply && OpenTimedOut(native, now))
			{
				return OpStatus.Failed;
			}
			if (!chestPositionObservation.WaitingForReply && _openWaitSince != default(DateTime) && _awaySince == default(DateTime))
			{
				_awaySince = now;
			}
			_approachSeconds += authority.HeldDt;
			if (_approachSeconds >= 30f)
			{
				_approachSeconds = 0f;
				OnNavFailed(now);
			}
			if (!Failure.HasValue)
			{
				return OpStatus.Running;
			}
			return OpStatus.Failed;
		}
		_approachSeconds = 0f;
		if (_awaySince != default(DateTime))
		{
			_openWaitSince += now - _awaySince;
			_awaySince = default;
		}
		if (OpenTimedOut(native, now))
		{
			return OpStatus.Failed;
		}
		if (_openWaitSince == default(DateTime))
		{
			if (!native.CanStartChest(_attempt))
			{
				if (_preWaitSince == default(DateTime))
				{
					_preWaitSince = now;
				}
				if ((now - _preWaitSince).TotalSeconds >= 30.0)
				{
					Failure = FailureKind.Terminal;
					return OpStatus.Failed;
				}
				return OpStatus.Running;
			}
			_preWaitSince = default;
			_openWaitSince = now;
		}
		switch (native.ResolveChestOvercap(_attempt))
		{
		case ChestOvercapProgress.PolicySkipped:
			return OpStatus.PolicySkipped;
		case ChestOvercapProgress.Ready:
			if (facts.Evidence != null)
			{
				native.TryChestInteract(_attempt, facts.Evidence, out snapshot, out var _);
			}
			break;
		}
		return OpStatus.Running;
	}

	private static HoardInterruptionFlags BuildInterruptionFlags(in FloorFacts facts, in OpAuthority authority)
	{
		HoardInterruptionFlags flags = HoardInterruptionFlags.None;
		if (facts.InCombat)
		{
			flags |= HoardInterruptionFlags.InCombat;
		}
		if (facts.PlayerDead)
		{
			flags |= HoardInterruptionFlags.PlayerDead;
		}
		if (MechanicExecutionState.ActionsBlocked)
		{
			flags |= HoardInterruptionFlags.ActionsBlocked;
		}
		if (MechanicExecutionState.MovementBlocked)
		{
			flags |= HoardInterruptionFlags.MovementBlocked;
		}
		if (authority.MaskedDt > 0f)
		{
			flags |= HoardInterruptionFlags.MaskedDt;
		}
		return flags;
	}

	private static bool ShouldPauseActiveTime(in FloorFacts facts)
	{
		return facts.InCombat || facts.PlayerDead || MechanicExecutionState.ActionsBlocked || MechanicExecutionState.MovementBlocked;
	}

	private static bool IsPaused(in FloorFacts facts, in OpAuthority authority)
	{
		return authority.MaskedDt > 0f || ShouldPauseActiveTime(in facts);
	}

	private void ShiftWaitTimers(DateTime now)
	{
		if (_pauseStartedAtUtc == default(DateTime))
		{
			return;
		}
		TimeSpan timeSpan = now - _pauseStartedAtUtc;
		if (!(timeSpan <= TimeSpan.Zero))
		{
			if (_openWaitSince != default(DateTime))
			{
				_openWaitSince += timeSpan;
			}
			if (_preWaitSince != default(DateTime))
			{
				_preWaitSince += timeSpan;
			}
			if (_awaySince != default(DateTime))
			{
				_awaySince += timeSpan;
			}
			if (_unreachableFallbackStartedAtUtc != default(DateTime))
			{
				_unreachableFallbackStartedAtUtc += timeSpan;
			}
		}
	}

	private bool IsBandedMissingCompletionCandidate(in FloorFacts facts)
	{
		if (_hoardChest == null || _waypoint.Kind != FloorChestKind.Banded)
		{
			return false;
		}
		if (_attempt.InteractionStartedAtUtc == default(DateTime))
		{
			return false;
		}
		if (facts.Evidence == null || !facts.Evidence.Available)
		{
			return false;
		}
		return Vector3.Distance(facts.PlayerPosition, _waypoint.Position) <= MissingDistanceLimit;
	}

	private bool TryConfirmBandedChestMissing(in FloorFacts facts, DateTime now)
	{
		if (!IsBandedMissingCompletionCandidate(in facts) || ShouldPauseActiveTime(in facts))
		{
			_missingSince = default(DateTime);
			return false;
		}
		FloorObjectEvidenceSnapshot evidence = facts.Evidence;
		long refreshSequence = evidence.RefreshSequence;
		if (_missingSince == default(DateTime))
		{
			_missingSince = now;
			_missingEvidenceSequence = refreshSequence;
			return false;
		}
		if (now - _missingSince < TimeSpan.FromSeconds(1.5))
		{
			return false;
		}
		if (refreshSequence <= _missingEvidenceSequence)
		{
			return false;
		}
		foreach (FloorChestEvidence chest in evidence.Chests)
		{
			if (chest.Kind == FloorChestKind.Banded && Vector3.DistanceSquared(chest.Object.Position, _waypoint.Position) <= 16f)
			{
				_missingSince = default(DateTime);
				return false;
			}
		}
		return true;
	}

	private bool OpenTimedOut(INativeBoundary native, DateTime now)
	{
		if (_pauseStartedAtUtc != default(DateTime))
		{
			return false;
		}
		if (_openWaitSince == default(DateTime) || (now - _openWaitSince).TotalSeconds <= (double)native.ChestOpenTimeoutSeconds(_waypoint))
		{
			return false;
		}
		Failure = FailureKind.Terminal;
		return true;
	}
}
