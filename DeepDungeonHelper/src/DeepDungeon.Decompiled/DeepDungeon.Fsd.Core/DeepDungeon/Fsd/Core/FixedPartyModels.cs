#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace DeepDungeon.Fsd.Core;

public enum FixedPartyRole
{
	Leader = 0,
	Member = 1
}

public readonly record struct FixedPartyOptions(bool Enabled, FixedPartyRole Role)
{
	public static FixedPartyOptions Disabled => new(false, FixedPartyRole.Leader);
}

public enum FixedPartyChatKind
{
	None,
	Ready,
	Ping
}

	public static class FixedPartyChatProtocol
{
	public const string ReadyMarker = "[DDH:READY]";
	public const string PingMarker = "[DDH:PING]";

	public static string FormatReady(ulong contentId)
	{
		return contentId == 0uL ? ReadyMarker : $"[DDH:READY:{contentId:X16}]";
	}

	public static bool TryParse(string? message, out FixedPartyChatKind kind)
	{
		return TryParse(message, out kind, out _);
	}

	public static bool TryParse(string? message, out FixedPartyChatKind kind, out ulong contentId)
	{
		kind = FixedPartyChatKind.None;
		contentId = 0uL;
		if (string.IsNullOrWhiteSpace(message))
		{
			return false;
		}
		string text = new string(FixedPartyChatIdentity.Normalize(message).Where(c => !char.IsWhiteSpace(c)).ToArray());
		if (text == ReadyMarker)
		{
			kind = FixedPartyChatKind.Ready;
			return true;
		}
		const string readyPrefix = "[DDH:READY:";
		if (text.StartsWith(readyPrefix, StringComparison.Ordinal) && text.EndsWith("]", StringComparison.Ordinal))
		{
			string inner = text.Substring(readyPrefix.Length, text.Length - readyPrefix.Length - 1);
			if (ulong.TryParse(inner, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out contentId) && contentId != 0uL)
			{
				kind = FixedPartyChatKind.Ready;
				return true;
			}
		}
		if (text == PingMarker)
		{
			kind = FixedPartyChatKind.Ping;
			return true;
		}
		return false;
	}
}

public static class FixedPartyChatIdentity
	{
		public static string Normalize(string? sender)
		{
			if (string.IsNullOrWhiteSpace(sender))
			{
				return string.Empty;
			}
			System.Text.StringBuilder builder = new();
			foreach (char c in sender.Trim())
			{
				// Private-use squad icons (U+E000..U+F8FF), variation selectors,
				// circled/squared digits and decorative symbols are not name text.
				if (c >= '\uE000' && c <= '\uF8FF') continue;
				if (c >= '\u2460' && c <= '\u24FF') continue;
				if (c == '\u200B' || c == '\uFE0E' || c == '\uFE0F' || c == '\uFEFF') continue;
				if (c == '①' || c == '②' || c == '③' || c == '④' || c == '⑤' || c == '⑥' || c == '⑦' || c == '⑧') continue;
				builder.Append(c);
			}
			return builder.ToString().Trim().TrimStart('@', '＠', '。', '・').Trim();
		}

		public static bool MatchesMember(string? sender, string memberName, string? worldName = null)
		{
			string senderText = Normalize(sender);
			string member = Normalize(memberName);
			if (senderText.Length == 0 || member.Length == 0)
			{
				return false;
			}
			if (string.Equals(senderText, member, StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
			if (!senderText.StartsWith(member, StringComparison.OrdinalIgnoreCase))
			{
				return false;
			}
			string suffix = senderText.Substring(member.Length).Trim();
			if (suffix.StartsWith("@", StringComparison.Ordinal) || suffix.StartsWith("＠", StringComparison.Ordinal))
			{
				suffix = suffix.Substring(1).Trim();
			}
			if (suffix.Length == 0)
			{
				return true;
			}
			string world = Normalize(worldName);
			return world.Length > 0 && string.Equals(suffix, world, StringComparison.OrdinalIgnoreCase);
		}
}

/// <summary>
/// Pure party handshake state. Names are compared with ordinal-ignore-case and
/// are sourced from Service.PartyList, not from chat text alone.
/// </summary>
public sealed class FixedPartyHandshakeState
{
	private readonly HashSet<string> _members = new(StringComparer.OrdinalIgnoreCase);
	private readonly HashSet<string> _ready = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, DateTime> _lastReadyAt = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, DateTime> _lastPingAt = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<ulong, string> _contentMembers = new();
	private readonly HashSet<ulong> _readyIds = new();
	private ulong _selfContentId;
	private bool _useContentIds;

	public bool IsLeader { get; private set; }
	public string SelfName { get; private set; } = string.Empty;
	public int MemberCount => _members.Count;
	public int ReadyCount => _members.Count(name => _ready.Contains(name));
	public DateTime LastPingAtUtc { get; private set; }
	public DateTime LastReadyAtUtc { get; private set; }

	public void Configure(IEnumerable<string> partyNames, string selfName, bool isLeader)
	{
		_members.Clear();
		foreach (string name in partyNames)
		{
			if (!string.IsNullOrWhiteSpace(name))
			{
				string normalized = FixedPartyChatIdentity.Normalize(name);
				if (normalized.Length > 0) _members.Add(normalized);
			}
		}
		SelfName = FixedPartyChatIdentity.Normalize(selfName);
		IsLeader = isLeader;
			_ready.RemoveWhere(name => !_members.Contains(name) || string.Equals(name, SelfName, StringComparison.OrdinalIgnoreCase));
		_lastReadyAt.Keys.Where(name => !_members.Contains(name)).ToList().ForEach(name => _lastReadyAt.Remove(name));
		_lastPingAt.Keys.Where(name => !_members.Contains(name)).ToList().ForEach(name => _lastPingAt.Remove(name));
	}

	public void BeginRound()
	{
		_ready.Clear();
		_readyIds.Clear();
	}

	public void ConfigureContentMembers(IEnumerable<(ulong ContentId, string Name)> members, ulong selfContentId, bool isLeader)
	{
		_contentMembers.Clear();
		List<string> names = new List<string>();
		foreach ((ulong contentId, string name) in members)
		{
			if (contentId == 0uL || string.IsNullOrWhiteSpace(name)) continue;
			string normalized = FixedPartyChatIdentity.Normalize(name);
			if (normalized.Length == 0) continue;
			_contentMembers[contentId] = normalized;
			names.Add(normalized);
		}
		_useContentIds = _contentMembers.Count > 0;
		_selfContentId = selfContentId;
		Configure(names, string.Empty, isLeader);
		SelfName = selfContentId != 0uL && _contentMembers.TryGetValue(selfContentId, out string? selfName) ? selfName : string.Empty;
		_ready.RemoveWhere(name => string.Equals(name, SelfName, StringComparison.OrdinalIgnoreCase));
	}

	public bool Observe(string sender, FixedPartyChatKind kind, ulong readyContentId, DateTime now)
	{
		if (kind == FixedPartyChatKind.None)
		{
			return false;
		}
		if (_useContentIds && kind == FixedPartyChatKind.Ready && readyContentId != 0uL)
		{
			if (readyContentId == _selfContentId || !_contentMembers.TryGetValue(readyContentId, out string? name))
			{
				return false;
			}
			_ready.Add(name);
			_readyIds.Add(readyContentId);
			_lastReadyAt[name] = now;
			LastReadyAtUtc = now;
			return true;
		}
		if (kind == FixedPartyChatKind.Ping)
		{
			_lastPingAt[sender.Length > 0 ? sender : "party"] = now;
			LastPingAtUtc = now;
			return true;
		}
		return Observe(sender, FixedPartyChatProtocol.ReadyMarker, now, out _);
	}

	public bool Observe(string sender, string? message, DateTime now, out FixedPartyChatKind kind)
	{
		kind = FixedPartyChatKind.None;
		if (!FixedPartyChatProtocol.TryParse(message, out kind, out ulong readyId))
		{
			return false;
		}
		if (_useContentIds && kind == FixedPartyChatKind.Ready && readyId != 0uL)
		{
			return Observe(sender, kind, readyId, now);
		}
		if (string.IsNullOrWhiteSpace(sender))
		{
			return false;
		}
		string cleaned = FixedPartyChatIdentity.Normalize(sender);
		if (cleaned.Length == 0 || string.Equals(cleaned, SelfName, StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		string who = _members.FirstOrDefault(name => string.Equals(name, cleaned, StringComparison.OrdinalIgnoreCase)
			|| FixedPartyChatIdentity.MatchesMember(sender, name)) ?? string.Empty;
		if (who.Length == 0 || string.Equals(who, SelfName, StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		if (kind == FixedPartyChatKind.Ready)
		{
			_ready.Add(who);
			_lastReadyAt[who] = now;
			LastReadyAtUtc = now;
		}
		else if (kind == FixedPartyChatKind.Ping)
		{
			_lastPingAt[who] = now;
			LastPingAtUtc = now;
		}
		return true;
	}

	public bool AllMembersReady()
	{
		if (_members.Count < 2)
		{
			return false;
		}
		return _members.All(name => string.Equals(name, SelfName, StringComparison.OrdinalIgnoreCase) || _ready.Contains(name));
	}

	public IReadOnlyList<string> MissingReadyMembers()
	{
		return _members
			.Where(name => !string.Equals(name, SelfName, StringComparison.OrdinalIgnoreCase) && !_ready.Contains(name))
			.ToList();
	}

	public bool ShouldSendReady(DateTime now, TimeSpan? minimumInterval = null)
	{
		TimeSpan interval = minimumInterval ?? TimeSpan.FromSeconds(3.0);
		return !_lastReadyAt.TryGetValue(SelfName, out DateTime last) || now - last >= interval;
	}

	public void MarkSelfReady(DateTime now)
	{
		if (!string.IsNullOrEmpty(SelfName))
		{
			_lastReadyAt[SelfName] = now;
			LastReadyAtUtc = now;
		}
	}

	public bool ShouldPing(DateTime now, TimeSpan? interval = null)
	{
		if (!IsLeader || _members.Count < 2 || AllMembersReady())
		{
			return false;
		}
		TimeSpan wait = interval ?? TimeSpan.FromSeconds(9.0);
		return now - LastPingAtUtc >= wait;
	}

	public void MarkPing(DateTime now)
	{
		LastPingAtUtc = now;
	}
}

public enum FixedPartySaveMatch
{
	None,
	Unique,
	Ambiguous
}

public readonly record struct FixedPartySaveDecision(
	FixedPartySaveMatch Match,
	int Slot);

public static class FixedPartySaveMatcher
{
	public static FixedPartySaveDecision Decide(
		IReadOnlyList<SaveSlotSnapshot> slots,
		int expectedStartFloor,
		Func<SaveSlotSnapshot, bool> progressMatches,
		int? preferredSlot)
	{
		ArgumentNullException.ThrowIfNull(slots);
		ArgumentNullException.ThrowIfNull(progressMatches);
		List<SaveSlotSnapshot> matches = slots
			.Where(slot => !slot.Empty
				&& slot.StartFloor >= expectedStartFloor
				&& slot.StartFloor <= expectedStartFloor + 10
				&& progressMatches(slot))
			.GroupBy(slot => slot.Index)
			.Select(group => group.First())
			.ToList();
		if (matches.Count == 0)
		{
			return new FixedPartySaveDecision(FixedPartySaveMatch.None, -1);
		}
		if (preferredSlot.HasValue)
		{
			SaveSlotSnapshot? preferred = matches.Cast<SaveSlotSnapshot?>().FirstOrDefault(slot => slot!.Value.Index == preferredSlot.Value);
			if (preferred.HasValue)
			{
				// A previously observed/created slot is the strongest tie-breaker.
				return new FixedPartySaveDecision(FixedPartySaveMatch.Unique, preferred.Value.Index);
			}
		}
		return matches.Count == 1
			? new FixedPartySaveDecision(FixedPartySaveMatch.Unique, matches[0].Index)
			: new FixedPartySaveDecision(FixedPartySaveMatch.Ambiguous, -1);
	}
}

public sealed class FixedPartyOffsetLeases
{
	private readonly Dictionary<string, int> _leases = new(StringComparer.Ordinal);

	public bool AnyActive => _leases.Values.Any(count => count > 0);
	public int DistinctLeaseCount => _leases.Count(pair => pair.Value > 0);

	public void Acquire(string lease)
	{
		if (string.IsNullOrWhiteSpace(lease))
		{
			return;
		}
		_leases[lease] = _leases.TryGetValue(lease, out int count) ? count + 1 : 1;
	}

	public bool Release(string lease)
	{
		if (string.IsNullOrWhiteSpace(lease) || !_leases.TryGetValue(lease, out int count) || count <= 0)
		{
			return false;
		}
		if (count == 1)
		{
			_leases.Remove(lease);
		}
		else
		{
			_leases[lease] = count - 1;
		}
		return _leases.Count == 0;
	}

	public void Clear()
	{
		_leases.Clear();
	}
}

public readonly record struct FixedPartyRaiseCandidate(
	int PartyIndex,
	ulong EntityId,
	bool IsSelf,
	bool IsAlive,
	bool IsOnline,
	bool InDuty,
	bool HasPhoenixDown,
	bool HasPendingRaise,
	bool IsTargetable);

public static class FixedPartyRaisePolicy
{
	public const uint PhoenixDownItemId = 4570u;
	public const float UseDistance = 3.5f;
	public const int MaxRaiseAttemptsPerTarget = 2;
	public const int StabilizeMilliseconds = 350;

	public static bool IsEligibleContext(
		bool fixedPartyEnabled,
		bool inDungeon,
		bool bossFloor,
		bool bossCleared,
		bool inCombat,
		bool localPlayerAlive)
	{
		return fixedPartyEnabled && inDungeon && !bossFloor && !bossCleared && !inCombat && localPlayerAlive;
	}

	public static bool ShouldAttemptTarget(
		in FixedPartyRaiseCandidate self,
		in FixedPartyRaiseCandidate target,
		bool contextEligible,
		int attemptsThisFloor,
		bool deferredThisFloor)
	{
		return contextEligible
			&& !deferredThisFloor
			&& attemptsThisFloor < MaxRaiseAttemptsPerTarget
			&& self.IsAlive && self.IsOnline && self.InDuty && self.HasPhoenixDown
			&& !target.IsSelf && target.IsOnline && target.InDuty && !target.IsAlive
			&& !target.HasPendingRaise;
	}

	public static bool IsLowestEligibleActor(
		IReadOnlyList<FixedPartyRaiseCandidate> party,
		ulong selfEntityId,
		bool contextEligible,
		Func<ulong, int> attemptsFor,
		Func<ulong, bool> deferredFor)
	{
		FixedPartyRaiseCandidate? self = party.Cast<FixedPartyRaiseCandidate?>().FirstOrDefault(c => c!.Value.EntityId == selfEntityId);
		if (!self.HasValue || self.Value.IsSelf == false || !contextEligible)
		{
			return false;
		}
		if (!self.Value.IsAlive || !self.Value.IsOnline || !self.Value.InDuty || !self.Value.HasPhoenixDown)
		{
			return false;
		}
		foreach (FixedPartyRaiseCandidate candidate in party)
		{
			if (candidate.EntityId == selfEntityId || candidate.IsSelf || !candidate.IsAlive || !candidate.IsOnline || !candidate.InDuty || !candidate.HasPhoenixDown)
			{
				continue;
			}
			int attempts = attemptsFor(candidate.EntityId);
			bool deferred = deferredFor(candidate.EntityId);
			// Only an earlier able actor that is allowed to act can outrank self.
			FixedPartyRaiseCandidate target = party.FirstOrDefault(c => c.IsSelf == false && c.IsAlive == false && c.IsOnline && c.InDuty && !c.HasPendingRaise);
			if (target.EntityId != 0uL && ShouldAttemptTarget(candidate, target, contextEligible, attempts, deferred) && candidate.PartyIndex < self.Value.PartyIndex)
			{
				return false;
			}
		}
		return true;
	}
}

public sealed class FixedPartyRaiseTracker
{
	private readonly Dictionary<ulong, int> _attempts = new();
	private readonly HashSet<ulong> _deferred = new();
	private int _floor = int.MinValue;

	public int Attempts(ulong targetId) => _attempts.TryGetValue(targetId, out int count) ? count : 0;
	public bool IsDeferred(ulong targetId) => _deferred.Contains(targetId);

	public bool OnFloorChanged(int floor)
	{
		if (floor == _floor)
		{
			return false;
		}
		_floor = floor;
		_attempts.Clear();
		_deferred.Clear();
		return true;
	}

	public bool RecordAttemptFailed(ulong targetId)
	{
		int count = Attempts(targetId) + 1;
		_attempts[targetId] = count;
		if (count >= FixedPartyRaisePolicy.MaxRaiseAttemptsPerTarget)
		{
			_deferred.Add(targetId);
			return true;
		}
		return false;
	}

	public bool MarkDeferred(ulong targetId)
	{
		return _deferred.Add(targetId);
	}

	public void ResetTargetIfAlive(ulong targetId, bool alive)
	{
		if (alive)
		{
			_attempts.Remove(targetId);
			_deferred.Remove(targetId);
		}
	}

	public void Clear()
	{
		_attempts.Clear();
		_deferred.Clear();
		_floor = int.MinValue;
	}
}

public static class FixedPartyItemPolicy
{
	public static bool AllowsAutomaticFloorItems(FixedPartyOptions options)
	{
		return !(options.Enabled && options.Role == FixedPartyRole.Member);
	}

	public static bool AllowsPersonalRecoveryPotion(FixedPartyOptions options)
	{
		// Member-mode restriction is deliberately scoped to pomanders/stones;
		// personal recovery potions remain enabled.
		return true;
	}
}

public static class DungeonTerminology
{
	public static string SpecialItemTerm(uint dungeonId)
	{
		return dungeonId switch
		{
			1u => "魔陶器",
			2u => "魔陶器/魔石",
			3u => "魔陶器/亚灵体",
			4u => "魔陶器/魔香",
			_ => "魔陶器/特殊道具"
		};
	}
}

public static class FixedPartyPassagePolicy
{
	public static bool ShouldWait(bool fixedPartyEnabled, bool localInCircle, bool otherAliveInDutyOutsideCircle)
	{
		return fixedPartyEnabled && localInCircle && otherAliveInDutyOutsideCircle;
	}
}

public static class FixedPartyLeaderPolicy
{
	public static bool ShouldAttachManualDuty(bool fixedLeader, bool entered, bool inDuty, bool stateReadFailed, uint currentDungeonId, uint targetDungeonId)
	{
		return fixedLeader && !entered && !stateReadFailed && inDuty && currentDungeonId == targetDungeonId;
	}

	public static bool ShouldWaitLobbyGate(bool fixedLeader, bool entered, bool inDuty, bool allMembersReady)
	{
		return fixedLeader && !entered && !inDuty && !allMembersReady;
	}

	public static bool ShouldSendLobbyPing(bool fixedLeader, bool entered, bool inDuty, bool allMembersReady, bool pingDue)
	{
		return fixedLeader && !entered && !inDuty && !allMembersReady && pingDue;
	}
}

public static class FixedPartyManualDeletePolicy
{
	public const double OpenRetrySeconds = 1.75;
	public const double OpenTimeoutSeconds = 20.0;

	public static FixedPartySaveDecision DecideLeaderFallback(IReadOnlyList<SaveSlotSnapshot> slots, int entryFloor)
	{
		return FixedPartySaveMatcher.Decide(slots, entryFloor, slot => !string.IsNullOrWhiteSpace(slot.Progress), null);
	}

	public static bool ShouldAttemptOpen(DateTime nowUtc, DateTime nextAttemptUtc)
	{
		return nowUtc >= nextAttemptUtc;
	}

	public static bool IsOpenTimedOut(DateTime nowUtc, DateTime waitStartedUtc)
	{
		return waitStartedUtc != default && nowUtc - waitStartedUtc >= TimeSpan.FromSeconds(OpenTimeoutSeconds);
	}
}

public enum FixedPartySaveWindowAction
{
	UseOpenDeleteList,
	OpenFromMenu,
	AdvanceTalk,
	InteractNpc
}

public static class FixedPartySaveWindowPolicy
{
	public static FixedPartySaveWindowAction Decide(bool deleteListOpen, bool menuOpen, bool talkOpen)
	{
		if (deleteListOpen) return FixedPartySaveWindowAction.UseOpenDeleteList;
		if (menuOpen) return FixedPartySaveWindowAction.OpenFromMenu;
		if (talkOpen) return FixedPartySaveWindowAction.AdvanceTalk;
		return FixedPartySaveWindowAction.InteractNpc;
	}
}

public sealed class TemporaryOffsetLeaseSet
{
	private readonly object _gate = new();
	private readonly Dictionary<string, (float Target, DateTime StartedUtc)> _leases = new(StringComparer.Ordinal);

	public bool AnyActive { get { lock (_gate) return _leases.Count > 0; } }
	public int Count { get { lock (_gate) return _leases.Count; } }

	public void Acquire(string lease, float targetOffset, DateTime nowUtc)
	{
		if (string.IsNullOrWhiteSpace(lease)) return;
		if (!float.IsFinite(targetOffset)) targetOffset = 0f;
		targetOffset = Math.Clamp(targetOffset, -15f, 15f);
		lock (_gate)
			_leases[lease] = (targetOffset, _leases.TryGetValue(lease, out var existing) ? existing.StartedUtc : nowUtc);
	}

	public bool Release(string lease)
	{
		if (string.IsNullOrWhiteSpace(lease)) return false;
		lock (_gate) return _leases.Remove(lease);
	}

	public bool Contains(string lease) { lock (_gate) return _leases.ContainsKey(lease); }

	public bool TryGetStarted(string lease, out DateTime startedUtc)
	{
		lock (_gate)
		if (_leases.TryGetValue(lease, out var value)) { startedUtc = value.StartedUtc; return true; }
		startedUtc = default;
		return false;
	}

	public float EffectiveOffset(float configuredOffset)
	{
		float configured = float.IsFinite(configuredOffset) ? Math.Clamp(configuredOffset, -15f, 15f) : 0f;
		lock (_gate)
		{
			if (_leases.Count == 0) return configured;
			bool hasZero = false;
			float target = float.NaN;
			foreach (var value in _leases.Values)
			{
				if (Math.Abs(value.Target) <= 0.0001f) hasZero = true;
				if (!float.IsFinite(target) || Math.Abs(value.Target) < Math.Abs(target)) target = value.Target;
			}
			if (hasZero) return 0f;
			// Never deepen beyond the user's configured offset.
			return configured < 0f || configured > 0f ? Math.Max(target, configured) : Math.Max(target, configured);
		}
	}

	public void Clear() { lock (_gate) _leases.Clear(); }

	public static float ComputeEffectiveOffset(float configuredOffset, TemporaryOffsetLeaseSet leases)
	{
		return leases.EffectiveOffset(configuredOffset);
	}

	public static float ComputeAppliedOffset(float configuredOffset, TemporaryOffsetLeaseSet leases, bool hookActive)
	{
		if (!hookActive) return 0f;
		return ComputeEffectiveOffset(configuredOffset, leases);
	}
}

public static class YAxisOverlayPolicy
{
	public static bool ShouldDraw(float appliedOffset, bool inDeepDungeon, bool hasTemporaryLease)
	{
		if (!float.IsFinite(appliedOffset))
		{
			return false;
		}
		return inDeepDungeon && (Math.Abs(appliedOffset) > 0.0001f || hasTemporaryLease);
	}
}

public enum CombatOffsetLeasePhase
{
	None = 0,
	PullAggro = 1,
	FallbackKill = 2
}

public static class CombatOffsetRaisePolicy
{
	public const float RaiseOffset = -0.0001f;
	public const float StartFloor = -4.0f;
	public const float Step = 0.4f;
	public const float StallStep = 0.8f;
	public const float ScanStep = 0.2f;
	public const float SafetyMargin = 0.2f;
	public const float PullStationaryDriftThreshold = 1.0f;
	public static readonly TimeSpan OffsetFirstStallLimit = TimeSpan.FromSeconds(3.5);
	public static readonly TimeSpan OffsetRepeatStallLimit = TimeSpan.FromSeconds(2.5);
	public static readonly TimeSpan OffsetActionRejectedLimit = TimeSpan.FromSeconds(2.0);
	public static readonly TimeSpan OffsetRegionSearchLimit = TimeSpan.FromSeconds(1.5);

	public static float StartOffset(float configuredOffset)
	{
		return Math.Max(configuredOffset, StartFloor);
	}

	public static float NextShallower(float currentOffset)
	{
		return Math.Min(0f, currentOffset + Step);
	}

	public static float NextStallStep(float currentOffset)
	{
		return Math.Min(0f, currentOffset + StallStep);
	}

	public static TimeSpan GetNoProgressLimit(bool hasOffsetOrRaiseLease, bool recovering, bool hasRejectedActionForTarget, TimeSpan defaultInitialLimit, TimeSpan defaultRecoveringLimit)
	{
		if (!hasOffsetOrRaiseLease)
		{
			return recovering ? defaultRecoveringLimit : defaultInitialLimit;
		}
		if (hasRejectedActionForTarget)
		{
			return OffsetActionRejectedLimit;
		}
		return recovering ? OffsetRepeatStallLimit : OffsetFirstStallLimit;
	}

	public static bool ShouldEscalateStationaryPullToFallback(bool targetAggroed, float currentOffset, float targetDriftMeters, int completedAnchors)
	{
		return targetAggroed && currentOffset < RaiseOffset && completedAnchors >= 1 && targetDriftMeters < PullStationaryDriftThreshold;
	}

	public static bool CanReturnFromFallbackKill(TimeSpan elapsed, float playerMovedMeters, float targetMovedMeters, bool enteredFromStall)
	{
		if (elapsed < TimeSpan.FromSeconds(3.0))
		{
			return false;
		}
		if (enteredFromStall && playerMovedMeters < 3.0f && targetMovedMeters < 3.0f)
		{
			return false;
		}
		return true;
	}

	public static bool ShouldRaise(float currentOffset, bool hasCombatTarget, bool normalClear, bool offsetBlocked)
	{
		return hasCombatTarget && currentOffset < RaiseOffset && normalClear && offsetBlocked;
	}

	public static bool ShouldRaiseForAggroPull(float currentOffset, bool hasCombatTarget, bool targetAggroed, bool normalClear, bool offsetBlocked, bool attackRegionUnreachable)
	{
		return hasCombatTarget && !targetAggroed && currentOffset < RaiseOffset
			&& ((normalClear && offsetBlocked) || attackRegionUnreachable);
	}

	public static bool ShouldReleasePullAggroLease(CombatOffsetLeasePhase phase, bool targetAggroed, bool targetHpDropped)
	{
		return phase == CombatOffsetLeasePhase.PullAggro && (targetAggroed || targetHpDropped);
	}

	public static bool ShouldTryDoorwayPullBeforeFallback(bool targetAggroed, float currentOffset, bool pullExhausted)
	{
		return targetAggroed && currentOffset < RaiseOffset && !pullExhausted;
	}

	public static bool ShouldUseFallbackKillLease(bool targetAggroed, float currentOffset, bool pullExhausted)
	{
		return targetAggroed && currentOffset < RaiseOffset && pullExhausted;
	}

	public static float? FindStableOffset(float configuredOffset, Func<float, bool> isOffsetClear)
	{
		float start = StartOffset(configuredOffset);
		for (float offset = start; offset <= 0.0001f; offset = Math.Min(0f, offset + ScanStep))
		{
			if (isOffsetClear(offset))
			{
				return Math.Min(0f, offset + SafetyMargin);
			}
			if (offset >= 0f) break;
		}
		return null;
	}

	public static float RetryOffset(float leaseTarget)
	{
		return Math.Min(0f, leaseTarget + Step);
	}
}

public static class ChestOffsetFallbackPolicy
{
	public const float ChestInteractScanFloor = -2.0f;

	public static float? ChooseFirstOffset(float currentOffset, bool normalClear, bool offsetBlocked)
	{
		if (currentOffset < CombatOffsetRaisePolicy.RaiseOffset && normalClear && offsetBlocked)
			return CombatOffsetRaisePolicy.StartOffset(currentOffset);
		return 0f;
	}

	public static float NextInteractRetryOffset(float currentOffset)
	{
		if (!float.IsFinite(currentOffset) || currentOffset >= CombatOffsetRaisePolicy.RaiseOffset)
		{
			return 0f;
		}
		if (currentOffset < ChestInteractScanFloor - 0.05f)
		{
			return ChestInteractScanFloor;
		}
		if (currentOffset < -1.05f)
		{
			return -1.0f;
		}
		return 0f;
	}

	public static Vector3 ComputeNearChestProbePoint(Vector3 playerPosition, Vector3 chestPosition, float probeRadius = 1.2f)
	{
		float dx = playerPosition.X - chestPosition.X;
		float dz = playerPosition.Z - chestPosition.Z;
		float distSq = dx * dx + dz * dz;
		if (distSq <= probeRadius * probeRadius)
		{
			return playerPosition;
		}
		float dist = MathF.Sqrt(distSq);
		float scale = probeRadius / dist;
		return new Vector3(chestPosition.X + dx * scale, chestPosition.Y, chestPosition.Z + dz * scale);
	}
}

public static class OffsetSyncPulsePolicy
{
	public const double CooldownMs = 350.0;
	public const float MaxPulseDistance = 0.15f;

	public static bool ShouldPulse(bool offsetChanged, bool playerStationary, bool hasMovementInput, bool playerDead, DateTime nowUtc, DateTime lastPulseUtc)
	{
		return offsetChanged && playerStationary && !hasMovementInput && !playerDead
			&& (lastPulseUtc == default || (nowUtc - lastPulseUtc).TotalMilliseconds >= CooldownMs);
	}
}

public enum OffsetSyncPulseTickAction
{
	None,
	Start,
	Continue,
	Stop
}

public sealed class OffsetSyncPulseMachine
{
	private bool _hasPending;
	private float _pendingPrevious;
	private float _pendingNext;
	private DateTime _requestedUtc;
	private bool _hasRequestPos;
	private Vector3 _requestPos;
	private bool _hasLastPos;
	private Vector3 _lastPos;
	private bool _active;
	private DateTime _activeStartedUtc;
	private int _frames;
	private Vector3 _activeStartPos;
	private DateTime _lastPulseUtc;

	public bool IsActive => _active;
	public bool HasPending => _hasPending;

	public void Request(float previousEffective, float newEffective, DateTime nowUtc)
	{
		if (!float.IsFinite(previousEffective) || !float.IsFinite(newEffective)) return;
		if (Math.Abs(newEffective - previousEffective) <= 0.0001f) return;
		_pendingPrevious = previousEffective;
		_pendingNext = newEffective;
		_requestedUtc = nowUtc;
		_hasPending = true;
		_hasRequestPos = false;
	}

	public void Stop()
	{
		_hasPending = false;
		_active = false;
		_frames = 0;
		_hasRequestPos = false;
	}

	public OffsetSyncPulseTickAction Tick(Vector3 playerPos, bool isCasting, bool manualInput, bool pathActive, bool highPriorityOwner, bool playerDead, DateTime nowUtc)
	{
		Vector3 lastDelta = playerPos - _lastPos;
		float lastMove = MathF.Sqrt(lastDelta.X * lastDelta.X + lastDelta.Z * lastDelta.Z);
		bool stationary = _hasLastPos && lastMove < 0.005f;
		OffsetSyncPulseTickAction action = OffsetSyncPulseTickAction.None;
		if (_active)
		{
			_frames++;
			Vector3 moved = playerPos - _activeStartPos;
			float distance = MathF.Sqrt(moved.X * moved.X + moved.Z * moved.Z);
			if (isCasting || manualInput || playerDead || highPriorityOwner || distance >= 0.06f
				|| _frames >= 2 || (nowUtc - _activeStartedUtc).TotalMilliseconds >= 50.0)
			{
				Stop();
				action = OffsetSyncPulseTickAction.Stop;
			}
			else
			{
				action = OffsetSyncPulseTickAction.Continue;
			}
		}
		else if (_hasPending)
		{
			if (!_hasRequestPos)
			{
				_requestPos = playerPos;
				_hasRequestPos = true;
			}
			Vector3 pendingDelta = playerPos - _requestPos;
			float pendingMove = MathF.Sqrt(pendingDelta.X * pendingDelta.X + pendingDelta.Z * pendingDelta.Z);
			bool invalid = playerDead || manualInput || pathActive || highPriorityOwner || pendingMove >= 0.06f
				|| (nowUtc - _requestedUtc).TotalSeconds > 2.0 || Math.Abs(_pendingNext - _pendingPrevious) <= 0.0001f;
			if (invalid)
			{
				_hasPending = false;
				_hasRequestPos = false;
			}
			else if (!isCasting && stationary && OffsetSyncPulsePolicy.ShouldPulse(true, true, false, false, nowUtc, _lastPulseUtc))
			{
				_hasPending = false;
				_hasRequestPos = false;
				_active = true;
				_activeStartedUtc = nowUtc;
				_activeStartPos = playerPos;
				_frames = 0;
				_lastPulseUtc = nowUtc;
				action = OffsetSyncPulseTickAction.Start;
			}
		}
		_lastPos = playerPos;
		_hasLastPos = true;
		return action;
	}
}

public sealed class SpeedPauseLeaseSet
{
	private readonly HashSet<string> _leases = new(StringComparer.Ordinal);
	public bool IsPaused => _leases.Count > 0;
	public void Acquire(string lease) { if (!string.IsNullOrWhiteSpace(lease)) _leases.Add(lease); }
	public bool Release(string lease) => _leases.Remove(lease);
	public bool ShouldApply(bool configuredEnabled) => configuredEnabled && !IsPaused;
	public void Clear() => _leases.Clear();
}

public static class EurekaOrthosStormsPolicy
{
	public const int MinAggroedMobCount = 3;

	public static bool ShouldUse(
		uint dungeonId,
		FarmingMode? mode,
		bool bossFloor,
		int aggroedMobCount,
		int stockCount,
		bool isUsable,
		bool nativeActive,
		bool cooldownActive,
		bool hasPending,
		byte banId,
		FixedPartyOptions fixedParty)
	{
		return !bossFloor && aggroedMobCount >= MinAggroedMobCount && !cooldownActive &&
			CanRequest(dungeonId, mode, stockCount, isUsable, nativeActive, hasPending, banId, fixedParty);
	}

	public static bool CanRequest(uint dungeonId, FarmingMode? mode, int stockCount, bool isUsable,
		bool nativeActive, bool hasPending, byte banId, FixedPartyOptions fixedParty)
	{
		if (dungeonId != EurekaOrthosPolicy.DungeonId || !mode.HasValue || !Enum.IsDefined(mode.Value))
		{
			return false;
		}
		if (fixedParty.Enabled && fixedParty.Role == FixedPartyRole.Member)
		{
			return false;
		}
		return stockCount > 0
			&& isUsable
			&& !nativeActive
			&& !hasPending
			&& DeepDungeonFloorItemUsePolicy.CanUsePomanders(banId);
	}
}

public static class FixedPartyRevivePromptPolicy
{
	private static readonly string[] Dangerous = { "退出", "放弃", "退本", "删除", "离开副本", "退出", "放棄", "退本", "刪除", "離開副本", "abandon", "leave", "delete", "exit", "withdraw" };
	private static readonly string[] Revive = { "复活", "苏生", "接受复活", "復活", "蘇生", "接受復活", "revive", "raise", "resurrect" };

	public static bool ShouldConfirm(string? prompt)
	{
		if (string.IsNullOrWhiteSpace(prompt))
		{
			return false;
		}
		string text = prompt.Trim();
		if (Dangerous.Any(word => text.Contains(word, StringComparison.OrdinalIgnoreCase)))
		{
			return false;
		}
		return Revive.Any(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));
	}
}

public enum FixedPartyRaiseCastAction
{
	Continue,
	Success,
	Interrupted,
	Timeout
}

public sealed class FixedPartyRaiseCastState
{
	private bool _sawCasting;

	public FixedPartyRaiseCastAction Tick(bool isCasting, bool targetAlive, TimeSpan elapsed)
	{
		if (targetAlive)
		{
			return FixedPartyRaiseCastAction.Success;
		}
		if (isCasting)
		{
			_sawCasting = true;
			return elapsed >= TimeSpan.FromSeconds(14.0)
				? FixedPartyRaiseCastAction.Timeout
				: FixedPartyRaiseCastAction.Continue;
		}
		if (_sawCasting)
		{
			return FixedPartyRaiseCastAction.Interrupted;
		}
		return elapsed >= TimeSpan.FromSeconds(2.2)
			? FixedPartyRaiseCastAction.Interrupted
			: FixedPartyRaiseCastAction.Continue;
	}
}
