#nullable enable
using System;
using System.Text.Json.Serialization;

namespace DeepDungeon.Fsd.Runtime;

public enum ThreatKind { Observed, Nearby, BeforePull, Engaged, Unavoidable }

public readonly record struct RangedThreat(bool Observed, bool Nearby, bool Pull, bool Engaged, bool Underground)
{
    public const float NearRadius = 25f;
    public int ExtraNearby { get; init; }
    public int NearbyCount => Nearby ? ExtraNearby + 1 : 0;
}

public sealed record ThreatFilter(ThreatKind Kind, bool UndergroundOnly)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int MinimumNearby { get; init; }
    public bool ShouldSerializeMinimumNearby() => MinimumNearby != 0;
    public bool Valid(ItemTrigger trigger) => Enum.IsDefined(Kind) &&
        (MinimumNearby == 0 || Kind == ThreatKind.Nearby && MinimumNearby is >= 2 and <= 10) &&
        trigger is not (ItemTrigger.Boss or ItemTrigger.Never) &&
        !(Kind == ThreatKind.BeforePull && trigger is ItemTrigger.Default or ItemTrigger.Combat or
            ItemTrigger.Emergency or ItemTrigger.PassageOpen);

    public bool Matches(RangedThreat state) => (!UndergroundOnly || state.Underground) && Kind switch
    {
        ThreatKind.Observed => state.Observed,
        ThreatKind.Nearby => state.Nearby && state.NearbyCount >= MinimumNearby,
        ThreatKind.BeforePull => state.Pull,
        ThreatKind.Engaged => state.Engaged,
        ThreatKind.Unavoidable => state.Engaged || state.Pull,
        _ => false
    };
}
