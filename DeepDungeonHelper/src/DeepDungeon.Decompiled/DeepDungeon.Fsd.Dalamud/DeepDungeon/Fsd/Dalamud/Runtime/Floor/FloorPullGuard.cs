#nullable enable
using System;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Coord;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal enum PullDecision { Allow, KeepFirst, WaitForChest, WaitForContact }

// One instance per ordinary floor. A rotation can fire before the combat flag
// or the enmity list catches up. Don't give it a second target in that gap.
internal sealed class FloorPullGuard
{
    private ulong _first;
    private DateTime _contactUntil, _chestUntil;
    private ulong _blocker;
    private bool _atChest;

    internal ulong Pending(DateTime now) => now < _contactUntil ? _first : 0;
    internal bool CanStartChest(DateTime now) => Pending(now) == 0;

    internal void Prepared(ulong id, DateTime now)
    {
        if (id == 0) return;
        _first = id;
        _contactUntil = now.AddSeconds(2);
    }

    internal void Engaged()
    {
        _first = 0;
        _contactUntil = default;
    }

    internal void Observe(OpenChestOp? chest, FloorObjectiveKind objective, ulong? clearing, DateTime now)
    {
        // SelectedObjective also covers the tick that retires the operation.
        bool retired = chest == null && objective == FloorObjectiveKind.OpenVisibleBandedChest;
        ulong blocker = chest?.Claim.Verb is AttackTargetVerb attack &&
            (attack.IsHoardBlocker || attack.AllowUnaggroedRaise) && attack.TargetId == clearing
            ? attack.TargetId : 0;
        Observe(chest?.SprintStage(now) ?? ChestSprintStage.None, chest?.SprintDistance,
            chest is { ProtectsCommit: true } or { Attempts: > 0 } or { ActiveChestAttempt.NativeDispatchCount: > 0 },
            retired, blocker, now);
    }

    internal void Observe(ChestSprintStage stage, float? distance, bool retryOrCommitted,
        bool retired, ulong blocker, DateTime now)
    {
        // A chest may be suspended before it retires if the scene loses it for a frame.
        bool lostChest = _atChest && stage == ChestSprintStage.None;
        _blocker = blocker;
        // An uninterrupted, distant first approach can still do quota work.
        _atChest = stage != ChestSprintStage.None && (stage != ChestSprintStage.Approach ||
            retryOrCommitted || distance is not float meters || !float.IsFinite(meters) ||
            meters <= FlexibleDynamicOffsetPolicy.ChestSafeHostileRadiusMeters);
        // A mimic may appear several frames after the chest disappears.
        if (retired || lostChest) _chestUntil = now.AddMilliseconds(750);
    }

    internal PullDecision Decide(ulong candidate, DateTime now, bool engaged = false)
    {
        if (engaged)
        {
            Engaged();
            return PullDecision.Allow;
        }
        bool blocker = candidate != 0 && candidate == _blocker;
        if (!blocker && (_atChest || now < _chestUntil))
            return PullDecision.WaitForChest;
        ulong first = Pending(now);
        if (first == 0 || first == candidate) return PullDecision.Allow;
        return blocker || _blocker != 0 ? PullDecision.WaitForContact : PullDecision.KeepFirst;
    }
}
