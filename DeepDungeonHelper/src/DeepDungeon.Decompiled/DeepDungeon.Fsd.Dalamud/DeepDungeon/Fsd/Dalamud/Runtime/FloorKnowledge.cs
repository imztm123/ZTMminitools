// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections.Generic;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal sealed class FloorKnowledge
{
	internal readonly record struct ObservedChest(ulong EntityId, int Kind, Vector3 Position, int RoomIndex);

	private readonly record struct PendingAttributionEvent(int Previous, int Current, Vector3? TargetPosition, ulong TargetEntityId);

	private bool _inheritedWindowElapsed;

	private int _highestHoardCount;

	private readonly List<PendingAttributionEvent> _pendingAttributionEvents = new List<PendingAttributionEvent>();

	private DateTime _lastAttributionLogAtUtc;

	private string _lastAttributionLogReason = string.Empty;

	internal int HighestHoardCount => _highestHoardCount;

	internal int PendingAttributionCount => _pendingAttributionEvents.Count;

	internal bool HasPendingAttribution => _pendingAttributionEvents.Count > 0;

	internal string LastAttributionFailureReason => HoardChestRetry.LastCompletionFailureReason;

	internal readonly List<Vector3> ObservedBandedPositions = new List<Vector3>();

	internal readonly List<RawWorldPosition> ObservedSightPositions = new List<RawWorldPosition>();

	// A failed blind probe is neither a completed observation nor a failed real chest.
	private readonly HashSet<string> _unreachableProbes = new(StringComparer.Ordinal);

	private readonly HashSet<string> _completedProbes = new HashSet<string>(StringComparer.Ordinal);

    // Scheduling only. A teammate's interaction is not a personal loot receipt.
    private readonly HashSet<ulong> _skippedChestEntities = new();

    internal bool SkipChest(ulong id)
    {
        if (id==0 || !_skippedChestEntities.Add(id)) return false;
        Bump();
        return true;
    }

    internal bool SkipScheduledChest(ulong id) => id!=0 && _skippedChestEntities.Contains(id);

	private readonly HashSet<ulong> _completedChestEntities = new HashSet<ulong>();

	private readonly HashSet<(int Room, RoomIntelPurpose Purpose)> _completedIntel = new HashSet<(int, RoomIntelPurpose)>();

	private readonly HashSet<uint> _confirmedPomanderUses = new HashSet<uint>();

	private readonly HashSet<uint> _confirmedStoneUses = new HashSet<uint>();

	private readonly Dictionary<int, List<(RawWorldPosition Position, string Key)>> _probeIdentities = new Dictionary<int, List<(RawWorldPosition, string)>>();

	internal readonly List<ObservedChest> ObservedChests = new List<ObservedChest>();

	internal long Generation { get; }

	internal uint DungeonId { get; }

	internal byte Floor { get; }

	internal int SpawnRoom { get; private set; }

	internal int HoardBaseline { get; private set; }

	internal long Revision { get; private set; }

	internal bool UsedIntuitionThisFloor { get; private set; }

	internal bool IntuitionUsePendingThisFloor { get; private set; }

	internal bool HasCurrentFloorIntuitionUse
	{
		get
		{
			if (!UsedIntuitionThisFloor)
			{
				return IntuitionUsePendingThisFloor;
			}
			return true;
		}
	}

	internal bool ChatSaysHoard { get; private set; }

	internal bool ChatSaysNoHoard { get; private set; }

	internal bool InheritedNoHoardInferred
	{
		get
		{
			if (_inheritedWindowElapsed && !ChatSaysHoard && !ExactHoardPosition.HasValue)
			{
				return ObservedBandedPositions.Count == 0;
			}
			return false;
		}
	}

	internal bool NativeIntuitionActive { get; private set; }

	internal bool HoardAcquired { get; private set; }

	internal HoardWorkDisposition HoardDisposition { get; private set; } = HoardWorkDisposition.Unknown;

	internal int LatestHoardCount { get; private set; }

	internal Vector3? ExactHoardPosition { get; private set; }

	internal int? ExactHoardRoomIndex { get; private set; }

	internal int CompletedProbeCount => _completedProbes.Count;

	internal SightUseState SightState { get; private set; }

	internal HoardChestRetryTracker HoardChestRetry { get; }

	internal bool HasPendingHoardChest => HoardChestRetry.HasBlockingPending;

	internal bool UsedSightThisFloor => SightState == SightUseState.Confirmed;

	internal bool SightUsePendingThisFloor => SightState == SightUseState.Attempted;

	internal HoardEvidenceState EvidenceState { get; set; }

	internal int RequiredWorkRemaining { get; set; }

	internal int PendingWorkCount { get; set; }

	internal bool PendingIntelWork { get; set; }

	internal bool SearchObligationsResolved { get; set; }

	internal bool WorkDecisionInitialized { get; set; }

	internal bool PendingBandedWork { get; set; }

	internal string SelectionSource { get; set; } = "none";

	internal double? ActiveHoardRate { get; set; }

	internal FloorKnowledge(long generation, uint dungeonId, byte floor, int spawnRoom, int hoardBaseline)
	{
		Generation = generation;
		DungeonId = dungeonId;
		Floor = floor;
		HoardChestRetry = new HoardChestRetryTracker(floor);
		SpawnRoom = spawnRoom;
		HoardBaseline = hoardBaseline;
		LatestHoardCount = hoardBaseline;
		_highestHoardCount = hoardBaseline;
	}

	internal void SealFloor(int spawnRoom, int hoardBaseline)
	{
		if (SpawnRoom < 0)
		{
			SpawnRoom = spawnRoom;
			HoardBaseline = hoardBaseline;
			LatestHoardCount = hoardBaseline;
			_highestHoardCount = hoardBaseline;
			_pendingAttributionEvents.Clear();
			Bump();
		}
	}

	internal string GetProbeKey(int room, in RawWorldPosition position)
	{
		if (!_probeIdentities.TryGetValue(room, out List<(RawWorldPosition, string)> value))
		{
			value = (_probeIdentities[room] = new List<(RawWorldPosition, string)>());
		}
		foreach (var item in value)
		{
			(RawWorldPosition, string) current = item;
			if (RawWorldPosition.CanonicallyEquals(in current.Item1, in position))
			{
				return current.Item2;
			}
		}
		string text = FormattableString.Invariant($"cand:{room}:{position.X:R}:{position.Y:R}:{position.Z:R}");
		value.Add((position, text));
		return text;
	}

	internal void ObserveChest(ulong entityId, int kind, Vector3 position, int roomIndex)
	{
		if (kind == (int)FloorChestKind.Banded)
		{
			for (int i = 0; i < ObservedChests.Count; i++)
			{
				ObservedChest observedChest2 = ObservedChests[i];
				if (observedChest2.Kind == (int)FloorChestKind.Banded && Vector3.DistanceSquared(observedChest2.Position, position) <= 4f)
				{
					if (observedChest2.EntityId != entityId || observedChest2.Position != position || observedChest2.RoomIndex != roomIndex)
					{
						ObservedChests[i] = new ObservedChest(entityId, kind, position, roomIndex);
						Bump();
					}
					return;
				}
			}
		}
		foreach (ObservedChest observedChest in ObservedChests)
		{
			if (observedChest.EntityId == entityId)
			{
				return;
			}
		}
		ObservedChests.Add(new ObservedChest(entityId, kind, position, roomIndex));
		Bump();
	}

	internal void ObserveSightState(SightUseState state)
	{
		if (SightState != state)
		{
			SightState = state;
			Bump();
		}
	}

	internal void RecordConfirmedPomanderUse(uint itemId)
	{
		if (_confirmedPomanderUses.Add(itemId))
		{
			Bump();
		}
	}

	internal void RecordConfirmedStoneUse(uint itemId)
	{
		if (_confirmedStoneUses.Add(itemId))
		{
			Bump();
		}
	}

	internal bool WasPomanderUseConfirmed(uint itemId)
	{
		return _confirmedPomanderUses.Contains(itemId);
	}

	internal bool WasStoneUseConfirmed(uint itemId)
	{
		return _confirmedStoneUses.Contains(itemId);
	}

	private void Bump()
	{
		Revision++;
	}

	internal void ObserveIntuitionUse(bool confirmed, bool awaitingResult)
	{
		if (UsedIntuitionThisFloor != confirmed || IntuitionUsePendingThisFloor != awaitingResult)
		{
			UsedIntuitionThisFloor = confirmed;
			IntuitionUsePendingThisFloor = awaitingResult;
			Bump();
		}
	}

	// An inherited timeout only describes what was visible at that moment.
    // A later physical observation must also revoke the stored disposition,
    // otherwise the planner can find the chest but cannot retire it.
    private bool HasPhysicalHoard => ExactHoardPosition.HasValue || ObservedBandedPositions.Count != 0;

    private void RevokeNoHoard()
    {
        if (HoardDisposition == HoardWorkDisposition.NoHoard)
            HoardDisposition = HoardWorkDisposition.Unknown;
    }

    internal bool ObserveIntuitionResult(bool hasHoard)
	{
		if (ChatSaysHoard || (!hasHoard && ChatSaysNoHoard))
		{
			return false;
		}
		ChatSaysHoard = hasHoard;
		ChatSaysNoHoard = !hasHoard;
		if (hasHoard) RevokeNoHoard();
        if (!hasHoard && !HasPhysicalHoard && !HoardAcquired && HoardDisposition == HoardWorkDisposition.Unknown)
		{
			HoardDisposition = HoardWorkDisposition.NoHoard;
		}
		Bump();
		return true;
	}

	internal void ObserveNativeIntuition(bool active)
	{
		if (NativeIntuitionActive != active)
		{
			NativeIntuitionActive = active;
			Bump();
		}
	}

	internal void MarkInheritedNoHoard()
	{
		if (!_inheritedWindowElapsed)
		{
			_inheritedWindowElapsed = true;
			if (!HoardAcquired && !HasPhysicalHoard && !ChatSaysHoard && HoardDisposition == HoardWorkDisposition.Unknown)
			{
				HoardDisposition = HoardWorkDisposition.NoHoard;
			}
			Bump();
		}
	}

	internal bool MarkHoardAbandonedUnreachable()
	{
		if (HoardAcquired
			|| HoardDisposition == HoardWorkDisposition.Acquired
			|| HoardDisposition == HoardWorkDisposition.NoHoard
			|| HoardDisposition == HoardWorkDisposition.AbandonedUnreachable)
		{
			return false;
		}
		HoardDisposition = HoardWorkDisposition.AbandonedUnreachable;
		Bump();
		return true;
	}

	internal bool ObserveHoardCount(int count)
	{
		int previousHigh = _highestHoardCount;
		Vector3? eventTarget = ExactHoardPosition;
		ulong eventEntityId = 0uL;
		DateTime now = DateTime.UtcNow;
		HoardIndicatorLifecycleDecision hoardIndicatorLifecycleDecision = HoardIndicatorLifecyclePlanner.Decide(new HoardIndicatorLifecycleSnapshot(HoardAcquired, HoardBaseline, count));
		bool changed = LatestHoardCount != count || (hoardIndicatorLifecycleDecision.MarkHoardOpened && !HoardAcquired);
		LatestHoardCount = count;
		if (count > _highestHoardCount)
		{
			if (HoardChestRetry.TryGetActiveAttributionTarget(out ulong activeEntityId, out Vector3 activePosition))
			{
				eventEntityId = activeEntityId;
				eventTarget = activePosition;
			}
			_highestHoardCount = count;
			_pendingAttributionEvents.Add(new PendingAttributionEvent(previousHigh, count, eventTarget, eventEntityId));
			LogHoardAttribution($"new-high baseline={HoardBaseline} previousHigh={previousHigh} count={count} pending={_pendingAttributionEvents.Count} target={(eventTarget.HasValue ? eventTarget.Value.ToString() : "none")} entity={eventEntityId}", force: true, now);
		}
		if (hoardIndicatorLifecycleDecision.MarkHoardOpened)
		{
			HoardAcquired = true;
			HoardDisposition = HoardWorkDisposition.Acquired;
			ExactHoardPosition = null;
			ExactHoardRoomIndex = null;
		}
		if (_pendingAttributionEvents.Count > 0)
		{
			PendingAttributionEvent pending = _pendingAttributionEvents[0];
			if (count >= pending.Current)
			{
				bool attributed = HoardChestRetry.MarkCompletedByHoardCount(pending.Previous, pending.Current, now, pending.TargetPosition, pending.TargetEntityId);
				if (attributed)
				{
					_pendingAttributionEvents.RemoveAt(0);
					changed = true;
					LogHoardAttribution($"attributed previous={pending.Previous} current={pending.Current} remaining={_pendingAttributionEvents.Count}", force: true, now);
				}
				else
				{
					LogHoardAttribution($"attribution-failed reason={HoardChestRetry.LastCompletionFailureReason} previous={pending.Previous} current={pending.Current} pending={_pendingAttributionEvents.Count} target={(pending.TargetPosition.HasValue ? pending.TargetPosition.Value.ToString() : "none")} entity={pending.TargetEntityId}", force: false, now);
				}
			}
		}
		if (changed)
		{
			Bump();
		}
		return changed;
	}

	internal static bool ShouldEmitAttributionLog(bool force, DateTime lastAtUtc, string lastReason, string reason, DateTime now)
	{
		if (force || lastAtUtc == DateTime.MinValue)
		{
			return true;
		}
		if (!string.Equals(lastReason, reason, StringComparison.Ordinal))
		{
			return true;
		}
		return now - lastAtUtc >= TimeSpan.FromSeconds(5.0);
	}

	private void LogHoardAttribution(string message, bool force, DateTime now)
	{
		if (!ShouldEmitAttributionLog(force, _lastAttributionLogAtUtc, _lastAttributionLogReason, message, now))
		{
			return;
		}
		_lastAttributionLogAtUtc = now;
		_lastAttributionLogReason = message;
		try
		{
			if (Service.Log != null)
			{
				Service.Log.Info($"[HoardCount] floor={Floor} {message}");
			}
		}
		catch
		{
		}
	}

	internal void SetExactHoard(Vector3 position, int? roomIndex)
	{
		if (!ExactHoardPosition.HasValue || !(Vector3.DistanceSquared(ExactHoardPosition.Value, position) <= 0.01f) || ExactHoardRoomIndex != roomIndex)
		{
			RevokeNoHoard();
			ExactHoardPosition = position;
			ExactHoardRoomIndex = roomIndex;
			Bump();
		}
	}

	internal void ObserveBanded(Vector3 position)
	{
		foreach (Vector3 observedBandedPosition in ObservedBandedPositions)
		{
			if (Vector3.DistanceSquared(observedBandedPosition, position) <= 0.01f)
			{
				return;
			}
		}
		RevokeNoHoard();
		ObservedBandedPositions.Add(position);
		Bump();
	}

	internal void ObserveSightPosition(in RawWorldPosition position)
	{
		foreach (RawWorldPosition observedSightPosition in ObservedSightPositions)
		{
			if (RawWorldPosition.CanonicallyEquals(observedSightPosition, in position))
			{
				return;
			}
		}
		ObservedSightPositions.Add(position);
		Bump();
	}

	internal static string ProbeKey(int room, in RawWorldPosition position)
	{
		return $"cand:{room}:{position.X:0.###}:{position.Y:0.###}:{position.Z:0.###}";
	}

	internal void MarkProbeUnreachable(string key)
	{
		if (_unreachableProbes.Add(key)) Bump();
	}

	internal int RemoveUnreachableProbes(List<(int Room, string Key, Vector3 Pos, float P)> candidates)
	{
		return _unreachableProbes.Count == 0 ? 0 : candidates.RemoveAll(p => _unreachableProbes.Contains(p.Key));
	}

	internal void MarkProbeCompleted(string key)
	{
		if (_completedProbes.Add(key))
		{
			Bump();
		}
	}

	internal bool IsProbeCompleted(string key)
	{
		return _completedProbes.Contains(key);
	}

	internal void MarkChestCompleted(ulong entityId)
	{
		if (entityId != 0L && _completedChestEntities.Add(entityId))
		{
			Bump();
		}
	}

	internal bool IsChestCompleted(ulong entityId)
	{
		if (entityId != 0L)
		{
			return _completedChestEntities.Contains(entityId);
		}
		return false;
	}

	internal void MarkIntelCompleted(int room, RoomIntelPurpose purpose)
	{
		if (_completedIntel.Add((room, purpose)))
		{
			Bump();
		}
	}

	internal bool IsIntelCompleted(int room, RoomIntelPurpose purpose)
	{
		return _completedIntel.Contains((room, purpose));
	}
}
