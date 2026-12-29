using System;
using System.Numerics;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Combat;

internal readonly record struct CombatReach(float Center, float Hitbox, float Range)
{
    public float Adjusted => Math.Max(0, Center - Hitbox);
    public static CombatReach Measure(Vector3 player, Vector3 target, float hitbox, float range) =>
        new(Vector3.Distance(player, target), hitbox, range);

    public bool CanPrepare(bool inCombat, bool passageOpen, bool holdFire, bool actionsBlocked, bool bossDead, bool selected) =>
        selected && !inCombat && !passageOpen && !holdFire && !actionsBlocked && !bossDead &&
        float.IsFinite(Center) && float.IsFinite(Hitbox) && Hitbox >= 0 && float.IsFinite(Range) && Range > 0 &&
        Center <= Range + Hitbox;
}

internal sealed class BossStartWatch
{
    private ulong _target;
    private long _poll, _retry;
    public void Reset() { _target = 0; _poll = _retry = 0; }

    public bool SampleDue(ulong target, long now)
    {
        if (target != _target) { Reset(); _target = target; }
        if (target == 0 || now < _poll) return false;
        _poll = now + 200;
        return true;
    }

    public bool Retry(long now, FsdRotationState state)
    {
        if (state != FsdRotationState.Off) { _retry = 0; return false; }
        if (_retry == 0) _retry = now + 1600;
        if (now < _retry) return false;
        _retry = now + 2000;
        return true;
    }
}
