using System;

namespace DeepDungeon.Fsd.Core;

// Read the same bag item twice before allowing a click. Loading a bag must
// never turn a missing sample into a zero baseline.
public sealed class TerminalRewardReceipt
{
    public uint Item { get; private set; }
    public ulong Actor { get; private set; }
    public int? Before { get; private set; }
    public int? After { get; private set; }
    public int? Delta => After - Before;
    private DateTime _observed;
    private bool _stable;

    public bool Prepare(uint item, ulong actor, int? count, DateTime now)
    {
        if (item == 0 || actor == 0 || count is null or < 0 || item != Item || actor != Actor || Before != count)
        {
            Item = item;
            Actor = actor;
            Before = count;
            After = null;
            _observed = now;
            _stable = false;
            return false;
        }
        return _stable = (now - _observed).TotalMilliseconds >= 250;
    }

    public bool Increased(uint item, ulong dispatchedActor, int? current, bool failed)
    {
        After = current;
        return _stable && !failed && item != 0 && item == Item && dispatchedActor != 0 &&
               dispatchedActor == Actor && Delta > 0;
    }

    public static bool BlockExit(bool verified, bool roomSeen, uint dungeon, int floor,
        bool required, bool completed, bool failed) =>
        !verified && (roomSeen || Potd200RewardPolicy.IsTerminal(dungeon, floor) ||
            ResultAltarPolicy.TryGet(dungeon, floor, out _) || (required && completed && !failed));
}
