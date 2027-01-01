#nullable enable
using System;
using System.Collections.Generic;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

internal enum MemberRead { Prepare, Bind, Pause, Delete, Handoff, Climb }
internal enum MemberLayer { None, Menu, List, Talk, EventTalk, Other }
internal enum MemberAction { Wait, Interact, Advance, OpenList, Read, Close, Done, Stop }

internal readonly record struct MemberSource(MemberRead Purpose, uint Area, int Entry, int Next, int Slot);
internal readonly record struct MemberWindow(MemberLayer Layer, uint Id, bool Ready, bool AreaMatches, bool TextMatches)
{
    internal bool Verified => Ready && Id != 0 && AreaMatches && TextMatches;
}
internal readonly record struct MemberFrame(MemberWindow Window, string? Block = null, bool NpcVerified = false,
    bool SourceChanged = false, bool Cancelled = false);

// This short-lived receipt is only for closing an already verified entry dialog.
// Neither a slot number nor this receipt authorizes a save operation.
internal readonly record struct MemberReturn(ulong Actor, uint Job, uint Area, int Entry, int Next, int Slot,
    ulong Npc, uint Menu, uint List, long At);

internal sealed class MemberSaveCheck
{
    internal const long StableMs = 800;
    internal const long TimeoutMs = 30000;
    internal readonly MemberSource Source;
    internal ulong Npc { get; private set; }
    internal uint Menu { get; private set; }
    internal uint List { get; private set; }
    internal bool Closing { get; private set; }
    internal int Attempts { get; private set; }
    internal string Reason { get; private set; } = "start";
    private readonly long _start;
    private long _next, _nextNpc, _lastSeen, _closingAt, _closeAgain;
    private long? _clearSince;
    private MemberWindow _lastClose;
    private SaveSlotSnapshot[]? _rows;
    private bool _terminal;

    internal MemberSaveCheck(MemberSource source, long now, MemberReturn? previous = null)
    {
        Source = source;
        _start = now;
        if (previous is { } origin && source.Purpose == MemberRead.Handoff)
        {
            Npc = origin.Npc;
            Menu = origin.Menu;
            List = origin.List;
            Closing = true;
            _closingAt = now;
        }
    }

    internal static bool CanRecover(MemberReturn receipt, FarmingSession session, long now) =>
        session.Plan.TeamMember && session.Plan.Mode == FarmingMode.DeepProgression &&
        !session.Plan.EmergencyTakeover && !session.Plan.ReusesSave &&
        receipt.Area == session.Plan.DungeonId && receipt.Slot is 0 or 1 && session.OwnedSlot == receipt.Slot &&
        receipt.Next == receipt.Entry + 10 && receipt.Next == session.NextFloor &&
        receipt.Npc != 0 && receipt.Menu != 0 && receipt.List != 0 &&
        now >= receipt.At && now - receipt.At <= 15000;

    internal static bool SameInspector(FarmingPlan plan, TeamRoster roster,MemberRead purpose) =>
        SameTeam(plan,roster) || (purpose==MemberRead.Climb && plan.ValidSavedClimb() && plan.IsTeam &&
            plan.FixedParty.Role==FixedPartyRole.Leader && roster.PartySize is >=2 and <=4 &&
            roster.Index==-1 && roster.Key==plan.TeamRoster && roster.Count==plan.MemberCount);

    internal static bool SameTeam(FarmingPlan plan, TeamRoster roster) =>
        plan.TeamMember && roster.PartySize is >= 2 and <= 4 && roster.Index >= 0 &&
        roster.Key == plan.TeamRoster && roster.Index == plan.MemberIndex && roster.Count == plan.MemberCount;

    internal static bool ValidRows(IReadOnlyList<SaveSlotSnapshot> rows) =>
        rows.Count == 2 && rows[0].Index == 0 && rows[1].Index == 1 &&
        ValidRow(rows[0]) && ValidRow(rows[1]);

    private static bool ValidRow(SaveSlotSnapshot row) =>
        !string.IsNullOrWhiteSpace(row.Progress) && (row.Empty ? row.StartFloor == 0 : row.StartFloor > 0);

    internal static int NewSlot(IReadOnlyList<SaveSlotSnapshot> rows, HashSet<int> emptyBefore,
        int entry, int next, bool deleting)
    {
        if (!ValidRows(rows)) return -1;
        int index = TeamPolicy.NewlyOccupied(rows, emptyBefore, entry);
        if (index is not (0 or 1)) return -1;
        return deleting || (next == entry + 10 && rows[index].StartFloor == next && rows[index].Enterable) ? index : -1;
    }

    internal static bool TryBind(FarmingSession session, IReadOnlyList<SaveSlotSnapshot> rows, HashSet<int> emptyBefore,
        int entry, int next, bool deleting, out string error)
    {
        error = L10n.Text("无法唯一确认本轮队员存档，停止并保留全部存档。",
            "Could not identify the party member's new save. Stopped and kept all saves.");
        if (session.OwnedSlot >= 0 || !session.Plan.TeamMember || session.NextFloor != entry) return false;
        int index = NewSlot(rows, emptyBefore, entry, next, deleting);
        if (index < 0) return false;
        if (!deleting)
        {
            session.Source.ConfigureForEntry(false, next, index, session.Plan.MaxFloor);
            if (!session.Source.Observe(rows, out _, out error)) return false;
        }
        return session.BindCreatedSave(index);
    }

    internal long StableFor(long now) => _clearSince is long since ? Math.Max(0, now-since) : 0;

    private MemberAction Decide(MemberAction action, string reason)
    {
        Reason = reason;
        if (action is MemberAction.Done or MemberAction.Stop) _terminal = true;
        return action;
    }

    internal MemberAction Next(long now, in MemberFrame frame)
    {
        if (_terminal || frame.Cancelled) return Decide(MemberAction.Stop, "cancelled");
        if (frame.SourceChanged) return Decide(MemberAction.Stop, "source-changed");
        if (now - (Closing ? _closingAt : _start) >= TimeoutMs)
            return Decide(MemberAction.Stop, "timeout-" + Reason);
        var window = frame.Window;
        bool visible = window.Layer != MemberLayer.None;
        if (visible || frame.Block != null || now < _lastSeen || now - _lastSeen > 500) _clearSince = null;
        _lastSeen = now;
        if (frame.Block is not (null or "quest" or "event" or "occupied"))
            return Decide(MemberAction.Wait, frame.Block);
        if (!visible)
        {
            if (frame.Block != null) return Decide(MemberAction.Wait, frame.Block);
            if (Closing)
            {
                _clearSince ??= now;
                return StableFor(now) >= StableMs ? Decide(MemberAction.Done, "clear")
                    : Decide(MemberAction.Wait, "settling");
            }
            if (List != 0) return Decide(MemberAction.Stop, "list-lost");
            if (Menu != 0 || now < _nextNpc || now < _next) return Decide(MemberAction.Wait, "opening");
            _nextNpc = now + 1750;
            return Decide(MemberAction.Interact, "approach");
        }
        if (Npc == 0 || !frame.NpcVerified || !window.Verified)
            return Decide(MemberAction.Wait, !window.Ready ? "rendering" : "unverified-dialog");
        if (Closing)
        {
            if (window.Layer == MemberLayer.List && window.Id != List ||
                window.Layer == MemberLayer.Menu && window.Id != Menu ||
                window.Layer is MemberLayer.None or MemberLayer.Other)
                return Decide(MemberAction.Wait, "foreign-dialog");
            if (_lastClose == window && now < _closeAgain) return Decide(MemberAction.Wait, "closing");
            if (Attempts >= 12) return Decide(MemberAction.Wait, "close-limit");
            _lastClose = window;
            _closeAgain = now + 650;
            Attempts++;
            return Decide(MemberAction.Close, "closing");
        }
        if (window.Layer == MemberLayer.List)
        {
            if (Menu == 0 || List != 0 && List != window.Id) return Decide(MemberAction.Wait, "unowned-list");
            List = window.Id;
            return Decide(MemberAction.Read, "read");
        }
        if (List != 0) return Decide(MemberAction.Stop, "list-lost");
        if (now < _next) return Decide(MemberAction.Wait, "opening");
        if (window.Layer == MemberLayer.Menu && (Menu == 0 || Menu == window.Id))
        {
            _next = now + 1750;
            return Decide(MemberAction.OpenList, "open-list");
        }
        if (Menu == 0 && (window.Layer is MemberLayer.Talk or MemberLayer.EventTalk))
        {
            _next = now + 900;
            return Decide(MemberAction.Advance, "entrance-talk");
        }
        return Decide(MemberAction.Wait, "unverified-dialog");
    }

    internal void Interacted(ulong npc, long now)
    {
        if (npc == 0 || Closing || _terminal || Menu != 0) return;
        Npc = npc;
        _next = now + 200;
    }

    internal void Requested(uint menu, long now)
    {
        if (Npc == 0 || menu == 0 || Closing || _terminal) return;
        Menu = menu;
        _next = now + 1750;
    }

    internal bool Capture(IReadOnlyList<SaveSlotSnapshot> rows, long now)
    {
        if (Closing || _terminal || Npc == 0 || Menu == 0 || List == 0 || !ValidRows(rows)) return false;
        _rows = [rows[0], rows[1]];
        // The real deletion flow must inherit its still-open, verified list.
        if (Source.Purpose == MemberRead.Delete) _terminal = true;
        else { Closing = true; _closingAt = now; }
        return true;
    }

    internal bool Take(out IReadOnlyList<SaveSlotSnapshot> rows)
    {
        rows = Array.Empty<SaveSlotSnapshot>();
        if (!_terminal || _rows == null || !(Reason == "clear" || Source.Purpose == MemberRead.Delete && Reason == "read"))
            return false;
        rows = _rows;
        _rows = null;
        return true;
    }
}
