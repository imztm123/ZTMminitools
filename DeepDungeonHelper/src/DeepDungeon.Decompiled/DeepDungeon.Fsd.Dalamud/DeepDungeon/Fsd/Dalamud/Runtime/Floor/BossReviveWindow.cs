#nullable enable

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

// Lives with a single FloorBossController. Only an observed death in a
// previously engaged fight may start a reset check. Never block live combat.
internal readonly record struct BossLife(ulong Id,uint Base,uint Max,uint Hp,bool Fighting)
{
    internal bool Known => Id!=0 && Base!=0 && Max>0 && Hp>0 && Hp<=Max;
    internal bool SameBoss(BossLife other) => Known && other.Known && Base==other.Base && Max==other.Max;
}

internal enum BossReturnStage { None, Down, Checking, Weak, Preparing }

internal sealed class BossReviveWindow
{
    private BossLife _before, _reset;
    private long _firstAlive, _seenAt, _healthySince, _missingAt;
    internal BossReturnStage Stage { get; private set; }
    internal bool Holding => Stage!=BossReturnStage.None;
    internal bool WaitingForWeakness => Stage==BossReturnStage.Weak;
    internal bool CombatResumed { get; private set; }
    internal uint ExpectedBase => _before.Base;
    internal ulong ConfirmedId => _reset.Id;
    internal string Reason { get; private set; }="none";

    internal void Remember(BossLife boss)
    {
        if (Holding || !boss.Known || !boss.Fighting) return;
        // A temporary add must not replace the observed primary target.
        if (!_before.Known || boss.Max>=_before.Max) _before=boss;
    }

    internal bool Arm()
    {
        if (!_before.Known || Stage==BossReturnStage.Down) return false;
        _firstAlive=_seenAt=_healthySince=_missingAt=-1;
        _reset=default;
        CombatResumed=false;
        Stage=BossReturnStage.Down;
        Reason="dead";
        return true;
    }

    internal void Release(string reason)
    {
        Stage=BossReturnStage.None;
        _before=_reset=default;
        Reason=reason;
    }

    internal bool Wait(long now,BossLife current,bool inCombat,bool weakened,bool completed)
    {
        if (!Holding) return false;
        if (completed || inCombat || current.Fighting)
        {
            CombatResumed=!completed;
            Release(completed?"completed":"live-combat");
            return false;
        }
        if (_firstAlive<0) _firstAlive=now;
        if (Stage==BossReturnStage.Down) Stage=BossReturnStage.Checking;
        if (!current.Known)
        {
            if (_missingAt<0) _missingAt=now;
            _healthySince=-1;
            if (now-_missingAt>=1500) Release("missing-boss");
            return Holding;
        }
        _missingAt=-1;
        if (!_before.SameBoss(current) || current.Hp!=current.Max ||
            (_before.Id==current.Id && _before.Hp==_before.Max) ||
            (_reset.Known && _reset.Id!=current.Id))
        {
            Release("reset-unconfirmed");
            return false;
        }
        if (!_reset.Known)
        {
            _reset=current;
            _seenAt=now;
            Reason="reset-full-hp";
        }
        if (weakened)
        {
            _healthySince=-1;
            Stage=BossReturnStage.Weak;
            Reason="waiting-weakness";
            return true;
        }
        if (_healthySince<0) _healthySince=now;
        if (now-_firstAlive<1000 || now-_seenAt<300 || now-_healthySince<550) return true;
        Stage=BossReturnStage.Preparing;
        Reason="normal-preparation";
        return false;
    }
}
