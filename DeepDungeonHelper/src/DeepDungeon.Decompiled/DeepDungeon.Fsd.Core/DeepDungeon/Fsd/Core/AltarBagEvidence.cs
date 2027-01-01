#nullable enable
using System;

namespace DeepDungeon.Fsd.Core;

// Terminal reward corroboration for a cached aggregate count. Never compare a bag
// baseline with a different inventory scope, nor credit a completion alone.
public sealed class AltarBagEvidence
{
    private readonly TerminalRewardReceipt _baseline = new();
    private DateTime _changedAt;
    private int? _candidate;
    private bool _ready;
    public int? Before => _baseline.Before;
    public bool Ready => _ready;
    public int? Last { get; private set; }

    public void SampleBefore(uint item, ulong actor, int? aggregate, int? bags, DateTime now)
    {
        _ready = _baseline.Prepare(item, actor, bags == aggregate ? bags : null, now);
        _candidate = Last = null;
    }

    public bool Corroborated(uint item, ulong actor, int? before, int? aggregate, int? bags,
        DateTime now, bool completion, bool failed)
    {
        Last = bags;
        if (!_ready || !completion || failed || _baseline.Before != before || aggregate != before ||
            !_baseline.Increased(item,actor,bags,failed) || _baseline.Delta != 1)
        {
            _candidate = null;
            return false;
        }
        if (bags != _candidate || now < _changedAt || now - _changedAt > TimeSpan.FromSeconds(2))
        {
            _candidate = bags;
            _changedAt = now;
            return false;
        }
        return (now - _changedAt).TotalMilliseconds >= 250;
    }

    public static bool ValidTarget(uint dungeon,int floor,uint objectBaseId,uint item)
    {
        if (item==0 || objectBaseId==0) return false;
        if (Potd200RewardPolicy.IsTerminal(dungeon,floor))
            return Potd200RewardPolicy.TryGet(objectBaseId,out var reward) && reward.ItemId==item;
        return ResultAltarPolicy.TryGet(dungeon,floor,out var altar) &&
            altar.BaseId==objectBaseId && altar.RewardItem==item;
    }

    public static bool WitnessedPotd(bool sameObjectConsumed,long before,long after,bool failed) =>
        !failed && (sameObjectConsumed || after>before);

}
