#nullable enable
using System;

namespace DeepDungeon.Fsd.Core;

[Flags]
public enum SummitSignal { None=0, BonusItem=1, Discovery=2, LinkedItem=4, Conflict=8 }
public enum SummitPayment { Waiting, Received, Rejected, TimedOut }

// One dispatched interaction, owned by one run context. Registration only permits
// a normal exit. Only a later inventory delta permits accounting and save cleanup.
public sealed class SummitReceipt
{
    public readonly uint Dungeon, ObjectBase, Item;
    public readonly int Floor, Before;
    public readonly ulong Target;
    public readonly uint? BonusBefore;
    private readonly (ulong Actor,uint Job) _owner;
    private readonly long _sequence, _sent;
    private long? _stableAt, _outside, _paidAt;
    private long _lastEvidence, _lastPaid;
    private bool _closed;
    public bool Registered { get; private set; }
    public SummitSignal Evidence { get; private set; }
    public bool HasRoom { get; private set; }

    public SummitReceipt(uint dungeon,int floor,uint objectBase,ulong target,uint item,int before,
        uint? bonusBefore,(ulong Actor,uint Job) owner,long sequence,long sent)
    {
        Dungeon=dungeon; Floor=floor; ObjectBase=objectBase; Target=target; Item=item;
        Before=before; BonusBefore=bonusBefore; _owner=owner; _sequence=sequence; _sent=sent;
    }

    public static bool StayAfterReward(FarmingPlan? plan,uint dungeon,bool? repeat=null)
    {
        if (plan is { HoldAfterClear:true } or { StopsForTerminalReview:true }) return true;
        if (dungeon is not (1 or 2) || plan?.Target!=null) return false;
        if (plan is { ClimbSeries:true } && plan.ValidSeries()) return false;
        // Preserve one-shot inspections and previously retained terminal rooms.
        return plan is not { Mode:FarmingMode.DeepProgression, SaveUse:SaveUse.Create,
            EmergencyTakeover:false, StopAfterFloor:null } || !(repeat ?? (plan.Infinite || plan.TargetCycles>1));
    }

    public bool SameOwner((ulong Actor,uint Job) owner) =>
        _owner.Actor!=0 && _owner.Job!=0 && _owner==owner;

    public bool Matches(uint dungeon,int floor,ulong target,(ulong Actor,uint Job) owner) =>
        dungeon==Dungeon && floor==Floor && target!=0 && target==Target && SameOwner(owner) &&
        Before>=0 && AltarBagEvidence.ValidTarget(Dungeon,Floor,ObjectBase,Item);

    public bool Observe(long now,uint dungeon,int floor,ulong consumedActor,(ulong Actor,uint Job) owner,
        long sequence,bool failed,bool mechanism,uint? bonus,SummitSignal signal,
        int? total,int? slots,bool hasRoom)
    {
        if (_closed || Registered) return false;
        HasRoom=hasRoom;
        if (failed || now<_sent || now-_sent>TerminalTiming.ConfirmationSeconds*1000L ||
            (signal & SummitSignal.Conflict)!=0 || dungeon!=Dungeon || floor!=Floor ||
            (owner.Actor!=0 && owner.Job!=0 && !SameOwner(owner)) ||
            (consumedActor!=0 && consumedActor!=Target) ||
            (bonus is >0 && bonus!=BonusBefore && bonus!=Item))
        {
            _closed=true;
            return false;
        }

        // A pre-existing ID, duty completion or the appearance of an exit
        // cannot independently establish a newly registered reward.
        Evidence=signal & (SummitSignal.Discovery | SummitSignal.LinkedItem);
        if (BonusBefore==0 && bonus==Item) Evidence|=SummitSignal.BonusItem;
        if (!mechanism || _sequence!=0 || sequence!=_sequence+1 ||
            !Matches(dungeon,floor,consumedActor,owner) || Evidence==SummitSignal.None ||
            !hasRoom || total!=Before || slots!=Before)
        {
            _stableAt=null;
            return false;
        }
        if (_stableAt==null || now<_lastEvidence || now-_lastEvidence>2000) _stableAt=now;
        _lastEvidence=now;
        // Give the ordinary, immediate-credit path priority.
        return Registered=now-_sent>=1500 && now-_stableAt.Value>=250;
    }

    public SummitPayment Settle(long now,(ulong Actor,uint Job) owner,bool validExit,int? total,int? slots)
    {
        if (_closed || !Registered || !validExit || now<_sent ||
            (owner.Actor!=0 && owner.Actor!=_owner.Actor) || (owner.Job!=0 && owner.Job!=_owner.Job))
        {
            _closed=true;
            return SummitPayment.Rejected;
        }
        _outside??=now;
        if (now-_outside.Value>=45000)
        {
            _closed=true;
            return SummitPayment.TimedOut;
        }
        // Same four personal bags, exactly one new copy. Allow a stale
        // aggregate only after a longer series of matching physical samples.
        if (!SameOwner(owner) || slots!=Before+1 || (total!=Before+1 && total!=Before))
        {
            _paidAt=null;
            return SummitPayment.Waiting;
        }
        if (_paidAt==null || now<_lastPaid || now-_lastPaid>2000) _paidAt=now;
        _lastPaid=now;
        if (now-_paidAt.Value < (total==slots ? 250 : 2000)) return SummitPayment.Waiting;
        _closed=true;
        return SummitPayment.Received;
    }
}
