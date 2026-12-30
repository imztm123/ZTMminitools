#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

internal enum EntryProgress { Continue, Stabilizing, AwaitingResponse, Timeout }

// One guard per admission. The receipt survives empty frames, disabled controls,
// addon recycling and UI revisions. It grants no permission to delete a save.
internal sealed class EntryResponseGuard
{
    internal const int ResponseTimeoutMs = 20000;
    private readonly HashSet<EntryUiKind> _sent = new();
    private (string Revision, EntryUiKind Kind, int Choice, bool Queued, bool Matched, int? QueueState)? _candidate;
    private long _first, _latest;
    private int _samples;
    private long? _waitingSince;
    private bool _queueSeen;
    internal EntryUiKind LastSent { get; private set; }
    internal bool SelectionSent => _sent.Contains(EntryUiKind.ReadSaves);
    internal bool Started => LastSent != EntryUiKind.None;
    internal string Reason { get; private set; } = "";
    internal long WaitingMs(long now) => _waitingSince is long start ? Math.Max(0, now-start) : 0;
    internal long StableMs(long now) => _candidate == null ? 0 : Math.Max(0, now-_first);

    internal void Submitted(EntryUiKind kind, long now)
    {
        _sent.Add(kind);
        LastSent = kind;
        _waitingSince = now;
        Interrupt();
    }

    // A confirmed next screen may have to wait for the leader to reassemble
    // the group. Do not age out the previous request while outside this flow.
    internal void PauseForParty()
    {
        Interrupt();
        _waitingSince = null;
    }

    internal void Interrupt()
    {
        _candidate = null;
        _samples = 0;
    }

    internal static bool SameWindow(EntryUiObservation a, EntryUiObservation b) =>
        a.Address != 0 && a.Address == b.Address && a.AddonId == b.AddonId &&
        a.Addon == b.Addon && a.Kind == b.Kind && a.Revision == b.Revision && a.Choice == b.Choice &&
        !a.ConfirmDisabled && !b.ConfirmDisabled &&
        a.QueuePending == b.QueuePending && a.QueueMatches == b.QueueMatches && a.QueueState == b.QueueState &&
        (a.Kind != EntryUiKind.ReadSaves || a.Slots != null && b.Slots != null && a.Slots.SequenceEqual(b.Slots));

    // Some clients skip prompts. Fixed-party confirmation and solo confirmation
    // are distinct steps even when the game reuses the same SelectYesno.
    private bool Stale(EntryUiKind kind)
    {
        if (_sent.Contains(kind) || LastSent == EntryUiKind.DutyConfirmation) return true;
        if (_queueSeen && kind != EntryUiKind.DutyConfirmation) return true;
        if (!Started) return false;
        if (kind is EntryUiKind.None or EntryUiKind.EntranceMenu) return true;
        if (LastSent == EntryUiKind.EntranceMenu) return kind != EntryUiKind.ReadSaves;
        return kind switch
        {
            EntryUiKind.ReadSaves => true,
            EntryUiKind.PartyChoice => LastSent != EntryUiKind.ReadSaves,
            EntryUiKind.FixedPartyConfirmation => _sent.Contains(EntryUiKind.SoloExplanation) || _sent.Contains(EntryUiKind.SoloConfirmation),
            EntryUiKind.SoloExplanation => _sent.Contains(EntryUiKind.SoloConfirmation),
            _ => false
        };
    }

    internal EntryProgress Observe(EntryUiObservation ui, bool inDuty, long now)
    {
        Reason = "";
        if (inDuty)
        {
            Interrupt();
            return EntryProgress.Continue;
        }
        if (Started) _waitingSince ??= now;
        // Waiting in a matched queue is not a stalled UI transition.
        if (SelectionSent && ui.QueuePending && ui.QueueMatches)
        {
            _queueSeen = true;
            if (ui.Addon != "ContentsFinderConfirm" && ui.Kind != EntryUiKind.DutyConfirmation)
            {
                _waitingSince = now;
                Interrupt();
                return EntryProgress.Continue;
            }
        }

        if (WaitingMs(now) >= ResponseTimeoutMs)
        {
            Reason = "response-timeout";
            return EntryProgress.Timeout;
        }
        if (ui.Kind is EntryUiKind.Unknown or EntryUiKind.Incomplete || ui.ConfirmDisabled ||
            (ui.QueuePending && !ui.QueueMatches))
        {
            Interrupt();
            Reason = ui.ConfirmDisabled ? "disabled" : ui.QueuePending && !ui.QueueMatches ? "other-queue" : "incomplete";
            return Started ? EntryProgress.AwaitingResponse : EntryProgress.Continue;
        }
        if (Stale(ui.Kind))
        {
            Interrupt();
            Reason = _sent.Contains(ui.Kind) ? "already-sent" : "await-next-stage";
            return EntryProgress.AwaitingResponse;
        }
        if (ui.Kind == EntryUiKind.None)
        {
            Interrupt();
            return EntryProgress.Continue;
        }

        // Revision includes the observed addon address, id, kind, menu contents
        // and control identity. It is never converted back to a pointer.
        var key = (ui.Revision, ui.Kind, ui.Choice, ui.QueuePending, ui.QueueMatches, (int?)ui.QueueState);
        if (_candidate != key || now < _latest || now - _latest > 750)
        {
            _first = now;
            _samples = 0;
            _candidate = key;
        }
        if (_samples == 0 || now > _latest) ++_samples;
        _latest = now;
        int settle = ui.Kind is EntryUiKind.PartyChoice or EntryUiKind.FloorChoice ? 400 : 200;
        if (_samples < 3 || StableMs(now) < settle)
        {
            Reason = "stabilizing";
            return EntryProgress.Stabilizing;
        }
        return EntryProgress.Continue;
    }
}
