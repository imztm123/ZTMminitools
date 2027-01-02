#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.ClientState.Objects.Enums;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal sealed record ClimbAttempt(uint Job, int Start, int Best, int Target, bool Cleared, bool Summit, long Ticks,
    int[] Segments, int[] FatalSegments);
internal sealed record ClimbRecord(int Mode, int Floor, int Target, int Floors, int Kills, int Chests, int Items,
    int Potions, int Traps, int Raises, ClimbAttempt[] Attempts)
{
    public TimeSpan? Average(long ticks) => Floors > 0 ? TimeSpan.FromTicks(ticks / Floors) : null;
    public TimeSpan? Estimate(long ticks) => Average(ticks) is { } avg ?
        TimeSpan.FromTicks(avg.Ticks * Math.Max(0, Target - Floor + (Attempts.LastOrDefault()?.Cleared == true ? 0 : 1))) : null;
}

internal sealed class ExpeditionMetrics
{
    internal Vector3? Passage;
    private readonly HashSet<ulong> _seen = new(), _opened = new(), _alive = new(), _dead = new();
    private readonly HashSet<int> _segments = new(), _fatal = new();
    private readonly List<ClimbAttempt> _attempts = new();
    internal int ConfirmedKills => _kills;
    private int _floor, _best, _first, _target, _mode, _max, _floors, _kills, _chests, _items, _potions, _traps;
    private uint _job;
    private long _start, _nextScan, _lastTrap;
    private bool _notified, _wasDead;
    private (uint special, uint generic, int a, int b)? _inventory;
    internal int Raises { get; private set; }
    internal int Next { get; private set; }
    // Called once per entry attempt, before the duty loads. A passage on floor 10n
    // is not proof that the next set will actually be entered.
    internal void PreparingEntry(int floor)
    {
        if (floor <= 0 || floor > 200 || Next == floor) return;
        Next = floor;
        _notified = false;
    }
    internal int Current => _floor;
    internal void Pomander() => _items++;
    internal void Chest(ulong id, bool opened)
    {
        if (id == 0) return;
        if (!opened) _seen.Add(id);
        else if (_seen.Contains(id) && _opened.Add(id)) _chests++;
    }
    internal void Enemy(ulong id, bool alive, bool engaged)
    {
        if (id == 0) return;
        if (alive && engaged) _alive.Add(id);
        if (!alive && _alive.Contains(id) && _dead.Add(id)) _kills++;
    }
    internal void Potions(uint special, uint generic, int a, int b)
    {
        if (_inventory is { } old && old.special == special && old.generic == generic)
            _potions += Math.Max(0, old.a - a) + (special == generic ? 0 : Math.Max(0, old.b - b));
        _inventory = (special, generic, a, b);
    }
    internal void Trap(string text, long ms)
    {
        if (_first == 0 || (_lastTrap != 0 && ms - _lastTrap < 1500)) return;
        if (!(text.Contains("陷阱") && (text.Contains("触发") || text.Contains("觸發") || text.Contains("踩到") || text.Contains("踩中"))) &&
            !(text.Contains("trap", StringComparison.OrdinalIgnoreCase) &&
            (text.Contains("trigger", StringComparison.OrdinalIgnoreCase) || text.Contains("sprung", StringComparison.OrdinalIgnoreCase)))) return;
        _traps++;
        _lastTrap = ms;
    }
    internal void Death() { if (_floor > 0) { _fatal.Add((_floor-1)/10); _wasDead = true; } }
    internal void Revived(bool raising)
    {
        if (_wasDead && raising) Raises++;
        _wasDead = false;
    }
    internal void Observe(FarmingPlan plan, int floor, uint job, long ticks, bool passage)
    {
        if (floor <= 0 || floor > plan.MaxFloor) return;
        if (_first > 0 && (floor < _floor || (job != 0 && _job != 0 && _job != job))) EndAttempt(false, ticks);
        if (_first == 0)
        {
            _first = floor;
            _job = job;
            _mode = StrategyBook.ModeKey(plan.Mode, plan.FixedParty.Enabled, plan.SummitRush);
            _max = plan.MaxFloor;
            _target = plan.Mode == FarmingMode.DeepProgression ? _max :
                plan.ReusesSave ? floor : Math.Min(_max, (floor-1)/10*10+10);
            if (plan.StopAfterFloor is > 0) _target = Math.Min(_target, plan.StopAfterFloor.Value);
        }
        if (_job == 0) _job = job;
        if (_floor != floor || _best == 0)
        {
            if (_best > 0) _floors++;
            _floor = floor;
            _best = Math.Max(_best, floor);
            _segments.Add((floor-1)/10);
            _seen.Clear(); _opened.Clear(); _alive.Clear(); _dead.Clear();
            Passage = null; _inventory = null; _notified = false; _wasDead = false;
        }
        Next = passage && floor % 10 != 0 && floor < _target ? floor + 1 : 0;
    }
    internal bool AboutToEnter(int target)
    {
        if (_notified || Next <= 0 || target != Next) return false;
        _notified = true;
        return true;
    }
    internal void ObserveEnemies()
    {
        long now = Environment.TickCount64;
        if (now < _nextScan) return;
        _nextScan = now + 200;
        foreach (var obj in Service.GameObjects)
            if (obj is IBattleNpc npc && npc.SubKind == 5)
                Enemy(npc.GameObjectId, !npc.IsDead && npc.CurrentHp > 0, (npc.StatusFlags & StatusFlags.InCombat) != 0);
    }
    private ClimbAttempt Attempt(bool success, long ticks)
    {
        bool summit = success && _mode is 4 or 6 or 8 && _target == _max && _best >= _max - 1;
        return new(_job, _first, summit ? _max : _best, _target, success, summit,
            Math.Max(0,ticks-_start), _segments.ToArray(), _fatal.ToArray());
    }
    internal void EndAttempt(bool success, long ticks)
    {
        if (_first == 0) return;
        _attempts.Add(Attempt(success, ticks));
        if (success) _floors++;
        _start = ticks;
        _first = _best = Next = 0;
        _inventory = null; Passage = null; _wasDead = false;
        _segments.Clear(); _fatal.Clear();
    }
    internal ClimbRecord? Snapshot(long ticks, bool success)
    {
        if (_mode is 0 or 1 or 7) return null;
        var list = new List<ClimbAttempt>(_attempts);
        if (_first != 0) list.Add(Attempt(success, ticks));
        return new(_mode, list.LastOrDefault()?.Summit == true ? _max : _floor, _target,
            _floors + (success && _first > 0 ? 1 : 0), _kills, _chests, _items, _potions, _traps, Raises, list.ToArray());
    }
}
