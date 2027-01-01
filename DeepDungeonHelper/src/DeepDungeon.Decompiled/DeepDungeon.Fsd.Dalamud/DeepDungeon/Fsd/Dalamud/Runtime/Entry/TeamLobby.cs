#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Dalamud.Game.Chat;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

internal readonly record struct TeamRoster(string Key, int Index, int Count, ulong Leader)
{
	// Count/Index deliberately describe the non-leaders (READY replies and room assignments).
    internal int PartySize => Count is >= 1 and <= 3 && Leader != 0 && Index >= -1 && Index < Count &&
        !string.IsNullOrEmpty(Key) ? Count + 1 : 0;

    internal static string WrongJob => L10n.Text("组队登顶支持远程物理、远程魔法和治疗职业。请检查全员职业。",
        "Party climbs support physical ranged, magical ranged and healer jobs. Check all party members.");
	internal const string LoadingJob = "正在等待队员职业信息加载。";
	internal const string LoadingParty = "请组成 2–4 人固定队，等待队伍与职业信息加载完成。";

	internal static bool TryRead(FarmingMode mode, FixedPartyRole role, out TeamRoster roster, out string error, bool allowUnloadedJobs = false)
	{
		roster = default;
		error = LoadingParty;
		var party = Service.PartyList;
		int length = party.Length;
		if (length > 4) { error = "组队模式最多支持 4 人。"; return false; }
		if (length < 2 || Service.LocalPlayer == null) return false;
		ulong self = (ulong)Service.PlayerState.ContentId;
		if (self == 0) return false;
		int leaderIndex = (int)party.PartyLeaderIndex;
		if (leaderIndex < 0 || leaderIndex >= length) return false;
		ulong leader = (ulong)(party[leaderIndex]?.ContentId ?? 0);
		List<ulong> ids = new();
		for (int i = 0; i < length; i++)
		{
			var p = party[i];
			if (p == null || p.ContentId == 0 || ids.Contains((ulong)p.ContentId)) return false;
			ids.Add((ulong)p.ContentId);
			uint job = (ulong)p.ContentId == self ? Service.LocalPlayer.ClassJob.RowId : p.ClassJob.RowId;
			// A remote party member's job may not be populated across zones.
            // Only travel can start with that field missing. TeamLobby still
            // performs the full check after arrival and again on duty entry.
            if (mode == FarmingMode.SpeedLeveling) continue;
            if (job == 0 && mode == FarmingMode.DeepProgression && allowUnloadedJobs && (ulong)p.ContentId != self) continue;
            if (job == 0 && mode == FarmingMode.DeepProgression)
			{
				error = LoadingJob;
				return false;
			}
			if (!TeamPolicy.AllowsJob(mode, job))
			{
				error = WrongJob;
				return false;
			}
		}
		return TryAssign(ids, self, leader, role, out roster, out error);
	}

	internal static bool TryAssign(IReadOnlyCollection<ulong> members, ulong self, ulong leader, FixedPartyRole role,
		out TeamRoster roster, out string error)
	{
		roster = default;
		error = "无法确认队伍成员和队长。";
		var ids = members.Distinct().ToList();
		if (members.Count is < 2 or > 4 || ids.Count != members.Count || ids.Contains(0UL)
			|| !Enum.IsDefined(role) || !ids.Contains(self) || !ids.Remove(leader)) return false;
		if ((leader == self) != (role == FixedPartyRole.Leader))
		{
			error = "所选职责与游戏队长不符。";
			return false;
		}
		ids.Sort();
		string key = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(leader + "/" + string.Join(",", ids))));
		roster = new(key, ids.IndexOf(self), ids.Count, leader);
		error = "";
		return true;
	}
}

internal readonly record struct LobbyMember(ulong Id, string Name, uint WorldId, string WorldName);

internal static class TeamLobbyChat
{
	internal static bool MatchesField(ReadOnlySpan<char> field, ReadOnlySpan<char> expected)
    {
        if (field.Length != 10 || expected.Length != 10) return false;
        int missing = 0;
        for (int i = 0; i < 10; i++)
        {
            if (field[i] is '*' or '＊') { if (++missing > 3) return false; }
            else if (!Uri.IsHexDigit(field[i]) || field[i] != expected[i]) return false;
        }
        return true;
    }

    internal static string? ReadPayload(string line, string prefix, char expectedDirection = '\0')
    {
        string text = FixedPartyChatIdentity.Normalize(line).Replace('＊','*');
        int roster = prefix.Length - 11;
        if (roster < 1 || text.Length != prefix.Length + 13 || text[^1] != ']' ||
            !text.AsSpan(0,roster).SequenceEqual(prefix.AsSpan(0,roster)) ||
            text[prefix.Length-1] != ':' || !MatchesField(text.AsSpan(roster,10), prefix.AsSpan(roster,10))) return null;
        string payload = text[prefix.Length..^1];
        // Only the party identity check in Receive can disambiguate a masked direction.
        if (payload[0] == '*' && expectedDirection is 'P' or 'R') payload = expectedDirection + payload[1..];
        return payload[0] is 'P' or 'R' && payload[1] == ':' &&
            MatchesField(payload.AsSpan(2),payload.AsSpan(2)) ? payload : null;
	}

	internal static ulong ResolveSender(IReadOnlyList<LobbyMember> party, ulong self, bool fromPartyMember,
		string sender, string? linkedName, uint linkedWorld, out string source)
	{
		source = "unresolved";
		if (self == 0 || party.Count is < 2 or > 4 || !party.Any(p => p.Id == self)) return 0;
		ulong match = 0;
		bool linked = !string.IsNullOrWhiteSpace(linkedName);
		foreach (var p in party)
		{
			bool matches = linked
				? string.Equals(linkedName, p.Name, StringComparison.OrdinalIgnoreCase)
					&& (linkedWorld == 0 || linkedWorld == p.WorldId)
				: FixedPartyChatIdentity.MatchesMember(sender, p.Name, p.WorldName);
			if (!matches) continue;
			if (match != 0 || p.Id == 0) { source = "ambiguous"; return 0; }
			match = p.Id;
		}
		if (match != 0)
		{
			source = linked ? "player-link" : "sender-name";
			return match;
		}
		// Only a game-classified teammate in a verified duo is unambiguous.
		// Never override a conflicting player link or guess among multiple peers.
		if (!linked && fromPartyMember && party.Count == 2)
		{
			source = "duo-party-member";
			return party[0].Id == self ? party[1].Id : party[0].Id;
		}
		return 0;
	}
}

// Only the party leader opens the entry menu. Readiness expires and is scoped
// to this specific attempt, party, dungeon, mode and ten-floor segment.
internal sealed class TeamLobby : IDisposable
{
	private readonly FarmingPlan _plan;
    private readonly TargetHoardParty? _directed;
    private readonly ClimbAgreement? _climb;
    private readonly bool _summit;
    private bool RequiresAgreement => _directed!=null || _climb!=null || _summit;
    internal int SharedMask => _directed?.SharedMask ?? 0;
	private readonly string _prefix;
	private DateTime _issued;
    private string _nonce = Guid.NewGuid().ToString("N")[..10];
	private readonly Dictionary<ulong, DateTime> _ready = new();
	private string? _challenge;
    private string? _replied;
    private DateTime _repliedAt;
	private DateTime _received;
	private DateTime _lastSend;
	private DateTime? _unavailableSince;
	private string? _rosterIssue;

	internal static bool WaitForRoster(string error, TimeSpan elapsed) =>
		error switch
		{
			TeamRoster.LoadingJob or TeamRoster.LoadingParty => elapsed < TimeSpan.FromSeconds(90),
			_ when error==TeamRoster.WrongJob => elapsed < TimeSpan.FromSeconds(3),
			_ => false
		};

	private DateTime _lastCheck;
	private DateTime _start = DateTime.UtcNow;
    private bool _challengeReceived;
    // A party member already at the entrance can be waiting for a much
    // longer walk from another crystal. Do not extend the READY lifetime.
    internal static TimeSpan LobbyTimeout(bool waitingForLeader, bool automatic) =>
        waitingForLeader && automatic ? TimeSpan.FromMilliseconds(EntranceRouteState.TravelTimeoutMs)
            : TimeSpan.FromMinutes(3);
	private bool _accepted;
	private DateTime _checkingEntry;
	private bool _closed;
	private readonly RunContext _context;
	private readonly int _floor;
	private string? _lastIssue;
	private string? _replyHold;
	private readonly string _origin;
	private bool _verified, _warned;
	private DateTime _pingSent, _lastMismatchNotice, _nextProgress;
	private string? _waitReason;
	private int? _otherFloor;
	private int _pingsReceived, _repliesSent;

	internal void MemberVerified()
	{
		if (!_plan.TeamMember || _verified || _closed) return;
		_verified = true;
		Trace("save-verified");
	}

	private void Waiting(DateTime now, string reason)
	{
		if (_waitReason != reason || now >= _nextProgress)
		{
			_nextProgress = now.AddSeconds(10);
			_waitReason = reason;
			Trace("waiting",reason);
		}
		if (!_warned && !_accepted && now - _start >= TimeSpan.FromSeconds(150))
		{
			_warned = true;
			Trace("export-before-timeout",reason);
			Service.Chat?.Print(TeamLobbyStatus.PreserveLog(_floor));
		}
	}

	private void Trace(string action, string? detail = null)
	{
		_context.RecordDiagnostic?.Invoke("team-lobby", new
		{
			action, detail, role = _plan.FixedParty.Role.ToString(), dungeon = _plan.DungeonId,
			mode = _plan.Mode.ToString(), rush = _plan.SummitRush, floor = _floor, ready = ReadyCount(_ready, DateTime.UtcNow),
			expected = _plan.MemberCount, accepted = _accepted, challengePending = _challenge != null,
			source = _origin, entranceReady = _context.Entrance.Ready, listening = !_closed,
			memberVerified = _plan.TeamMember ? (bool?)_verified : null, replied = _repliesSent > 0,
			pingsReceived = _pingsReceived, repliesSent = _repliesSent, advertisedFloor = _otherFloor,
			lastValidPingSeconds = TeamLobbyStatus.Age(_plan.TeamMember ? _received : _pingSent, DateTime.UtcNow),
			waitReason = _waitReason
		});
	}

	internal TeamLobby(FarmingPlan plan, int floor, RunContext context, string origin, TargetHoardParty? directed=null, ClimbAgreement? climb=null, bool summit=false)
	{
		_origin = origin;
		_context = context;
		_floor = floor;
		_plan = plan;
		_directed=directed;
        _climb=climb;
        _summit=summit;
        _prefix = summit ? SummitPrefix(plan,floor) : climb?.Prefix ?? directed?.Prefix(floor) ?? Prefix(plan, floor);
		ChatEvents.Message += Receive;
		Trace("listening");
	}

	// A new high-entrance save must never satisfy an ordinary party resuming
	// at the same floor. Existing team modes keep their original wire format.
	internal static string Header(FarmingPlan plan) =>
		$"[DDHT:{plan.ClimbMarker}{(plan.IsSavedClimb && plan.IsTeam ? "B" : "")}{plan.DungeonId}:{(int)plan.Mode}{(plan.IsTeam && plan.SummitRush ? "S" : "")}:";

    internal static string SummitPrefix(FarmingPlan plan,int floor) =>
        "[DDHT:E"+Prefix(plan,floor)["[DDHT:".Length..];

	internal static string Prefix(FarmingPlan plan, int floor) =>
		$"{Header(plan)}{floor}:{plan.TeamRoster[..10]}:";

	internal static int ReadyCount(Dictionary<ulong, DateTime> ready, DateTime now) =>
		ready.Values.Count(t => (now - t).TotalSeconds is >= 0 and < 18);

	internal static bool ChallengeCurrent(DateTime received, DateTime now) =>
		received != default && (now - received).TotalSeconds is >= 0 and < 12;

	internal static bool MatchesReply(string payload, ulong sender, ulong self, string nonce) =>
		sender != 0 && sender != self && (payload == "R:" + nonce ||
            (payload.StartsWith("R:", StringComparison.Ordinal) && TeamLobbyChat.MatchesField(payload.AsSpan(2), nonce)));

    internal static bool Fresh(DateTime issued, DateTime now) =>
        issued != default && (now-issued).TotalSeconds is >= 0 and < 18;

	internal static bool RegisterReply(Dictionary<ulong, DateTime> ready, string payload, ulong sender,
		ulong leader, string nonce, DateTime now)
	{
		if (!MatchesReply(payload, sender, leader, nonce)) return false;
		ready[sender] = now;
		return true;
	}

	internal bool Update(RunContext context)
	{
		if (context.Duty.IsTransitioning || context.Duty.StateReadFailed || GameState.DutyState.IsClientTransitioning) return false;
		DateTime now = DateTime.UtcNow;
		if (context.Duty.IsInDuty && _climb?.Inside!=true)
		{
			if (!_accepted) return Stop(context, "未完成组队确认，请手动核对副本。");
			if (_checkingEntry == default) _checkingEntry = now;
			if (TeamRoster.TryRead(_plan.Mode, _plan.FixedParty.Role, out var entered, out var reason)
				&& entered.Key == _plan.TeamRoster) return true;
			context.StatusLine = "正在核对入场队伍及职业";
			if ((now - _checkingEntry).TotalSeconds < 15 || WaitForRoster(reason, now - _checkingEntry)) return false;
			return Stop(context, reason.Length == 0 ? "入场队伍不符，请手动核对。" : reason);
		}
		if (_unavailableSince != null && (now - _lastCheck).TotalMilliseconds < 500) return false;
		if ((now - _lastCheck).TotalMilliseconds >= 500)
		{
			if (!TeamRoster.TryRead(_plan.Mode, _plan.FixedParty.Role, out var party, out string error) || party.Key != _plan.TeamRoster)
			{
				if (_rosterIssue != error)
				{
					Trace("roster-unavailable", error);
					_rosterIssue = error;
					_unavailableSince = now;
				}
				_unavailableSince ??= now;
				_lastCheck = now;
				if (WaitForRoster(error, now - _unavailableSince.Value) && (now - _start).TotalMinutes < 3)
				{
					context.StatusLine = error == TeamRoster.WrongJob ? "正在复核队员职业" : "等待队员过场及职业信息加载";
					return false;
				}
				Trace("roster-invalid", error);
				return Stop(context, error.Length == 0 ? "队伍已变化，停止组队入场。"
					: error is TeamRoster.LoadingJob or TeamRoster.LoadingParty ? "等待队伍加载超时，请确认全员已出本并检查队伍。" : error);
			}
			if (_unavailableSince != null) Trace("roster-restored");
			_rosterIssue = null;
			_unavailableSince = null;
			_lastCheck = now;
		}
		if (_accepted && !_plan.TeamMember) return true;
		if (now - _start > LobbyTimeout(_plan.TeamMember && !_challengeReceived,context.Configuration.AutoTravelToEntrance))
		{
			Trace("timeout", _lastIssue);
			return Stop(context, _lastIssue ?? (_summit
                ? L10n.Text("未确认全员登顶奖励，停止并保留存档。","Party rewards unconfirmed. Stopped with saves kept.")
                : L10n.Text("组队确认超时，请核对队伍、职责、模式、起始层及循环次数。","Ready check timed out. Check party, roles, mode, floor and repeat limit.")));
		}
		if (_plan.TeamMember)
		{
			if (!_verified) { Waiting(now,"checking-save"); return false; }
			if (_challenge != null && !ChallengeCurrent(_received, now))
			{
				_challenge = null;
				Trace("ping-expired");
			}
			if (_challenge != null && (now - _lastSend).TotalSeconds >= 3)
			{
				// A delayed dialog may have appeared after the final clear sample.
				// Keep listening, but do not acknowledge it or interfere with a valid pop.
				string? hold = _climb?.Inside==true ? null : FixedPartySaveWindowOpener.MemberBlock() ?? FixedPartySaveWindowOpener.VisibleLayer();
				if (hold != null)
				{
					if (_replyHold != hold) Trace("reply-held", hold);
					_replyHold = hold;
					Waiting(now,"interaction-" + hold);
					if (!_accepted) context.StatusLine = L10n.Text("等待交互结束后回复队长，请检查入口对话。", "Close entrance dialogs before replying to the leader.");
					return _accepted;
				}
				_replyHold = null;
				_lastSend = now;
				if (SendChallenge("R:",_challenge))
                {
                    if (!RequiresAgreement) _accepted=true;
                    else { _replied=_challenge; _repliedAt=now; }
					_repliesSent++;
					_waitReason = null;
					_challenge = null;
					Trace("reply-sent");
				}
				else Trace("reply-send-failed");
			}
			if (!_accepted)
			{
				Waiting(now,_otherFloor.HasValue ? "floor-mismatch" : _challenge != null ? "reply-pending" :
					_received == default ? "no-valid-ping" : "waiting-new-ping");
				context.StatusLine = _lastIssue ?? (_summit ?
                    L10n.Text("等待队长核对全员登顶奖励。","Waiting for party reward verification.") : _climb!=null ?
                    (_climb.Inside ? L10n.Text("等待队长核对当前楼层和队伍。","Waiting for the leader to verify the current floor.") :
                        L10n.Text("已核对我的存档，等待队长匹配共同层段。","Save checked. Waiting for the leader to match floors.")) :
                    _directed?.IsSettlement==true
                    ? L10n.Text("等待队长核对全员实收。","Waiting for the leader to verify all receipts.")
                    : TeamLobbyStatus.Waiting(_floor,true,0,_plan.MemberCount,
					TeamLobbyStatus.Age(_received,now)));
			}
			return _accepted;
		}
		if (_issued != default && !Fresh(_issued, now))
        {
            _ready.Clear();
            _nonce = Guid.NewGuid().ToString("N")[..10];
            _issued = default;
        }
        int ready = ReadyCount(_ready, now);
		if (ready == _plan.MemberCount)
        {
            if (_climb!=null)
            {
                if (!_climb.Choose(_ready.Keys,out var failure)) return Stop(context,failure);
                if ((now-_lastSend).TotalSeconds<1.5) return false;
                _lastSend=now;
                string done=TargetHoardParty.CommitPrefix(_prefix)+"P:"+_nonce+"]";
                if (!FixedPartyChatTransceiver.Send(_climb.Extend(done,true))) return false;
                Trace("climb-agreement",_climb.Inside?"in-duty":"save");
            }
            if (_directed!=null)
            {
                if (_directed.SharedMask==0) return Stop(context,L10n.Text("没有共同可用入口，已保留存档。","No common entrance. Saves preserved."));
                if ((now-_lastSend).TotalSeconds<1.5) return false;
                _lastSend=now;
                string done=TargetHoardParty.CommitPrefix(_prefix)+"P:"+_nonce+"]";
                if(!FixedPartyChatTransceiver.Send(_directed.Extend(done,true))) return false;
                Trace("target-agreed",_directed.IsSettlement?"receipts":"entrance");
                context.RecordDiagnostic?.Invoke("target-hoard-party",new {stage=_directed.IsSettlement?"receipts":"entry",
                    ready, commonEntrances=_directed.SharedMask, floor=_floor});
            }
            if (_summit)
            {
                if ((now-_lastSend).TotalSeconds<1.5) return false;
                _lastSend=now;
                if (!FixedPartyChatTransceiver.Send(TargetHoardParty.CommitPrefix(_prefix)+"P:"+_nonce+"]")) return false;
                Trace("summit-confirmed");
            }
			_accepted = true;
			_waitReason = null;
			Trace("all-ready");
			return true;
		}
		Waiting(now,"missing-replies");
		context.StatusLine = (_climb!=null ?
            (_climb.Inside ? L10n.Text($"接手当前层 · 队员就绪 {ready}/{_plan.MemberCount}",$"Taking over · ready {ready}/{_plan.MemberCount}") :
                L10n.Text($"匹配共同层段 · 队员核档 {ready}/{_plan.MemberCount}",$"Matching party saves · {ready}/{_plan.MemberCount} checked")) :
            _summit ? L10n.Text($"核对全员登顶奖励 · {ready}/{_plan.MemberCount}",
                $"Party rewards · {ready}/{_plan.MemberCount} verified") :
            _directed?.IsSettlement==true
            ? L10n.Text($"核对全员实收 · {ready}/{_plan.MemberCount}",$"Checking group receipts · {ready}/{_plan.MemberCount}")
            : TeamLobbyStatus.Waiting(_floor,false,ready,_plan.MemberCount,null)) + (_lastIssue == null ? "" : "，" + _lastIssue);
		if ((now - _lastSend).TotalSeconds >= 8)
		{
			_lastSend = now;
			bool sent = SendChallenge("P:",_nonce);
			if (sent)
			{
				_pingSent = now;
				if (_issued == default) _issued = now;
			}
            Trace(sent ? "ping-sent" : "ping-send-failed");
		}
		return false;
	}

	private static bool Stop(RunContext ctx, string reason)
	{
		ctx.StatusLine = reason;
		ctx.StatusIsError = true;
		return false;
	}

	private bool SendChallenge(string direction,string nonce)
    {
        string message=_prefix+direction+nonce+"]";
        if (_climb!=null) message=_climb.Extend(message);
        if (_directed!=null)
        {
            message=_directed.Extend(message);
            if (_directed.SharedMask==0)
            {
                _lastIssue=L10n.Text("队员入口解锁信息不可用，未发送就绪。","Entry progress unavailable. Ready reply withheld.");
                return false;
            }
        }
        return FixedPartyChatTransceiver.Send(message);
    }

    private void Receive(IChatMessage message)
	{
		if (_closed || (RequiresAgreement && _accepted) || message.LogKind is not (XivChatType.Party or XivChatType.CrossParty)) return;
		try
		{
			string line = message.OriginalMessage.IsEmpty ? message.Message?.TextValue ?? "" : message.OriginalMessage.ToString();
			if (!line.Contains("[DDHT:", StringComparison.Ordinal)) return;
			HoardOffer offer=default;
            if (_directed!=null && !_directed.Split(ref line,out offer)) return;
            PartyClimbSlots climbOffer=default;
            if (_climb!=null && !_climb.Split(ref line,out climbOffer)) return;
            bool commit=RequiresAgreement && _plan.TeamMember && line.StartsWith("[DDHT:V",StringComparison.Ordinal);
            // ReadPayload checks the complete mode, round and repeat limit verbatim.
            // Preserve the existing party roster and nonce handling for masked chat.
            string? payload = TeamLobbyChat.ReadPayload(line,commit?TargetHoardParty.CommitPrefix(_prefix):_prefix,
                _plan.TeamMember ? 'P' : 'R');
            if (commit && !TargetHoardParty.CanCommit(_replied,_repliedAt,payload,DateTime.UtcNow)) return;
			int advertised = 0;
			if (payload == null && (RequiresAgreement || !TeamLobbyStatus.OtherFloor(line,_plan,_floor,out advertised)))
			{
				Trace("marker-mismatch", line.IndexOfAny(['*','＊']) >= 0 ? "masked" : "format");
				return;
			}
			if (payload != null && (payload[0] == 'P') != _plan.TeamMember) return;
			if (!_plan.TeamMember && (payload == null || !Fresh(_issued, DateTime.UtcNow) || !TeamLobbyChat.MatchesField(payload.AsSpan(2), _nonce))) { Trace("stale-reply"); return; }

			if (!TeamRoster.TryRead(_plan.Mode, _plan.FixedParty.Role, out var current, out _)
				|| current.Key != _plan.TeamRoster)
			{
				Trace("roster-mismatch");
				return;
			}
			ulong self = Service.PlayerState.ContentId;
			var members = new List<LobbyMember>(4);
			for (int i = 0; i < Service.PartyList.Length; i++)
			{
				var p = Service.PartyList[i];
				if (p == null) { Trace("party-unavailable"); return; }
				members.Add(new((ulong)p.ContentId, p.Name.TextValue, p.World.RowId, p.World.ValueNullable?.Name.ToString() ?? ""));
			}
			var sender = message.OriginalSender.IsEmpty ? message.Sender : SeString.Parse(message.OriginalSender.Data.Span);
			var player = sender?.Payloads.OfType<PlayerPayload>().FirstOrDefault();
			ulong id = TeamLobbyChat.ResolveSender(members, self, message.SourceKind == XivChatRelationKind.PartyMember,
				sender?.TextValue ?? "", player?.PlayerName, player?.World.RowId ?? 0, out string source);
			if (id == 0 || id == self || (_plan.TeamMember && id != current.Leader))
			{
				_lastIssue = "无法核对暗号发言人，请检查队伍和聊天插件。";
				Trace("sender-rejected", source + "/" + message.SourceKind);
				return;
			}
			if (payload == null)
			{
				if (!TeamLobbyStatus.FromLeader(id,self,current,_plan) || _accepted) return;
				// Diagnostic only. Never promote a mismatched ping to a challenge.
				_challenge = null;
				_otherFloor = advertised;
				_lastIssue = TeamLobbyStatus.Mismatch(advertised,_floor);
				Trace("floor-mismatch",source);
				if (DateTime.UtcNow - _lastMismatchNotice >= TimeSpan.FromSeconds(30))
				{
					_lastMismatchNotice = DateTime.UtcNow;
					Service.Chat?.Print("[DDH] " + _lastIssue);
				}
				return;
			}
			if (_climb!=null && (!_verified && _plan.TeamMember || !_climb.Receive(id,climbOffer,commit)))
            {
                Trace("climb-offer-rejected");
                return;
            }
            if (_directed!=null && !_directed.Agree(id,offer))
            {
                _lastIssue=L10n.Text("定向挖宝的目标或本轮实收不一致，已暂停确认。","Target or receipt mismatch. Ready check withheld.");
                _challenge=null;
                _ready.Remove(id);
                _replied=null;
                Trace("target-mismatch");
                return;
            }
            if (commit)
            {
                if (!_verified || _directed?.SharedMask==0 || _climb?.Agreed==0) return;
                _accepted=true;
                _replied=null;
                _challenge=null;
                Trace(_summit?"summit-confirmed-member":_climb!=null?"climb-agreement-received":"target-agreement-received");
                return;
            }
            _otherFloor = null;
			_lastIssue = null;
			_waitReason = null;
			if (_plan.TeamMember)
			{
				_pingsReceived++;
				_challenge = payload[2..];
                _received = DateTime.UtcNow;
                if(!_challengeReceived && _context.Configuration.AutoTravelToEntrance)_start=_received;
                _challengeReceived=true;
				Trace("ping-received", source);
			}
			else if (RegisterReply(_ready, payload, id, current.Leader, _nonce, DateTime.UtcNow))
			{
				Trace("reply-received", source);
			}
		}
		catch (Exception ex)
		{
			Trace("receive-error", ex.GetType().Name);
			Service.Log.Warning("[TeamLobby] " + ex.GetType().Name);
		}
	}

	public void Dispose()
	{
		if (_closed) return;
		_closed = true;
		ChatEvents.Message -= Receive;
	}
}
