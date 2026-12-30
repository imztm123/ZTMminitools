#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

internal readonly record struct SprintFrame(bool Combat, bool Dead, bool ZoneBlocked, bool Casting, bool Queued,
    bool AnimationLock, bool Mechanic, bool Gaze, bool ActionAvailable, bool Active, bool? SkillReady, HashSet<uint>? Skips);

internal readonly record struct SprintOperations(SprintFloorPriority Floor, bool Potion, bool PotionUncertain,
    string? DedicatedError, string? GenericError, bool Food, bool Leaving, bool Bridge, bool Orbit, bool DutyReadFailed)
{
    internal bool Priority => Potion || PotionUncertain || Food || Leaving || Bridge || DutyReadFailed || Floor.BlocksAutoSprint;
    internal string Reason => Orbit ? "orbit" : PotionUncertain ? "potion-unknown" : Potion ? "potion" :
        Food ? "food" : DutyReadFailed ? "duty-read" : Leaving || Bridge ? "duty" : Floor.ItemSent ? "item-request" : Floor.ItemPending ? "item-confirm" :
        Floor.InteractionFrame ? "chest-call" : Floor.RetryWaiting > 0 ? "hoard-backoff" :
        Floor.Intuition ? "intuition" : Floor.BlocksAutoSprint ? "chest" : "";
}

internal sealed class SprintReportGate
{
    private long _since, _last;
    private string? _reason, _notified;
    private int _details, _event;
    private bool _written;
    internal void ResetLog() { _written = false; _reason = null; }
    internal long Duration(long now) => Math.Max(0, now - _since);

    internal bool Write(long now, string reason, int details, int eventKey)
    {
        if (_reason != reason || now < _since)
        {
            _reason = reason;
            _since = now;
        }
        // Submit/confirm/timeout/recovery edges are retained even on adjacent frames.
        // Routine lock and targeting changes are sampled at most once per second.
        if (_written && eventKey == _event && now >= _last &&
            (now - _last < 1000 || details == _details && now - _last < 30000)) return false;
        _details = details;
        _event = eventKey;
        _last = now;
        _written = true;
        return true;
    }

    internal bool Notify(string reason)
    {
        if (string.IsNullOrEmpty(reason)) { _notified = null; return false; }
        if (reason == _notified) return false;
        _notified = reason;
        return true;
    }
}

internal sealed partial class AutoSprintController
{
    private readonly SprintReportGate _report = new();
    private SprintFrame _frame;
    private string _stage = "idle";
    private string? _exceptionType;
    private Action<string,object>? _recorder;

    private void Stage(string stage, HashSet<uint>? blocked)
    {
        _stage = stage;
        TraceSprint(stage, blocked!);
    }

    private string StopCode => _permanentlyDisabled ? "native-disabled" : _dispatch.AutoStoppedReason;
    internal string StopMessage => Notice(StopCode, L10n.English, L10n.Traditional);

    internal static string Notice(string code, bool english, bool traditional)
    {
        if (code == "submission-uncertain")
            return english ? "Auto-sprint paused. The previous request is unconfirmed. No automatic retry. Export the run log."
                : traditional ? "自動衝刺已暫停。上次請求結果不明，為避免重複操作，請匯出日誌。"
                : "自动冲刺已暂停。上次请求结果不明，为避免重复操作，请导出日志。";
        if (code == "status-timeout-streak")
            return english ? "Auto-sprint paused after three missing confirmations. Check Sprint manually or export the run log."
                : traditional ? "連續三次未確認衝刺狀態，已暫停自動衝刺。請手動確認衝刺是否生效，或匯出日誌。"
                : "连续三次未确认冲刺状态，已暂停自动冲刺。请手动确认冲刺是否生效，或导出日志。";
        return english ? "Auto-sprint paused. The game interface is unavailable. Export the run log."
            : traditional ? "自動衝刺已暫停，遊戲介面無法使用。請匯出日誌。"
            : "自动冲刺已暂停，游戏接口不可用。请导出日志。";
    }

    internal void ReportFrame(RunContext? context, in DeepDungeonStateSnapshot state, in SprintOperations ops)
    {
        var movement = _configuration.InspectMovement();
        var settings = movement.Selected;
        var stop = StopCode;
        if (stop.Length == 0) _report.Notify("");
        else if (IsOperationalOwner && state.IsValid && state.IsInDuty && state.IsInDeepDungeonTerritory &&
                 !state.IsTransitioning && settings.AutoSprint && !ops.Orbit && _report.Notify(stop))
            Service.Chat?.Print("[DDH] " + StopMessage);
        var record = context?.RecordDiagnostic;
        if (record == null)
        {
            _recorder = null;
            return;
        }
        var f = _frame;
        var p = ops.Floor;
        var d = _dispatch;
        string priority = ops.Reason;
        string reason = !settings.AutoSprint ? "off" : ops.Orbit ? "orbit" : stop.Length != 0 ? stop :
            _stage == "priority" && priority.Length != 0 ? priority : _stage;
        var plan = context!.FarmingPlan;
        long now = Environment.TickCount64;
        double time = SecondsSinceOrigin(Stopwatch.GetTimestamp());
        int skips = 0;
        if (f.Skips != null) foreach (uint id in f.Skips) skips ^= (int)id;
        int details = HashCode.Combine(reason, priority, p.Task, p.Chest, p.RetryWaiting, skips,
            HashCode.Combine(f.Combat, f.Dead, f.Queued, f.AnimationLock, f.Mechanic, f.Gaze, f.Casting, f.SkillReady),
            HashCode.Combine(ops.DedicatedError,ops.GenericError,p.RetryPending,p.Intuition,p.ItemPending,ops.DutyReadFailed));
        int edges = HashCode.Combine(stop, d.LastSubmissionAtSeconds, d.LastStatusConfirmationAtSeconds,
            d.LastStatusTimeoutAtSeconds, d.LastRecoveryAtSeconds, d.RecoveryResult, d.ConsecutiveNativeFailures,
            HashCode.Combine(state.DungeonId,state.Floor,settings.AutoSprint,_configuration.SeparateMovement,
                movement.Area,d.LastGainedAtSeconds,d.LastLostAtSeconds,_exceptionType));
        // A potion, meal or item request may be present for a single framework tick.
        edges = HashCode.Combine(edges, ops.Potion, ops.PotionUncertain, ops.Food, p.ItemSent, p.Intuition);
        if (record != _recorder) { _recorder = record; _report.ResetLog(); }
        if (!_report.Write(now, reason, details, edges)) return;
        long? Age(double at) => double.IsFinite(at) ? (long)Math.Max(0, (time-at)*1000) : null;
        bool observed = f.Skips != null;
        record("sprint-state",new {
            dungeon = state.DungeonId, floor = state.Floor, kind = state.FloorKind.ToString(), mode = plan?.Mode.ToString(),
            job = Service.GameObjects?.LocalPlayer?.ClassJob.RowId, role = plan?.FixedParty.Enabled == true ? plan.FixedParty.Role.ToString() : "Solo",
            team = plan?.FixedParty.Enabled, savedClimb = plan?.IsSavedClimb, takeover = plan?.EmergencyTakeover, rush = plan?.SummitRush, separate = _configuration.SeparateMovement,
            area = movement.Area, enabled = settings.AutoSprint, customSkip = settings.AutoSprintCustomSkipStatusIds.ToArray(),
            task = p.Task, chest = p.Chest.ToString(), chestDistance = p.Distance, interaction = p.InteractionFrame,
            retryPending = p.RetryPending, retryWaiting = p.RetryWaiting, retryMs = p.RetryMs,
            itemPending = p.ItemPending, itemSent = p.ItemSent, intuitionWait = p.Intuition,
            potion = ops.Potion, potionUnknown = ops.PotionUncertain, food = ops.Food,
            dedicatedError = ops.DedicatedError, genericError = ops.GenericError,
            leaving = ops.Leaving, bridge = ops.Bridge, orbit = ops.Orbit, dutyReadFailed = ops.DutyReadFailed,
            observed, combat = f.Combat, dead = f.Dead, casting = f.Casting, zoneBlocked = f.ZoneBlocked,
            actionAvailable = f.ActionAvailable, actionQueued = f.Queued, animationLock = f.AnimationLock,
            mechanic = f.Mechanic, gaze = f.Gaze, ready = f.SkillReady, status50 = observed ? (bool?)f.Active : null,
            skippedBy = f.Skips?.Order().ToArray(), priority, reason, stage = _stage, durationMs = _report.Duration(now),
            pending = d.ConfirmationPending, submittedAgoMs = Age(d.LastSubmissionAtSeconds),
            confirmedAgoMs = Age(d.LastStatusConfirmationAtSeconds), timeoutAgoMs = Age(d.LastStatusTimeoutAtSeconds),
            recoveryAgoMs = Age(d.LastRecoveryAtSeconds), recovery = d.RecoveryResult, eligible = d.RecoveryEligible,
            outcome = d.SubmissionUncertain ? "submission-uncertain" : d.LastOutcome,
            confirmed = d.ConfirmedSubmissionCount, timeouts = d.ConsecutiveStatusTimeouts, unavailable = d.ConsecutiveNativeFailures,
            uncertain = d.SubmissionUncertain, stop, error = _exceptionType
        });
    }
}
