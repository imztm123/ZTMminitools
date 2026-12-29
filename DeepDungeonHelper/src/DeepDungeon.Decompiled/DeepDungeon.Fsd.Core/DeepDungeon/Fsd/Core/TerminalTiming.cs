using System;

namespace DeepDungeon.Fsd.Core;

public static class TerminalTiming
{
    public const int ApproachSeconds = 120;
    public const int ConfirmationSeconds = 90;
    public const int StairsSeconds = 180;
    public const int RewardApproachSeconds = 180;
    public const int RewardSpawnSeconds = 60;
    public const int ChestSpawnSeconds = 45;

    // A late first observation or landing still gets a full leg. The anchor
    // is set once, never renewed by movement, IPC retries or interaction spam.
    public static bool ApproachExpired(DateTime started, DateTime accessible, DateTime now) =>
        started != default && (now - started).TotalSeconds >= ApproachSeconds &&
        (accessible == default || (now - accessible).TotalSeconds >= 60);

    public static bool InteractionExpired(DateTime started, DateTime accessible, DateTime dispatched, DateTime now) =>
        dispatched == default ? ApproachExpired(started, accessible, now) :
        (now - dispatched).TotalSeconds >= ConfirmationSeconds;
}
