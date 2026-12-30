#nullable enable
using System;
using System.Collections.Generic;
using BossMod;
using DeepDungeon.Fsd.Dalamud.Encounter;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal sealed partial class DeepDungeonGaze
{
    // Read by the normal DDH recorder. No player name, party IDs or chat text.
    private readonly Queue<object> _trace = new();
    private DateTime _hintSample;
    private bool _hintOnly;

    internal bool TryReadTrace(out object? entry) => _trace.TryDequeue(out entry);
    private void Emit(object entry)
    {
        if (_trace.Count == 64) _trace.Dequeue();
        _trace.Enqueue(entry);
    }

    internal void SaveLateSample(MechanicExecutionController.FacingSample sample)
    {
        foreach (var w in _casts)
            if (w.Finished == default && w.Participated && _lastUpdate < w.HoldUntil) w.LastReadback = sample;
    }

    private void End(Window w, DateTime now, string reason)
    {
        if (w.Finished != default) return;
        w.Finished = now;
        w.End = reason;
        if (w.Announced) EmitWindow(w, now, "end");
    }

    internal void EndSession()
    {
        Reset("session-ended");
        _trace.Clear();
    }

    private void FinishTrace(string reason)
    {
        foreach (var w in _casts)
        {
            if (!w.Announced) continue;
            End(w, _lastUpdate, reason);
            EmitWindow(w, _lastUpdate, "outcome");
        }
        if (_hintOnly) Emit(new { phase = "direction-end", dungeon = _dungeon, floor = _floor, reason });
        _hintOnly = false;
        _hintSample = default;
    }

    // Observe status changes without holding attacks for the observation period.
    private void Retire(DateTime now)
    {
        for (int i = _casts.Count - 1; i >= 0; i--)
        {
            var w = _casts[i];
            if (w.Finished == default || (now - w.Finished).TotalSeconds < 2) continue;
            if (w.Announced) EmitWindow(w, now, "outcome");
            _casts.RemoveAt(i);
        }
    }

    private void EmitWindow(Window w, DateTime now, string phase, MechanicExecutionController.FacingSample? facing = null)
    {
        Emit(new
        {
            phase, at = now, dungeon = _dungeon, floor = _floor, zone = _zone, window = w.Serial,
            source = w.Source, nameId = w.Name, oid = w.Oid, actionId = w.Action,
            rule = w.Rule.Kind.ToString(), w.Rule.Range, w.Distance, w.Rotation, w.Bearing,
            w.Eligible, w.TargetIsSelf, w.HadHint, w.Participated, w.HadControl, w.Rejected,
            remaining = (float)(w.Expected - now).TotalSeconds, w.NearFacing, w.NearMargin,
            w.FirstSnapshot, w.HoldUntil, w.DelayedRelease,
            w.Receipt, w.ReceiptBearing, w.ReceiptFacing, w.ReceiptMargin, w.HitList, reason = w.End,
            // The presence of a new status near an effect does not prove attribution.
            newStatusIds = w.Added.Count == 0 ? Array.Empty<uint>() : w.Added.ToArray(),
            sectors = _eyes.Count, conflict = Conflict, requested = Current?.Heading,
            facing = facing ?? w.LastReadback
        });
    }

    internal void Trace(DateTime now, ReadOnlySpan<ActorStatus> statuses,
        MechanicExecutionController.FacingSample? sample)
    {
        bool unbound = Current.HasValue && _primary == null;
        if (unbound && (!_hintOnly || now >= _hintSample))
        {
            _hintSample = now.AddMilliseconds(350);
            Emit(new { phase = "direction", dungeon = _dungeon, floor = _floor, zone = _zone, turn = Current, facing = sample });
        }
        if (!unbound && _hintOnly)
            Emit(new { phase = "direction-end", dungeon = _dungeon, floor = _floor });
        _hintOnly = unbound;
        foreach (var w in _casts)
        {
            foreach (ref readonly var s in statuses)
            {
                if (s.ID == 0) continue;
                if (!w.Announced) w.Baseline.Add(s.ID);
                else if (!w.Baseline.Contains(s.ID) && !w.Added.Contains(s.ID) && w.Added.Count < 16)
                    w.Added.Add(s.ID);
            }
            if (w.Finished != default) continue;
            bool controlling = Current.HasValue && w.Participated && now < w.HoldUntil;
            w.HadControl |= controlling && sample is { Manual:false };
            if (controlling && sample != null) w.LastReadback = sample;
            string? phase = !w.Announced ? "cast" :
                w.Receipt.HasValue && !w.ReceiptAnnounced ? "receipt" :
                controlling && !w.ActiveAnnounced ? "guard" :
                controlling && now >= w.SampleAt ? "sample" : null;
            if (phase == null) continue;
            EmitWindow(w, now, phase, controlling ? sample : null);
            w.Announced = true;
            w.ReceiptAnnounced |= w.Receipt.HasValue;
            w.ActiveAnnounced |= controlling;
            w.SampleAt = now.AddMilliseconds(300);
        }
    }
}
