#nullable enable
using System;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

internal interface IRecoveryProbe
{
    bool Update(in DeepDungeonStateSnapshot state, ref bool useStarted);
}

// Dedicated and generic potions have independent backoff. A failed inventory/status
// query must not look like a dispatch; an interrupted UseItem call may have taken effect.
internal sealed class RecoveryPriorityGuard
{
    private long _resumeAt, _protectUntil, _nextReport;
    internal string? Error { get; private set; }
    internal bool Uncertain(long now) => now < _protectUntil;

    internal bool Poll(IRecoveryProbe? probe, in DeepDungeonStateSnapshot state, long now)
    {
        if (probe == null) return false;
        if (now < _resumeAt) return Uncertain(now);
        bool started = false;
        try
        {
            bool sent = probe.Update(state, ref started);
            Error = null;
            return sent;
        }
        catch (Exception ex)
        {
            Error = ex.GetType().Name;
            _resumeAt = now + 2000;
            _protectUntil = started ? now + 1000 : 0;
            if (now >= _nextReport)
            {
                _nextReport = now + 15000;
                Service.Log?.Debug($"[RecoveryPotion] {probe.GetType().Name} {Error}, useStarted={started}, nextCheckMs=2000");
            }
            return started;
        }
    }
}

// A guard for the synchronous automatic call only. Completion and a logged result
// are distinct: a diagnostic exception must never turn a sent call into a rejection.
internal sealed class SprintAttemptGuard
{
    internal bool InProgress { get; private set; }
    private bool _possiblySent, _accounted;
    internal void EnterCall() => _possiblySent = true;
    internal void NotSent() => _possiblySent = false;
    internal void Accounted() => _accounted = true;

    internal void Run(AutoSprintDispatchLedger ledger, double now, Action<double> dispatch)
    {
        if (InProgress) return;
        InProgress = true;
        _possiblySent = _accounted = false;
        try { dispatch(now); }
        catch (Exception ex)
        {
            if (!_accounted)
            {
                if (_possiblySent) ledger.MarkSubmissionUncertain(now, "dispatch:" + ex.GetType().Name);
                else ledger.CompleteAttempt(now, false);
            }
            throw;
        }
        finally { InProgress = false; }
    }
}
