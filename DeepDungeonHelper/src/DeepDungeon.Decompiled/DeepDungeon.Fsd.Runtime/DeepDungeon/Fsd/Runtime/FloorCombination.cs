#nullable enable
using System;
using System.Numerics;

namespace DeepDungeon.Fsd.Runtime;

// These bits belong to DDH's share format. They are independent of the game row IDs.
[Flags]
public enum FloorMask
{
    None = 0, ItemPenalty = 1, Blind = 2, HpPenalty = 4, DamagePenalty = 8, AbilityPenalty = 16,
    SprintPenalty = 32, KnockbackPenalty = 64, RegenPenalty = 128, MagicitePenalty = 256,
    DemiclonePenalty = 512, IncensePenalty = 1024, Gloom = 2048,
    Haste = 4096, HpMpBoost = 8192, Sprint = 16384
}

public enum CombinationMode { Any, All, AtLeast }

public sealed record FloorCombination(CombinationMode Mode, FloorMask Include, FloorMask Exclude, int Minimum)
{
    private const FloorMask Status = FloorMask.Blind | FloorMask.HpPenalty | FloorMask.DamagePenalty |
        FloorMask.AbilityPenalty | FloorMask.Haste | FloorMask.HpMpBoost | FloorMask.Sprint;
    private const FloorMask Bans = FloorMask.ItemPenalty | FloorMask.SprintPenalty | FloorMask.KnockbackPenalty |
        FloorMask.RegenPenalty | FloorMask.MagicitePenalty | FloorMask.DemiclonePenalty | FloorMask.IncensePenalty;
    private const FloorMask Known = Status | Bans | FloorMask.Gloom;

    public static FloorMask Available(int dungeon) => dungeon switch
    {
        0 => Known,
        1 => Known & ~(FloorMask.MagicitePenalty | FloorMask.DemiclonePenalty | FloorMask.IncensePenalty),
        2 => Known & ~(FloorMask.DemiclonePenalty | FloorMask.IncensePenalty),
        3 => Known & ~(FloorMask.MagicitePenalty | FloorMask.IncensePenalty),
        4 => Known & ~(FloorMask.MagicitePenalty | FloorMask.DemiclonePenalty),
        _ => FloorMask.None
    };

    public int Required() => Mode switch
    {
        CombinationMode.Any => 1,
        CombinationMode.All => BitOperations.PopCount((uint)Include),
        CombinationMode.AtLeast => Minimum,
        _ => int.MaxValue
    };

    // A floor has at most one row per director channel. Never count two
    // mutually exclusive penalties towards the requested minimum.
    public int Possible() => ((Include & Status) != 0 ? 1 : 0) + ((Include & Bans) != 0 ? 1 : 0) +
        ((Include & FloorMask.Gloom) != 0 ? 1 : 0);

    public bool Valid(int dungeon) =>
        Include != 0 && (Include & Exclude) == 0 && ((Include | Exclude) & ~Available(dungeon)) == 0 &&
        Minimum is >= 1 and <= 3 && (Mode == CombinationMode.AtLeast || Minimum == 1) &&
        Required() <= Possible();

    public bool Matches(FloorMask active) =>
        (active & Exclude) == 0 && Include != 0 && Required() >= 1 &&
        BitOperations.PopCount((uint)(active & Include)) >= Required();
}
