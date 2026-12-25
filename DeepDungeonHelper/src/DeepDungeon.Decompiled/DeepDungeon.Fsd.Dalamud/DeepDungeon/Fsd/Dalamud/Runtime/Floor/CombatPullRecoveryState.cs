using System;
using System.Collections.Generic;
using System.Numerics;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal enum CombatPullPhase
{
	Idle,
	Pulling,
	WaitingAtAnchor
}

internal enum CombatPullTickAction
{
	None,
	ContinueMoving,
	FinishedStandClear,
	FinishedDrift,
	RotateAnchor,
	Exhausted
}

internal enum CombatPullNavigationResult
{
	Moving,
	Arrived,
	Failed
}

internal enum CombatPullNavigationAction
{
	None,
	Moving,
	Arrived,
	Rotated,
	Exhausted
}

internal readonly record struct CombatPullAnchor(
	Vector3 Position,
	float PathDistanceMeters,
	float TargetDistanceMeters,
	string Kind,
	int RoomIndex,
	int DoorCell);

internal readonly record struct CombatPullCooldownEntry(
	Vector3 OriginPosition,
	DateTime UntilUtc);

/// <summary>
/// Pure per-floor state for pulling an aggroed target out of a height-offset
/// line-of-sight blockage. This class never touches the configured height offset.
/// </summary>
internal sealed class CombatPullRecoveryState
{
	public const int ExhaustionTriggerCount = 3;
	public static readonly TimeSpan TriggerBlockedDuration = TimeSpan.FromSeconds(2L);
	public static readonly TimeSpan CooldownDuration = TimeSpan.FromSeconds(8L);
	public const float CooldownReleaseDriftXZ = 3.0f;
	public const float TargetDriftExitXZ = 3.5f;
	public const int MaxPullAnchors = 3;
	public const int MaxPullCyclesPerTarget = 2;
	public static readonly TimeSpan ProbeInterval = TimeSpan.FromMilliseconds(500L);
	public static readonly TimeSpan AnchorDwellAfterArrival = TimeSpan.FromMilliseconds(1500L);
	public static readonly TimeSpan AnchorTimeout = TimeSpan.FromSeconds(8L);
	public static readonly TimeSpan PullTotalTimeout = TimeSpan.FromSeconds(24L);
	public const float AnchorMinPathMeters = 4.5f;
	public const float AnchorMaxPathMeters = 20.0f;
	public const float AnchorArrivalRadius = 1.5f;
	public const float TriedAnchorExclusionMeters = 2.0f;

	private readonly Dictionary<ulong, CombatPullCooldownEntry> _cooldowns = new();
	private readonly Dictionary<ulong, int> _cycles = new();
	private readonly Dictionary<ulong, Vector3> _exhausted = new();
	private List<CombatPullAnchor> _anchors = new();

	private ulong _blockedTargetId;
	private DateTime _blockedSinceUtc;
	private int _blockedSearchCompletions;
	private bool _wasAttackSearching;

	public CombatPullPhase Phase { get; private set; }
	public ulong TargetId { get; private set; }
	public Vector3 TargetOriginPosition { get; private set; }
	public int AnchorIndex { get; private set; }
	public DateTime PullStartedAtUtc { get; private set; }
	public DateTime AnchorStartedAtUtc { get; private set; }
	public DateTime AnchorArrivedAtUtc { get; private set; }
	public DateTime AnchorDwellUntilUtc { get; private set; }
	public DateTime NextProbeAtUtc { get; private set; }
	public bool SuppressAttackSuspendedReset { get; set; }

	internal IReadOnlyList<CombatPullAnchor> Anchors => _anchors;
	internal bool HasCooldowns => _cooldowns.Count > 0;
	internal bool HasCycles => _cycles.Count > 0;
	internal bool HasTransientState => Phase != CombatPullPhase.Idle || HasCooldowns || HasCycles || _exhausted.Count > 0 || _blockedSinceUtc != default;
	internal int CooldownCount => _cooldowns.Count;
	internal int ExhaustedCount => _exhausted.Count;
	internal int BlockedSearchCompletions => _blockedSearchCompletions;

	internal static bool ShouldExcludeBlockedAggro(
		bool hasYOffset,
		ulong blockedAggroId,
		bool hasAlternativeAggro)
	{
		return !hasYOffset && blockedAggroId != 0L && hasAlternativeAggro;
	}

	internal bool ObserveAttackBlocked(ulong targetId, bool eligible, bool attackRegionSearching, DateTime now)
	{
		if (!eligible || targetId == 0L)
		{
			ResetAttackBlocked(targetId == 0L ? null : targetId);
			return false;
		}
		if (targetId != _blockedTargetId)
		{
			_blockedTargetId = targetId;
			_blockedSinceUtc = default;
			_blockedSearchCompletions = 0;
			_wasAttackSearching = false;
		}
		if (_blockedSinceUtc == default)
		{
			_blockedSinceUtc = now;
		}
		if (_wasAttackSearching && !attackRegionSearching)
		{
			_blockedSearchCompletions++;
		}
		_wasAttackSearching = attackRegionSearching;
		return _blockedSearchCompletions >= ExhaustionTriggerCount
			|| now - _blockedSinceUtc >= TriggerBlockedDuration;
	}

	internal void ResetAttackBlocked(ulong? targetId = null)
	{
		if (targetId.HasValue && targetId.Value != _blockedTargetId)
		{
			return;
		}
		_blockedTargetId = 0L;
		_blockedSinceUtc = default;
		_blockedSearchCompletions = 0;
		_wasAttackSearching = false;
	}

	internal void Cool(ulong targetId, Vector3 originPosition, DateTime now)
	{
		if (targetId == 0L)
		{
			return;
		}
		_cooldowns[targetId] = new CombatPullCooldownEntry(originPosition, now + CooldownDuration);
	}

	internal bool IsCooldownActive(ulong targetId, Vector3 currentPosition, DateTime now)
	{
		if (!_cooldowns.TryGetValue(targetId, out CombatPullCooldownEntry entry))
		{
			return false;
		}
		if (now >= entry.UntilUtc || XZDistanceSquared(currentPosition, entry.OriginPosition) >= CooldownReleaseDriftXZ * CooldownReleaseDriftXZ)
		{
			_cooldowns.Remove(targetId);
			return false;
		}
		return true;
	}

	internal void RemoveCooldown(ulong targetId)
	{
		_cooldowns.Remove(targetId);
	}

	internal bool TryMarkPullExhausted(ulong targetId, Vector3 originPosition)
	{
		if (targetId == 0L || _exhausted.ContainsKey(targetId))
		{
			return false;
		}
		_exhausted[targetId] = originPosition;
		return true;
	}

	internal bool IsPullExhaustedActive(ulong targetId, Vector3 currentPosition, DateTime now)
	{
		if (!_exhausted.TryGetValue(targetId, out Vector3 origin))
		{
			return false;
		}
		if (XZDistanceSquared(currentPosition, origin) >= CooldownReleaseDriftXZ * CooldownReleaseDriftXZ)
		{
			_exhausted.Remove(targetId);
			return false;
		}
		return true;
	}

	internal void RemovePullExhausted(ulong targetId)
	{
		_exhausted.Remove(targetId);
	}

	internal bool IsTargetUnavailable(ulong targetId, Vector3 currentPosition, DateTime now)
	{
		return IsCooldownActive(targetId, currentPosition, now)
			|| IsPullExhaustedActive(targetId, currentPosition, now);
	}

	internal int CyclesForTarget(ulong targetId)
	{
		return _cycles.TryGetValue(targetId, out int cycles) ? cycles : 0;
	}

	internal bool TryBeginPull(
		ulong targetId,
		Vector3 originPosition,
		IReadOnlyList<CombatPullAnchor> anchors,
		DateTime now)
	{
		if (targetId == 0L || Phase != CombatPullPhase.Idle || anchors == null || anchors.Count == 0)
		{
			return false;
		}
		if (_exhausted.ContainsKey(targetId))
		{
			return false;
		}
		int cycles = CyclesForTarget(targetId);
		if (cycles >= MaxPullCyclesPerTarget)
		{
			return false;
		}
		_cycles[targetId] = cycles + 1;
		TargetId = targetId;
		TargetOriginPosition = originPosition;
		_anchors = new List<CombatPullAnchor>(Math.Min(anchors.Count, MaxPullAnchors));
		for (int i = 0; i < anchors.Count && i < MaxPullAnchors; i++)
		{
			_anchors.Add(anchors[i]);
		}
		AnchorIndex = 0;
		PullStartedAtUtc = now;
		AnchorStartedAtUtc = now;
		AnchorArrivedAtUtc = default;
		AnchorDwellUntilUtc = default;
		NextProbeAtUtc = now + ProbeInterval;
		Phase = CombatPullPhase.Pulling;
		return true;
	}

	internal bool TryGetCurrentAnchor(out CombatPullAnchor anchor)
	{
		if (Phase != CombatPullPhase.Idle && AnchorIndex >= 0 && AnchorIndex < _anchors.Count)
		{
			anchor = _anchors[AnchorIndex];
			return true;
		}
		anchor = default;
		return false;
	}

	internal bool TargetHasDrifted(Vector3 currentTargetPosition)
	{
		return Phase != CombatPullPhase.Idle
			&& XZDistanceSquared(currentTargetPosition, TargetOriginPosition) >= TargetDriftExitXZ * TargetDriftExitXZ;
	}

	/// <summary>
	/// Advances an active pull. The caller supplies the same read-only stand
	/// probe used by NavigationSurface.CheckAttackStand. The delegate is called
	/// only when a periodic probe is actually due.
	/// </summary>
	internal CombatPullTickAction Tick(Vector3 currentTargetPosition, Func<bool?>? probeStand, DateTime now)
	{
		if (Phase == CombatPullPhase.Idle)
		{
			return CombatPullTickAction.None;
		}
		if (TargetHasDrifted(currentTargetPosition))
		{
			FinishControlRelease();
			return CombatPullTickAction.FinishedDrift;
		}
		bool? probeResult = null;
		if (probeStand != null && now >= NextProbeAtUtc)
		{
			NextProbeAtUtc = now + ProbeInterval;
			probeResult = probeStand();
			if (probeResult == true)
			{
				FinishControlRelease();
				return CombatPullTickAction.FinishedStandClear;
			}
		}
		if (now - PullStartedAtUtc >= PullTotalTimeout)
		{
			FinishControlRelease();
			return CombatPullTickAction.Exhausted;
		}
		if (now - AnchorStartedAtUtc >= EffectiveAnchorTimeout())
		{
			return AdvanceAnchorOrExhaust(now);
		}
		if (Phase == CombatPullPhase.WaitingAtAnchor && now >= AnchorDwellUntilUtc)
		{
			if (probeResult == null && probeStand != null)
			{
				probeResult = probeStand();
				if (probeResult == true)
				{
					FinishControlRelease();
					return CombatPullTickAction.FinishedStandClear;
				}
			}
			return AdvanceAnchorOrExhaust(now);
		}
		return Phase == CombatPullPhase.WaitingAtAnchor
			? CombatPullTickAction.None
			: CombatPullTickAction.ContinueMoving;
	}

	internal CombatPullNavigationAction ObserveAnchorNavigation(CombatPullNavigationResult result, DateTime now)
	{
		if (Phase == CombatPullPhase.Idle)
		{
			return CombatPullNavigationAction.None;
		}
		if (result == CombatPullNavigationResult.Arrived)
		{
			Phase = CombatPullPhase.WaitingAtAnchor;
			AnchorArrivedAtUtc = now;
			AnchorDwellUntilUtc = now + AnchorDwellAfterArrival;
			return CombatPullNavigationAction.Arrived;
		}
		if (result == CombatPullNavigationResult.Failed)
		{
			return AdvanceAnchorOrExhaust(now) switch
			{
				CombatPullTickAction.RotateAnchor => CombatPullNavigationAction.Rotated,
				CombatPullTickAction.Exhausted => CombatPullNavigationAction.Exhausted,
				_ => CombatPullNavigationAction.Moving
			};
		}
		return CombatPullNavigationAction.Moving;
	}

	internal bool HandleAttackSuspended()
	{
		if (SuppressAttackSuspendedReset)
		{
			return false;
		}
		CancelMotionKeepCooldowns();
		return true;
	}

	internal void CancelMotionKeepCooldowns()
	{
		FinishControlRelease();
	}

	internal void OnTargetProgress(ulong targetId)
	{
		RemoveCooldown(targetId);
		if (targetId != 0L)
		{
			ResetAttackBlocked(targetId);
		}
	}

	internal void CancelMotionForTarget(ulong targetId)
	{
		if (Phase != CombatPullPhase.Idle && TargetId == targetId)
		{
			FinishControlRelease();
		}
	}

	internal void ForgetTarget(ulong targetId)
	{
		CancelMotionForTarget(targetId);
		RemoveCooldown(targetId);
		RemovePullExhausted(targetId);
		_cycles.Remove(targetId);
		ResetAttackBlocked(targetId);
	}

	internal void ClearAll()
	{
		FinishControlRelease();
		_cooldowns.Clear();
		_cycles.Clear();
		_exhausted.Clear();
		_blockedTargetId = 0L;
		_blockedSinceUtc = default;
		_blockedSearchCompletions = 0;
		_wasAttackSearching = false;
	}

	internal bool TryExtendAnchorDwell(DateTime now, TimeSpan extension, TimeSpan maxTotalDwell)
	{
		if (Phase != CombatPullPhase.WaitingAtAnchor || AnchorArrivedAtUtc == default)
		{
			return false;
		}
		if (now - AnchorArrivedAtUtc >= maxTotalDwell)
		{
			return false;
		}
		DateTime cap = AnchorArrivedAtUtc + maxTotalDwell;
		DateTime next = now + extension;
		if (next > cap)
		{
			next = cap;
		}
		if (next <= AnchorDwellUntilUtc)
		{
			return false;
		}
		AnchorDwellUntilUtc = next;
		return true;
	}

	internal TimeSpan EffectiveAnchorTimeout()
	{
		if (TryGetCurrentAnchor(out CombatPullAnchor anchor)
			&& string.Equals(anchor.Kind, "open-door", StringComparison.Ordinal)
			&& anchor.PathDistanceMeters > 40f)
		{
			double seconds = Math.Clamp(anchor.PathDistanceMeters / 5.0, AnchorTimeout.TotalSeconds, 16.0);
			return TimeSpan.FromSeconds(seconds);
		}
		return AnchorTimeout;
	}

	private CombatPullTickAction AdvanceAnchorOrExhaust(DateTime now)
	{
		if (AnchorIndex + 1 >= _anchors.Count || AnchorIndex + 1 >= MaxPullAnchors)
		{
			FinishControlRelease();
			return CombatPullTickAction.Exhausted;
		}
		AnchorIndex++;
		AnchorStartedAtUtc = now;
		AnchorArrivedAtUtc = default;
		AnchorDwellUntilUtc = default;
		NextProbeAtUtc = now + ProbeInterval;
		Phase = CombatPullPhase.Pulling;
		return CombatPullTickAction.RotateAnchor;
	}

	private void FinishControlRelease()
	{
		Phase = CombatPullPhase.Idle;
		TargetId = 0L;
		TargetOriginPosition = default;
		AnchorIndex = 0;
		_anchors = new List<CombatPullAnchor>();
		PullStartedAtUtc = default;
		AnchorStartedAtUtc = default;
		AnchorArrivedAtUtc = default;
		AnchorDwellUntilUtc = default;
		NextProbeAtUtc = default;
		ResetAttackBlocked();
	}

	private static float XZDistanceSquared(Vector3 a, Vector3 b)
	{
		float dx = a.X - b.X;
		float dz = a.Z - b.Z;
		return dx * dx + dz * dz;
	}
}
