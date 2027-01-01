#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Dalamud.Game.ClientState.Conditions;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OmenTools.Extensions;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

internal sealed partial class FixedPartySaveWindowOpener
{
    private sealed record Ticket(MemberReturn Value);
    private static readonly ConditionalWeakTable<FarmingSession, Ticket> Returns = new();
    private MemberSaveCheck? _check;
    private ulong _actor;
    private uint _job;
    private long _nextPoll, _nextReport;
    private string? _lastReport;

    internal bool InspectingClimb => _check?.Source.Purpose == MemberRead.Climb;
    internal bool PreparingMember => _check?.Source.Purpose == MemberRead.Prepare;
    private MemberReturn? _watch;

    internal void ResumeMember(FarmingSession session)
    {
        if (!Returns.TryGetValue(session, out var ticket)) return;
        Returns.Remove(session);
        var r = ticket.Value;
        long now = Environment.TickCount64;
        if (!MemberSaveCheck.CanRecover(r, session, now)) return;
        _watch = r;
        _actor = r.Actor;
        _job = r.Job;
        _check = new(new(MemberRead.Handoff, r.Area, r.Entry, r.Next, r.Slot), now, r);
    }

    internal bool FinishHandoff(RunContext ctx, DungeonData dungeon, FarmingSession session)
    {
        if (_watch is not { } prior || _check is { Source.Purpose: not MemberRead.Handoff }) return true;
        if (_check == null)
        {
            // Watch the gap between the quiet interval and the first entrance handoff.
            // No recovery ticket survives a new entry operation or a change of set.
            long now = Environment.TickCount64;
            if (!MemberSaveCheck.CanRecover(prior, session, now)) { _watch = null; return true; }
            if (VisibleLayer() == null && EntranceTravel.BlockReason() is not ("quest" or "event" or "occupied"))
                return true;
            _check = new(new(MemberRead.Handoff, prior.Area, prior.Entry, prior.Next, prior.Slot), now, prior);
        }
        return InspectMember(ctx, dungeon, session, MemberRead.Handoff, prior.Entry, session.NextFloor, out _);
    }

    internal bool InspectMember(RunContext ctx, DungeonData dungeon, FarmingSession session,
        MemberRead purpose, int entry, int next, out IReadOnlyList<SaveSlotSnapshot> slots)
    {
        slots = Array.Empty<SaveSlotSnapshot>();
        long now = Environment.TickCount64;
        if (purpose != MemberRead.Handoff) _watch = null;
        var key = new MemberSource(purpose, dungeon.DutyDungeonId, entry, next, session.OwnedSlot);
        if (_check == null)
        {
            _check = new(key, now);
            _lastReport = null;
            SaveEventCompat.ResetRead();
        }
        var check = _check;
        if (ctx.Token.IsCancellationRequested || key != check.Source || session.NextFloor !=
            (purpose == MemberRead.Handoff ? next : entry) || !ReferenceEquals(ctx.FarmingPlan, session.Plan) ||
            (!session.Plan.TeamMember && !(purpose==MemberRead.Climb && session.Plan.IsTeam && session.Plan.ValidSavedClimb())) ||
            session.Plan.DungeonId != key.Area)
            return FailCheck(ctx, check, "source-changed");
        if (now < _nextPoll) return false;
        _nextPoll = now + 100;
        try
        {
            var frame = ObserveMember(ctx, session.Plan, check);
            var action = check.Next(now, frame);
            if (action == MemberAction.Stop)
            {
                TraceMember(ctx, check, frame, action, now, null);
                return FailCheck(ctx, check, check.Reason);
            }
            bool? sent = null;
            switch (action)
            {
                case MemberAction.Interact:
                    _nextOperationUtc = DateTime.MinValue;
                    ulong npc = ApproachAndInteract(ctx, dungeon, DateTime.UtcNow, memberCheck: true);
                    check.Interacted(npc, now);
                    sent = npc != 0;
                    break;
                case MemberAction.Advance:
                case MemberAction.OpenList:
                case MemberAction.Close:
                    sent = SendMemberAction(ctx, session.Plan, check, frame, action);
                    if (action == MemberAction.OpenList && sent == true) check.Requested(frame.Window.Id, now);
                    break;
                case MemberAction.Read:
                    if (DeepDungeonUi.TryReadSaveSlots(out var rows, out _, key.Area, !ReadLeader(check,session.Plan)) &&
                        ObserveMember(ctx, session.Plan, check) == frame && check.Capture(rows, now))
                    {
                        TraceMember(ctx, check, frame, action, now, true);
                        if (purpose == MemberRead.Delete) return FinishRead(ctx, check, now, out slots);
                    }
                    break;
                case MemberAction.Done:
                    TraceMember(ctx, check, frame, action, now, null);
                    return FinishRead(ctx, check, now, out slots);
            }
            TraceMember(ctx, check, frame, action, now, sent);
            ctx.StatusLine = check.Reason is "quest" or "event" or "occupied" or "unverified-dialog" or "close-limit" or "confirmation" or "other-dialog"
                ? L10n.Text("等待队员交互结束，请检查并手动关闭残留对话，勿重置存档。", "Waiting for interaction to end. Close leftover dialogs manually. Do not reset saves.")
                : check.Closing ? L10n.Text("队员核档后正在等待入口窗口关闭。", "Waiting for the entrance dialogs to close.")
                : L10n.Text("正在核对队员存档。", "Checking party member saves.");
            return false;
        }
        catch (Exception ex)
        {
            return FailCheck(ctx, check, ex.GetType().Name);
        }
    }

    private bool FinishRead(RunContext ctx, MemberSaveCheck check, long now,
        out IReadOnlyList<SaveSlotSnapshot> slots)
    {
        slots = Array.Empty<SaveSlotSnapshot>();
        var source = check.Source;
        if (source.Purpose != MemberRead.Handoff && !check.Take(out slots))
            return FailCheck(ctx, check, "snapshot-lost");
        if (source.Purpose == MemberRead.Bind)
        {
            _return = new MemberReturn(_actor, _job, source.Area, source.Entry, source.Next, -1,
                check.Npc, check.Menu, check.List, now);
        }
        _check = null;
        ResetInteraction();
        return true;
    }

    private MemberReturn? _return;

    internal void RememberHandoff(FarmingSession session)
    {
        if (_return is not { } origin || session.OwnedSlot is < 0 or > 1 || session.PersistPause != null) return;
        _return = null;
        Returns.Remove(session);
        Returns.Add(session, new(origin with { Slot = session.OwnedSlot }));
    }

    private bool FailCheck(RunContext ctx, MemberSaveCheck check, string reason)
    {
        ctx.RecordDiagnostic?.Invoke("member-save-stop", new { stage = check.Source.Purpose.ToString(),
            entry = check.Source.Entry, target = check.Source.Next, reason, check.Attempts });
        ctx.StatusIsError = true;
        ctx.StatusLine = L10n.Text("队员核档未完成，已保留存档。请检查角色、队伍和入口对话，勿重置存档。",
            "Save check stopped. Saves kept. Check your character, party and entrance dialogs. Do not reset saves.");
        _check = null;
        ResetInteraction();
        return false;
    }

    private void TraceMember(RunContext ctx, MemberSaveCheck check, MemberFrame f, MemberAction action, long now, bool? sent)
    {
        var w = f.Window;
        var source = check.Source;
        string signature = $"{action}:{check.Reason}:{w.Layer}:{w.Ready}:{w.AreaMatches}:{w.TextMatches}:{f.NpcVerified}:{f.Block}:{check.Closing}";
        if (signature == _lastReport && sent == null && now < _nextReport) return;
        _lastReport = signature;
        _nextReport = now + 5000;
        ctx.RecordDiagnostic?.Invoke("member-save-window", new {
            role = "Member", stage = source.Purpose.ToString(), area = source.Area, entry = source.Entry,
            target = source.Next, bound = source.Slot >= 0, action = action.ToString(), reason = check.Reason,
            window = w.Layer.ToString(), visible = w.Layer != MemberLayer.None, ready = w.Ready,
            areaMatches = w.AreaMatches, textMatches = w.TextMatches, npcVerified = f.NpcVerified,
            occupied = f.Block, closing = check.Closing, attempts = check.Attempts, sent, stableMs = check.StableFor(now)
        });
    }

    private MemberFrame ObserveMember(RunContext ctx, FarmingPlan plan, MemberSaveCheck check)
    {
        if (ctx.Token.IsCancellationRequested) return new(default, Cancelled: true);
        if (ctx.Duty.IsTransitioning || DutyState.IsClientTransitioning || ctx.Duty.StateReadFailed ||
            Service.LocalPlayer is not { } player || Service.PlayerState.ContentId == 0 || player.ClassJob.RowId == 0)
            return new(default, "loading");
        var actor = Service.PlayerState.ContentId;
        uint job = player.ClassJob.RowId;
        if (Service.ClientState.TerritoryType == 0) return new(default, "loading");
        if (ctx.Duty.IsInDuty || player.IsDead || !ctx.Entrance.SameMember(actor, job) ||
            (_actor != 0 && (_actor != actor || _job != job)) ||
            !EntranceRoute.TryGet(plan.DungeonId, out var route) || Service.ClientState.TerritoryType != route.Zone)
            return new(default, SourceChanged: true);
        if (!TeamRoster.TryRead(plan.Mode, plan.FixedParty.Role, out var roster, out var reason))
            return (reason is TeamRoster.LoadingJob or TeamRoster.LoadingParty || reason==TeamRoster.WrongJob)
                ? new(default, "roster-loading") : new(default, SourceChanged: true);
        if (!MemberSaveCheck.SameInspector(plan, roster,check.Source.Purpose))
            return new(default, SourceChanged: true);
        _actor = actor;
        _job = job;
        string? block = MemberBlock();
        if (block is not (null or "quest" or "occupied" or "event"))
            return new(block is "confirmation" or "other-dialog" ? new(MemberLayer.Other, 0, false, false, false) : default, block);
        bool owned = false;
        if (check.Npc != 0)
        {
            var npc = Service.GameObjects.SearchById(check.Npc);
            if (npc != null && !route.MatchesNpc(npc.BaseId, npc.Position)) return new(default, SourceChanged: true);
            owned = npc is { Address: not 0 } && npc.GameObjectId == check.Npc &&
                route.MatchesNpc(npc.BaseId, npc.Position) && EntranceRoute.Near(player.Position, npc.Position) &&
                (Service.TargetManager.Target is not { } selected || selected.GameObjectId == check.Npc);
        }
        return new(ReadWindow(route.Area,ReadLeader(check,plan)), block, owned);
    }

    internal static unsafe string? MemberBlock()
    {
        var flags = Service.Condition;
        if (flags[ConditionFlag.BoundByDuty] ||
            flags[ConditionFlag.BoundByDuty56] ||
            flags[ConditionFlag.BoundByDuty95] ||
            flags[ConditionFlag.InDeepDungeon]) return "transition";
        string? block = EntranceTravel.BlockReason();
        if (block is not (null or "quest" or "event" or "occupied")) return block;
        if (EntryUiReader.QueuePending(ContentsFinder.Instance())) return "queue";
        if (EntryUiReader.TryGetActiveAddon("SelectString", out _) || DeepDungeonUi.IsAddonVisible("ContextIconMenu") ||
            DeepDungeonUi.IsAddonVisible("SelectYesno")) return "other-dialog";
        return block;
    }

    private static string Addon(MemberLayer layer) => layer switch
    {
        MemberLayer.List => "DeepDungeonSaveData",
        MemberLayer.Menu => "DeepDungeonMenu",
        MemberLayer.EventTalk => "EventTalk",
        MemberLayer.Talk => "Talk",
        _ => ""
    };

    private static readonly MemberLayer[] Layers = [MemberLayer.Talk, MemberLayer.EventTalk, MemberLayer.List, MemberLayer.Menu];

    internal static string? VisibleLayer()
    {
        foreach (var layer in Layers)
            if (DeepDungeonUi.IsAddonVisible(Addon(layer))) return layer.ToString();
        return null;
    }

    private static bool ReadLeader(MemberSaveCheck check,FarmingPlan plan) =>
        check.Source.Purpose==MemberRead.Climb && plan.IsTeam && !plan.TeamMember && plan.ValidSavedClimb();

    private static unsafe MemberWindow ReadWindow(uint area,bool readLeader)
    {
        foreach (var layer in Layers)
        {
            if (!EntryUiReader.TryGetActiveAddon(Addon(layer), out var ptr)) continue;
            uint id = ptr->Id;
            if (!ptr->IsAddonAndNodesReady() || !PtEntryText.TryForDungeon(area, out var text))
                return new(layer, id, false, false, false);
            if (layer == MemberLayer.List)
            {
                string title = EntryUiReader.StringAt(ptr, 10);
                return new(layer, id, true, EntryUiReader.IntAt(ptr, 11) == area,
                    title.Length!=0 && text.DeleteSaveTitle!=text.ReadSaveTitle &&
                    title==(readLeader ? text.ReadSaveTitle : text.DeleteSaveTitle));
            }
            if (layer == MemberLayer.Menu)
            {
                bool ready = EntryUiReader.TryReadMenu(ptr, out var labels, out _);
                return new(layer, id, ready, EntryUiReader.IntAt(ptr, 3) == area, ready &&
                    EntryMenuChoice.FindUnique(labels, text["START_MENU_ENTER"]) >= 0 &&
                    EntryMenuChoice.FindUnique(labels, text["START_MENU_RESET"]) >= 0);
            }
            bool matches = false;
            for (int i = 0; i < Math.Min(96, (int)ptr->AtkValuesCount); i++)
                if (EntryUiReader.StringAt(ptr, i) == text.NpcName) { matches = true; break; }
            return new(layer, id, true, true, matches);
        }
        return default;
    }

    private unsafe bool SendMemberAction(RunContext ctx, FarmingPlan plan, MemberSaveCheck check,
        MemberFrame frame, MemberAction action)
    {
        // Read again on this framework tick. No pointer survives a callback or a frame.
        if (!frame.NpcVerified || !frame.Window.Verified || ObserveMember(ctx, plan, check) != frame ||
            !EntryUiReader.TryGetActiveAddon(Addon(frame.Window.Layer), out var active) ||
            !active->IsAddonAndNodesReady() || active->Id != frame.Window.Id) return false;
        return action switch {
            MemberAction.Close => active->Close(fireCallback: true),
            MemberAction.OpenList when frame.Window.Layer == MemberLayer.Menu =>
                EntryUiReader.ActivateChoice(active, PtEntryText.ForDungeon(plan.DungeonId)[ReadLeader(check,plan) ? "START_MENU_ENTER" : "START_MENU_RESET"]),
            MemberAction.Advance when frame.Window.Layer is MemberLayer.Talk or MemberLayer.EventTalk =>
                DeepDungeonUi.Fire(active, 0),
            _ => false
        };
    }
}
