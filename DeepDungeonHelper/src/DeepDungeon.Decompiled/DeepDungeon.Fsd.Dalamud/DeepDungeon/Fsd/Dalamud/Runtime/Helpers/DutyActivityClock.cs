#nullable enable
using System;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

// One monotonic timeline per entry, never per floor. No callbacks, input queues
// or saved timestamps. A dispatch is not evidence that the game's timer reset.
internal sealed class DutyActivityClock
{
    internal const long Interval = 120_000, ExitWindow = 3500;
    internal long Next { get; private set; }
    internal long LastRequest { get; private set; } = -1;
    internal long LastLive { get; private set; } = -1;
    internal bool Expelled { get; private set; }
    internal bool Armed { get; private set; }
    internal bool Closed { get; private set; }
    internal bool Finished { get; private set; }
    private long _lastWarning = -1;
    private bool _enabled;
    private int _elapsed, _limit;

    internal void Sample(long now, bool ownedLive, bool allowed, bool completed = false, bool leaving = false)
    {
        // Final for this attempt only. A floor transition or disabling the
        // helper must still allow an actual system removal to be reported.
        if (completed || leaving)
        {
            Finished = true;
            Armed = false;
            Next = 0;
            LastLive = -1;
        }
        if (Closed || Expelled || Finished) return;
        if (ownedLive) LastLive = now;
        _enabled = allowed;
        if (!ownedLive || !allowed)
        {
            Armed = false;
            Next = 0;
            return;
        }
        if (Armed) return;
        Armed = true;
        // A takeover can start near an unknown deadline. Revalidate promptly,
        // without generating a burst on transitions or consecutive floors.
        Next = Math.Max(now + 1500, LastRequest < 0 ? 0 : LastRequest + Interval);
    }

    internal bool Correlated(long now) => !Closed && !Finished && LastLive >= 0 && now >= LastLive && now - LastLive <= ExitWindow;

    internal bool Receive(ActivitySignal signal, long now)
    {
        if (!Correlated(now) || Expelled) return false;
        if (signal.Kind == ActivityKind.Expulsion)
        {
            Expelled = true;
            Armed = false;
            Next = 0;
            return true;
        }
        if (signal.Kind != ActivityKind.Warning || !Armed || !_enabled) return false;
        if (now - _lastWarning < 15_000 && _lastWarning >= 0 &&
            _elapsed == signal.Elapsed && _limit == signal.Limit) return false;
        _lastWarning = now;
        _elapsed = signal.Elapsed;
        _limit = signal.Limit;
        Next = Math.Min(Next, LastRequest < 0 ? now : Math.Max(now, LastRequest + 5000));
        return true;
    }

    internal bool Due(long now) => Armed && !Expelled && !Closed && now >= Next;
    // Tests and live runs share this exact one-shot scheduling boundary.
    internal bool TryDispatch(long now, Func<string?> send, out string? block)
    {
        block=null;
        if (!Due(now)) return false;
        try { block=send(); }
        catch (Exception ex) { block="unavailable:"+ex.GetType().Name; }
        if (block!=null) { Deferred(now); return false; }
        Requested(now);
        return true;
    }

    internal void WaitForNextInterval(long now)
    {
        if (Due(now)) Next=now+Interval;
    }
    internal void RetryUnobserved(long now)
    {
        if (Armed && !Closed && !Finished && !Expelled && LastRequest >= 0)
            Next = Math.Min(Next, Math.Max(now,LastRequest+5000));
    }
    private void Deferred(long now) { if (Due(now)) Next = now + 1000; }
    private void Requested(long now)
    {
        if (!Due(now)) return;
        LastRequest = now;
        Next = now + Interval;
    }
    internal void Close()
    {
        Closed = true;
        Armed = false;
        Next = 0;
    }
}

internal readonly record struct ActivityOwner(long Generation, ulong Character, uint Job, uint Dungeon, uint Territory)
{
    internal bool Valid => Generation > 0 && Character != 0 && Job != 0 && Dungeon is >= 1 and <= 4 && Territory != 0;

    internal bool Matches(long generation, ulong character, uint job) =>
        Valid && generation == Generation && character == Character && job == Job;

    internal bool Allows(in DeepDungeonStateSnapshot live, uint territory, uint dungeon, int floor) =>
        Valid && Territory == territory && Dungeon == dungeon && live.DungeonId == dungeon &&
        live.Floor == floor && DeepDungeonScope.ValidateSnapshot(in live, territory, out _);
}

internal readonly record struct ActivityScope(bool Active, bool Entered, bool Enabled,
    bool Leaving, bool Stopped, bool Reward, bool Alive)
{
    internal bool Allowed => Active && Entered && Enabled && !Leaving && !Stopped && !Reward && Alive;
}
