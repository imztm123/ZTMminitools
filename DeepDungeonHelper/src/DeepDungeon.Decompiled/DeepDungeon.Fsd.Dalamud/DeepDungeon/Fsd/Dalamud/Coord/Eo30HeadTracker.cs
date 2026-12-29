#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;
using BossMod;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

// Sample on the world update thread. The movement decision sees only values
// that belong to the exact immutable snapshot used for the current command.
internal sealed class Eo30HeadTracker
{
    internal readonly record struct Head(ulong Id, Vector2 Position, Vector2 Facing);
    internal readonly record struct MovingHead(ulong Id, Vector2 Position, Vector2 Velocity, Vector2 Facing);
    internal sealed record Wave(EncounterPlanningSnapshot Snapshot, int Generation, MovingHead[] Heads,
        Vector2 Forward, SDRect Left, SDRect Right, DateTime Impact, float CastRemaining);
    private sealed class Track
    {
        internal readonly Queue<(DateTime At, Vector2 Pos)> History = new();
        internal DateTime Moved, Last;
        internal Vector2 Position;

        internal bool Update(Head h, DateTime now, out MovingHead head)
        {
            head = default;
            float dt = (float)(now-Last).TotalSeconds;
            float travel = Vector2.Distance(Position,h.Position);
            if (dt <= 0 || dt > .4f || travel > .45f + 7f*dt)
            {
                History.Clear();
                Moved = now;
            }
            else if (travel > .015f) Moved = now;
            Last = now;
            Position = h.Position;
            History.Enqueue((now,h.Position));
            while (History.Count > 1 && (now-History.Peek().At).TotalSeconds > .62) History.Dequeue();
            var first = History.Peek();
            float elapsed = (float)(now-first.At).TotalSeconds;
            if (elapsed < .28f || (now-Moved).TotalSeconds > .23) return false;
            var velocity = (h.Position-first.Pos)/elapsed;
            float speed = velocity.Length();
            if (!float.IsFinite(speed) || speed is < 1.2f or > 5.5f ||
                Vector2.Dot(h.Facing,velocity/speed) < .96f || velocity.Y < .96f*speed) return false;
            head = new(h.Id,h.Position,velocity,h.Facing);
            return true;
        }
    }

    private readonly Dictionary<ulong,Track> _tracks = new();
    private readonly List<Head> _active = new(12);
    private readonly Queue<object> _events = new();
    private ulong _encounter;
    private int _generation, _stacks;
    private DateTime _lastImpact, _effectAt;
    private uint _effect;
    internal Wave? Current { get; private set; }
    internal bool WingPair { get; private set; }
    internal int HeadCount { get; private set; }
    internal string Reason { get; private set; } = "inactive";
    internal static bool Applies(EncounterPlanningSnapshot? s) =>
        s is { Territory: 1101, BossOID: 15770, BossDead: false, EncounterId: not 0 };

    internal void Reset()
    {
        Current = null;
        _encounter = 0;
        WingPair = false;
        HeadCount = 0;
        _lastImpact = _effectAt = default;
        _stacks = 0;
        _tracks.Clear();
        _events.Clear();
        Reason = "inactive";
    }

    internal void Capture(WorldState world, EncounterPlanningSnapshot? snapshot, uint dungeon, int floor)
    {
        if (dungeon != 3 || floor != 30 || !Applies(snapshot) ||
            world.Party.Player() is not { InCombat: true, IsDead: false } player)
        {
            if (_encounter != 0) Reset();
            return;
        }
        var s = snapshot!;
        _active.Clear();
        int wings = 0;
        bool conflict = false;
        foreach (var a in world.Actors)
        {
            if (a.IsDead || a.IsDestroyed) continue;
            if (a.OID == 15771 && a.ModelState.AnimState1 == 1)
            {
                var d = a.Rotation.ToDirection();
                _active.Add(new(a.InstanceID,new(a.Position.X,a.Position.Z),new(d.X,d.Z)));
            }
            if (a.CastInfo is not { EventHappened: false } c) continue;
            switch (c.Action.ID)
            {
                case 31846: ++wings; break;
                case 31843 or 31844 or 31847 or 31848 or 31849 or 31850: conflict = true; break;
            }
        }
        Observe(s,_active,wings,conflict,player.CastInfo is { EventHappened:false } cast
            ? Math.Max(0,cast.RemainingTime) : 0);
        int stacks = player.FindStatus(2213u) is { } vuln ? Math.Max(1, vuln.Extra & 255) : 0;
        if (stacks > _stacks) Enqueue(new { kind="vulnerability", at=s.CapturedAt, previous=_stacks, stacks, wave=_generation });
        _stacks = stacks;
    }

    internal void Effect(Actor caster, ActorCastEvent ev, WorldState world)
    {
        if (_encounter == 0 || world.CurrentZone != 1101 ||
            ev.Action.ID is not (31842 or 31844 or 31846 or 31847 or 31848 or 31850) ||
            world.Party.Player() is not { } p) return;
        foreach (var target in ev.Targets)
        {
            if (target.ID != p.InstanceID) continue;
            if (_effect == ev.Action.ID && (world.CurrentTime-_effectAt).TotalSeconds < .25) return;
            _effectAt = world.CurrentTime;
            _effect = ev.Action.ID;
            Enqueue(new { kind="player-targeted", at=_effectAt, action=_effect, source=caster.InstanceID, wave=_generation });
            break;
        }
    }

    private void Enqueue(object data)
    {
        if (_events.Count >= 12) _events.Dequeue();
        _events.Enqueue(data);
    }

    internal void Drain(Action<string,object> record)
    {
        while (_events.TryDequeue(out var ev)) record("eo30-head-event",ev);
    }

    internal void Observe(EncounterPlanningSnapshot s, IReadOnlyList<Head> active, int wingCount,
        bool conflictingCast = false, float castRemaining = 0)
    {
        if (!Applies(s)) { Reset(); return; }
        if (s.EncounterId != _encounter) { Reset(); _encounter=s.EncounterId; }
        var previous = Current;
        Current = null;
        WingPair = wingCount == 2;
        HeadCount = active.Count;
        var now = s.CapturedAt;
        Reason = "no-front-row";
        if (active.Count is < 2 or > 12) { _tracks.Clear(); _lastImpact=default; return; }
        bool ready = true;
        var heads = new MovingHead[active.Count];
        Vector2 sum = default;
        for (int i=0; i<active.Count; ++i)
        {
            var h = active[i];
            if (h.Id==0 || !float.IsFinite(h.Position.X+h.Position.Y+h.Facing.X+h.Facing.Y) ||
                Math.Abs(h.Facing.LengthSquared()-1)>.01f) { _tracks.Clear(); return; }
            if (!_tracks.TryGetValue(h.Id,out var track)) _tracks[h.Id]=track=new();
            if (!track.Update(h,now,out heads[i])) ready=false;
            sum += heads[i].Velocity;
        }
        if (_tracks.Count > active.Count)
            foreach (var id in new List<ulong>(_tracks.Keys))
                if (_tracks[id].Last != now) _tracks.Remove(id);

        if (wingCount != 2 || conflictingCast)
        {
            Reason = conflictingCast ? "other-cast" : "no-wing-pair";
            _lastImpact = default;
            return;
        }
        Reason = "unreliable-row";
        if (!ready || sum.LengthSquared() < 1) return;
        Vector2 forward = Vector2.Normalize(sum);
        float lo = float.MaxValue, hi = float.MinValue;
        foreach (var head in heads)
        {
            if (Vector2.Dot(Vector2.Normalize(head.Velocity),forward)<.99f) return;
            float along = Vector2.Dot(head.Position,forward);
            lo = Math.Min(lo,along);
            hi = Math.Max(hi,along);
        }
        if (hi-lo > 1.0f) return;
        var side = new Vector2(forward.Y,-forward.X);
        Array.Sort(heads,(a,b)=>Vector2.Dot(a.Position-b.Position,side).CompareTo(0f));
        for (int i=1;i<heads.Length;i++)
            if (Vector2.Dot(heads[i].Position-heads[i-1].Position,side) < 1f) return;

        Reason = "other-hints";
        if (s.MovingObstacles.Length != 0 || s.Chasers.Length != 0 || s.ChasingHazards.Length != 0 ||
            s.Knockbacks.Length != 0 || s.Displacement.HasValue || s.Residence != null ||
            s.TemporaryObstacles.Length != heads.Length) return;
        // Only the exact CreatureOfDarkness pattern is predictable. Reject
        // unknown circles/capsules rather than suppressing other mechanics.
        int circles=0, wings=0;
        SDRect? first=null, second=null;
        var impact=DateTime.MaxValue;
        Span<int> mask=stackalloc int[heads.Length];
        mask.Clear();
        foreach (var z in s.Hazards)
        {
            if (z.Shape is SDRect rect && z.Kind == EncounterHazardKind.Impact)
            {
                if (z.Activation <= now || z.Activation == DateTime.MaxValue ||
                    (wings!=0 && Math.Abs((z.Activation-impact).TotalSeconds)>.35)) return;
                if (wings++==0) first=rect; else second=rect;
                if (z.Activation<impact) impact=z.Activation;
                continue;
            }
            if (z.Kind!=EncounterHazardKind.Persistent) return;
            if (z.Shape is SDCircle { Radius: 2f } circle)
            {
                if (!MarkCircle(circle,heads,mask,1)) return;
                circles++;
                continue;
            }
            if (z.Shape is not SDCapsule cap || !MarkCapsule(cap,heads,mask)) return;
        }
        if (wings!=2 || circles!=heads.Length || first==null || second==null) return;
        foreach (var obstacle in s.TemporaryObstacles)
            if (obstacle is not SDCircle { Radius:2f } circle || !MarkCircle(circle,heads,mask,2)) return;
        foreach (int bits in mask) if (bits!=63) return;
        if (_lastImpact==default || Math.Abs((_lastImpact-impact).TotalSeconds)>.4 ||
            previous == null || !SameRow(previous.Heads,heads))
            ++_generation;
        _lastImpact=impact;
        Reason="tracked";
        Current=new(s,_generation,heads,forward,first,second,impact,castRemaining);
    }

    private static bool SameRow(MovingHead[] old, MovingHead[] current)
    {
        if (old.Length!=current.Length) return false;
        for (int i=0;i<old.Length;i++) if (old[i].Id!=current[i].Id) return false;
        return true;
    }

    private static bool MarkCircle(SDCircle c, MovingHead[] heads, Span<int> bits, int flag)
    {
        for (int i=0;i<heads.Length;i++)
        {
            if (Vector2.DistanceSquared(heads[i].Position,new(c.Center.X,c.Center.Z))>.01f) continue;
            if ((bits[i]&flag)!=0) return false;
            bits[i]|=flag;
            return true;
        }
        return false;
    }

    // Capsule fields are private in the bundled runtime. Match the two
    // end caps by signed distance, without relying on private ABI offsets.
    private static bool MarkCapsule(SDCapsule cap, MovingHead[] heads, Span<int> bits)
    {
        for (int i=0;i<heads.Length;i++)
        {
            var p = heads[i].Position;
            if (Math.Abs(cap.Distance(new WPos(p.X,p.Y))+2f)>.1f) continue;
            var d=heads[i].Facing;
            for (int k=0;k<4;k++)
            {
                float len=k switch { 0=>3, 1=>6, 2=>12, _=>18 };
                var tip=p+d*(len+2);
                if (Math.Abs(cap.Distance(new WPos(tip.X,tip.Y)))>.18f) continue;
                int flag=4<<k;
                if ((bits[i]&flag)!=0) return false;
                bits[i]|=flag;
                return true;
            }
        }
        return false;
    }
}
