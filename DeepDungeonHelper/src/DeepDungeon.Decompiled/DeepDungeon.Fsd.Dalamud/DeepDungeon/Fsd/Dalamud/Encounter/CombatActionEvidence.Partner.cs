#nullable enable
using System;
using System.Collections.Generic;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace DeepDungeon.Fsd.Dalamud.Encounter;

internal readonly record struct PartnerSample(bool Complete, ulong Target, int Failures, DateTime Last)
{
    internal bool Repeated => Complete && Target != 0 && Failures >= 3;
}

internal sealed partial class CombatActionEvidence
{
    internal const uint ClosedPosition = 16006;

    internal PartnerSample ReadPartner(ulong enemy, uint self, DateTime continuous, DateTime now)
    {
        var since = PartnerSince(continuous, now);
        if (!LiveCaptureAvailable || since == default || _startedAt > continuous) return default;
        lock (_sync)
        {
            if (_lastDroppedCall >= continuous || _lastDroppedEffect >= continuous) return default;
            return ClassifyPartner(_calls, _effects, enemy, self, continuous, now, true);
        }
    }

    private static DateTime PartnerSince(DateTime start, DateTime now) =>
        start == default || start > now ? default : (now - start).TotalSeconds > 2.5 ? now.AddSeconds(-2.5) : start;

    // TargetId is the actual recipient. HardTargetId only scopes the analysis to this enemy.
    internal static PartnerSample ClassifyPartner(IEnumerable<ActionCall> calls, IEnumerable<EffectReceipt> effects,
        ulong enemy, uint self, DateTime continuous, DateTime now, bool complete)
    {
        var since = PartnerSince(continuous, now);
        if (!complete || since == default || self == 0 || enemy == 0 || enemy == self) return default;
        var none = new PartnerSample(true, 0, 0, default);
        DateTime first = default, last = default;
        int failures = 0;
        ulong partner = 0;
        foreach (var c in calls)
        {
            if (c.At < continuous || c.At > now) continue;
            // Count failures over a short interval, but preserve real enemy evidence
            // and successful action submissions from the whole continuous stand.
            if (c.TargetId == enemy || c.QueuedTargetId == enemy) return none;
            if (c.At < since)
            {
                if (c.Type == ActionType.Action && (c.ClientResult || c.NewSequence.HasValue)) return none;
                continue;
            }
            if (c.BlockedByMechanic || c.ClientResult || c.NewSequence.HasValue ||
                c.QueuedActionId.HasValue || c.QueuedTargetId.HasValue)
                return none;
            if (c.Type != ActionType.Action) continue;
            if (c.ActionId != ClosedPosition || c.TargetId is 0 or 0xE0000000 || c.TargetId == self ||
                c.HardTargetId != enemy || partner != 0 && c.TargetId != partner) return none;
            partner = c.TargetId;
            // UseActionLocation can be nested in the same UseAction call.
            if (c.GroundTargeted) continue;
            if (c.Mode != (ActionManager.UseActionMode)0) return none;
            if (last != default && (c.At - last).TotalMilliseconds < 30) continue;
            if (first == default) first = c.At;
            last = c.At;
            failures++;
        }
        if (failures < 3 || (last-first).TotalMilliseconds < 150 || (now-last).TotalMilliseconds > 600) return none;
        foreach (var e in effects)
        {
            if (e.At < continuous || e.At > now) continue;
            if (Hits(e, enemy) || e.CasterEntityId == self && e.ActionType == (byte)ActionType.Action)
                return none;
        }
        return new(true, partner, failures, last);
    }
}
