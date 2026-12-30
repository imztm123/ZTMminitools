using System;

namespace DeepDungeon.Fsd.Dalamud.Coord;

// Only Orthos-specific eligibility belongs here. Control, readback, receipts
// and overlap resolution are shared with the other three dungeons.
internal static class EoGazeGuard
{
    internal const uint FitterFear = 32896;
    internal const uint NakedSoul = 32915;
    internal const double FitterSettle = 1.35;

    internal static GazeRule Describe(ushort zone, uint action, uint nameId) => (zone, action) switch
    {
        (1102, 32437) or (1106, 32667) => GazeRule.Around(40),
        (1107, 32761 or 32762) => GazeRule.Around(33),
        (1107, 32731) => GazeRule.Around(5),
        (1107, 32737) => GazeRule.Around(20),
        (1108, FitterFear) => GazeRule.Around(30, 2.8f),
        // No fan angle in the game omen. Match AutoHints' no-omen frontal
        // hemisphere rather than assuming a narrow cone or a full circle.
        (1108, NakedSoul) => GazeRule.Fan(20, MathF.PI / 2, 2.45f),
        // A dread beast is independent of the usual ten-floor enemy roster.
        (_, 32721 or 32722 or 32723) when nameId == 12322 => GazeRule.Around(60),
        (_, 32386 or 32427 or 32448 or 32967 or 32721 or 32722 or 32723) => GazeRule.Watch,
        _ => default
    };
}
