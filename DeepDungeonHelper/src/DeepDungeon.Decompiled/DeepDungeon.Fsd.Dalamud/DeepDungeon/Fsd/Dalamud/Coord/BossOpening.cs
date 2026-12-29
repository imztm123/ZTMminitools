using System;
using System.Numerics;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal readonly record struct BossNavigationTarget(Vector3 Position, float Radius,
    (Vector3 Position, float Radius)? Opening = null);

// Only changes the planner goal. Never drives movement or changes combat reach.
internal sealed class BossOpening
{
    private ulong _id;
    private DateTime _since, _last;
    private Vector3 _anchor;
    private bool _engaged;
    private int _stage;
    internal bool Exhausted { get; private set; }

    internal (Vector3 Position, float Radius)? Step(EncounterPlanningSnapshot s, Vector3 player,
        DateTime now, bool prepared, bool engaged, float approachRange = 0)
    {
        if (_id != s.EncounterId)
        {
            _id = s.EncounterId;
            _engaged = Exhausted = false;
            _last = default;
        }
        _engaged |= engaged || s.BossDead;
        var h = s.Hints;
        bool blocked = _engaged || !s.BossTargetable || h?.HoldFire == true ||
            h?.ForceCancelCast == true || h?.HoldMovement(now) == true || h?.RequireMovement(now) == true ||
            h?.ForcedMovement != null || h?.PendingKnockback == true || s.Displacement.HasValue || s.Residence != null ||
            s.Hazards.Length + s.Knockbacks.Length + s.Chasers.Length + s.MovingObstacles.Length +
            s.ChasingHazards.Length + s.TemporaryObstacles.Length != 0;
        // The surface clamps PT99's out-of-bounds center. Before a melee job
        // is in real range it cannot yet signal preparation. Account for that
        // translation only on the normal approach, never in combat.
        if (!prepared && !blocked && approachRange > 0 && Pt99ArenaGuard.Active(s))
        {
            _last = default;
            float reach = s.BossRadius + approachRange;
            if (Vector3.Distance(player, s.BossPosition) <= reach) return null;
            var clamped = Pt99ArenaGuard.ClampGoal(s, s.BossPosition);
            return (clamped, Math.Max(.5f, reach - Vector3.Distance(clamped, s.BossPosition)));
        }
        blocked |= !prepared;
        if (blocked || _last == default || now - _last > TimeSpan.FromSeconds(1))
        {
            _last = blocked ? default : now;
            _since = now;
            _anchor = player;
            _stage = 0;
            return null;
        }
        _last = now;
        if (Vector3.DistanceSquared(player, _anchor) > .25f)
        {
            _since = now;
            _anchor = player;
        }
        if ((now - _since).TotalSeconds >= (_stage == 3 ? 5 : 2))
        {
            _since = now;
            if (++_stage > 3) Exhausted = true;
        }
        if (_stage == 0 || Exhausted) return null;
        if (Pt99ArenaGuard.Active(s))
        {
            var c = s.ArenaCenter;
            float depth = _stage == 1 ? 3 : _stage == 2 ? 9 : 12;
            // Do not pull a player already closer back to the first waypoint.
            if (player.Z <= c.Z - depth + 1.4f) return null;
            return (new(c.X, player.Y, c.Z - depth), 1.5f);
        }
        // Ordinary bosses: close only the remaining gap outside the hitbox.
        float gap = _stage == 1 ? 12 : _stage == 2 ? 6 : 2;
        float radius = Math.Max(0, s.BossRadius) + gap;
        var boss = new Vector2(s.BossPosition.X, s.BossPosition.Z);
        var radial = new Vector2(player.X, player.Z) - boss;
        float distance = radial.Length();
        if (!float.IsFinite(distance) || distance <= radius) return null;
        if (s.Arena.Contains(new BossMod.WPos(boss.X, boss.Y) - s.ArenaCenter))
            return (s.BossPosition, radius);

        // PT30 has a central hole. EO30 can stand outside the square.
        // Probe back towards the player and keep a margin on either side.
        var dir = radial / distance;
        for (float r = radius; r < Math.Min(distance - .9f, 80f); r += .5f)
        {
            var point = boss + dir * r;
            bool Inside(float shift) => s.Arena.Contains(new BossMod.WPos(
                point.X + shift * dir.X, point.Y + shift * dir.Y) - s.ArenaCenter);
            if (Inside(0) && Inside(-.75f) && Inside(.75f))
                return (new(point.X, player.Y, point.Y), .8f);
        }
        return null;
    }
}
