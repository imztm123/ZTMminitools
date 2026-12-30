#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;

namespace DeepDungeon.Fsd.Core;

// These are observations about HoH, not a replacement for native passage availability.
public static class HohLanternPolicy
{
    public const uint Lamp = 2009507;
    public static readonly NavigationRange Trigger = new(1.5f);
    public static bool Applies(uint area, int floor) => area == 2 && floor is > 0 and < 100 && floor % 10 != 0;
    public static bool Risk(uint? arg) => arg is 0x1D0502 or 0x1E0502 or 0x1F0502;
    public static bool Preferred(uint? arg) => arg == 0x502;

    public readonly record struct Option(PassageBeacon Beacon, uint? Arg, bool Stable, bool Eligible, float OriginalCost);

    // The baseline is selected first with all existing filters. No forced exclusion, even
    // when all known candidates look risky. A state-16 lamp is never promoted.
    public static ulong Predict(IReadOnlyList<Option> options, ulong original)
    {
        if (original == 0) return 0;
        int ready = 0;
        ulong preferred = 0;
        bool includesOriginal = false;
        for (int i = 0; i < options.Count; ++i)
        {
            var x = options[i];
            var b = x.Beacon;
            if (b.BaseId != Lamp) return 0;
            if (NativePassageAvailability.IsRemoved(b.BaseId,b.State) || !x.Eligible) continue;
            if (!NativePassageAvailability.IsAvailable(b.BaseId,b.State) || b.ActorId == 0 ||
                !x.Stable || b.Room < 0 || !float.IsFinite(x.OriginalCost) || !float.IsFinite(b.Position.LengthSquared()))
                return 0;
            for (int j=0;j<i;j++) if (options[j].Beacon.ActorId == b.ActorId) return 0;
            includesOriginal |= b.ActorId == original;
            ready++;
            if (Preferred(x.Arg))
            {
                if (preferred != 0) return 0;
                preferred = b.ActorId;
            }
            else if (!Risk(x.Arg)) return 0;
        }
        return includesOriginal && ready >= 2 ? preferred : 0;
    }

    public static bool Clear(Vector2 from, Vector2 to, IReadOnlyList<Option> lamps, ulong destination)
    {
        if (!float.IsFinite(from.LengthSquared()) || !float.IsFinite(to.LengthSquared())) return false;
        var delta = to-from;
        float len = delta.LengthSquared();
        float margin = Trigger.Radius + NavigationRange.MovementTolerance;
        foreach (var lamp in lamps)
        {
            var b = lamp.Beacon;
            if (b.ActorId == destination || NativePassageAvailability.IsRemoved(b.BaseId,b.State)) continue;
            Vector2 q = new(b.Position.X,b.Position.Z);
            if (!float.IsFinite(q.LengthSquared())) return false;
            float t = len > 0 ? Math.Clamp(Vector2.Dot(q-from,delta)/len,0,1) : 0;
            if (Vector2.DistanceSquared(q, from + delta*t) <= margin*margin) return false;
        }
        return true;
    }
}
