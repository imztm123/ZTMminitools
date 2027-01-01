#nullable enable
using System;
using System.Globalization;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

// Diagnostic only. Neither the advertised floor nor a chat message grants save ownership.
internal static class TeamLobbyStatus
{
    internal static string Source(FarmingSession session) =>
        session.ConfirmResume != null ? "resume" : session.Plan.IsSavedClimb && session.Plan.IsTeam ? "party-climb" : session.OwnedSlot >= 0 && session.NextFloor != session.Plan.StartFloor
            ? "continued" : "new";

    internal static bool OtherFloor(string line, FarmingPlan plan, int local, out int advertised)
    {
        advertised = 0;
        if (!plan.TeamMember || plan.TeamRoster.Length < 10) return false;
        string text = FixedPartyChatIdentity.Normalize(line);
        string head = TeamLobby.Header(plan);
        if (!text.StartsWith(head,StringComparison.Ordinal)) return false;
        var rest = text.AsSpan(head.Length);
        int end = rest.IndexOf(':');
        if (end is < 1 or > 3 || !int.TryParse(rest[..end],NumberStyles.None,CultureInfo.InvariantCulture,out int floor)
            || floor == local || floor < 1 || floor > plan.MaxFloor - 9 || floor % 10 != 1) return false;
        // For a mismatch hint require the exact roster and direction, even if the
        // normal receiver could understand a partially masked marker.
        string prefix = TeamLobby.Prefix(plan,floor);
        if (!text.StartsWith(prefix + "P:",StringComparison.Ordinal) ||
            TeamLobbyChat.ReadPayload(text,prefix) is not { Length: 12 } payload || payload.Contains('*')) return false;
        advertised = floor;
        return true;
    }

    internal static bool FromLeader(ulong from, ulong self, TeamRoster team, FarmingPlan plan) =>
        from != 0 && from != self && from == team.Leader && MemberSaveCheck.SameTeam(plan,team);

    internal static string Mismatch(int remote, int local) =>
        L10n.Text($"队长等待第 {remote} 层，你当前是第 {local} 层。请核对存档，有暂停记录时从原记录续跑。",
            $"The leader is waiting for floor {remote}. You are on floor {local}. Check saves and resume your paused run if available.");

    internal static int? Age(DateTime ping, DateTime now) =>
        ping == default || now < ping ? null : (int)(now-ping).TotalSeconds;

    internal static string Waiting(int floor, bool member, int ready, int expected, int? age)
    {
        if (!member)
            return L10n.Text($"第 {floor} 层，等待队员回执 {ready}/{expected}", $"Floor {floor}, waiting for replies {ready}/{expected}");
        return age.HasValue
            ? L10n.Text($"第 {floor} 层，已核档，距上次有效请求 {age} 秒，等待当轮确认。",
                $"Floor {floor}, save verified. Last valid ping {age}s ago. Waiting for confirmation.")
            : L10n.Text($"第 {floor} 层，已核档，正在监听，尚未收到有效的队长请求。",
                $"Floor {floor}, save verified. Listening for a valid leader ping.");
    }

    internal static string PreserveLog(int floor) =>
        L10n.Text($"[DDH] 第 {floor} 层仍在等待组队确认。请在停止或重开前导出本轮日志，核对双方目标层。不要重置存档。",
            $"[DDH] Still waiting for the party on floor {floor}. Export this run before restarting. Check both floors and keep your saves.");
}
