#nullable enable
using System;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal enum GoldStep { Wait, Spend, Reopen, Skip }

// One instance per run on the API 13 path. A response may arrive inside the
// original interaction call, before EntityId is written back to the attempt.
internal sealed partial class GoldReceipt
{
    private const long ReplyWindow=3000;
    // Only the TW interaction service creates this tracker. A route change,
    // combat interruption or new OpenChestOp must not erase issued attempts.
    private readonly System.Collections.Generic.Dictionary<(uint,ulong),(long At,int Sends,bool Reopened)> _dispatches=new();
    private const long MinimumReplyMs=1000;
    partial void TraceGoldWindow();

    private readonly object _sync=new();
    private uint _area,_entity;
    private ulong _object;
    private long _observedSequence;
    private int _floor;
    private long _generation,_sentAt,_ambiguousUntil,_lastSequence;
    private ChestInteractionAttempt? _attempt;
    private bool _calling,_sent,_conflict,_reported;
    private NativeDeepDungeonLogMessage? _notice;
    private uint? _slot;
    private bool _spent;
    internal bool AwaitingReopen {get;private set;}
    internal bool Reopened {get;private set;}
    internal bool Pending {get {lock(_sync)return _notice!=null||AwaitingReopen;}}
    internal bool Spent=>_spent;
    internal uint? Slot=>_slot;
    internal bool IsOwner(ChestInteractionAttempt? attempt) => attempt!=null && _attempt==attempt;

    internal void BindFloor(uint area,int floor,long generation)
    {
        if((_area,_floor,_generation)==(area,floor,generation))return;
        lock(_sync)
        {
            _area=area; _floor=floor; _generation=generation;
            _attempt=null;
            _dispatches.Clear();
            _notice=null;
            _slot=null;
            AwaitingReopen=Reopened=_sent=_calling=_conflict=_spent=false;
        }
    }
    internal bool Begin(ChestInteractionAttempt attempt,uint entity,long now,ulong objectId=0)
    {
        if (attempt.Waypoint.Kind!=FloorChestKind.Gold)return true;
        lock(_sync)
        {
            if(entity==0 || attempt.EntityId!=0 && attempt.EntityId!=entity)return false;
            if(attempt.GoldCapacityDeferred || _calling)return false;
            bool authorisedReopen=IsOwner(attempt) && AwaitingReopen && _spent && !_conflict &&
                _entity==entity && _object==objectId;
            if(_dispatches.TryGetValue((entity,objectId),out var last) && !authorisedReopen)
            {
                if((!attempt.GoldSlotsKnownFree || last.Reopened) && now-last.At<MinimumReplyMs)return false;
                if(last.Reopened || !attempt.GoldSlotsKnownFree && last.Sends>=2)
                {
                    attempt.GoldCapacityDeferred=true;
                    TwTrace.Emit("tw-chest-result",new {stage="no-confirmation",area=_area,floor=_floor,
                        entity,dispatches=last.Sends,reopened=last.Reopened,ageMs=now-last.At},
                        "gold-no-confirmation",$"{_generation}/{entity}");
                    return false;
                }
            }
            if(_attempt!=attempt)
            {
                _observedSequence=0;
                if(_entity!=0 && (_entity!=entity || _object!=objectId || _attempt==null))
                    _ambiguousUntil=_sentAt+ReplyWindow;
                _attempt=attempt;
                _notice=null; _slot=null;
                _conflict=_spent=AwaitingReopen=Reopened=false;
                attempt.Gold=this;
            }
            else if(_entity!=entity || _object!=objectId || _notice!=null)return false;
            _object=objectId;
            _entity=entity;_sentAt=now;_sent=false;_calling=true;
            TraceGoldWindow();
            return true;
        }
    }
    internal void End(ChestInteractionAttempt attempt,bool dispatched)
    {
        lock(_sync)
        {
            if(!_calling || !IsOwner(attempt))return;
            _calling=false;
            _sent=dispatched;
            if(dispatched)
            {
                _dispatches.TryGetValue((_entity,_object),out var previous);
                _dispatches[(_entity,_object)]=(_sentAt,previous.Sends+1,AwaitingReopen || previous.Reopened);
            }
            if(!dispatched)
            {
                _notice=null;_slot=null;
                attempt.PendingGoldOvercapSlotIndex=null;
                Report("dispatch-rejected");
            }
            else if(AwaitingReopen)
            {
                AwaitingReopen=false;Reopened=true;
                Report("reopen-dispatched");
            }
            else Report("dispatched");
        }
    }
    internal string Observe(ChestInteractionAttempt? attempt,uint area,int floor,long generation,
        NativeDeepDungeonLogMessage msg,long now)
    {
        lock(_sync)
        {
            string Reject(string why)
            {
                TwTrace.Emit("tw-chest-result",new {stage="rejected",why,area,floor,generation,
                    entity=attempt?.EntityId,kind=attempt?.Waypoint.Kind.ToString(),sequence=msg.Sequence},"gold-reject",why);
                return why;
            }
            if(msg.Id!=7222 || msg.Sequence<=_lastSequence)return Reject("stale-sequence");
            _lastSequence=msg.Sequence;
            if(area==0 || floor<=0 || (area,floor,generation)!=(_area,_floor,_generation))return Reject("floor-changed");
            if(!IsOwner(attempt) || attempt!.Waypoint.Kind!=FloorChestKind.Gold ||
                !_calling && (!_sent || attempt.EntityId!=_entity || attempt.NativeDispatchCount<1) ||
                attempt.AcceptanceRecorded)return Reject("not-issued");
            if(now<_sentAt || now-_sentAt>ReplyWindow)return Reject("late");
            if(now<_ambiguousUntil)return Reject("different-recent-chest");
            if(AwaitingReopen && !_calling)return Reject("waiting-reopen");
            if(_notice is { } previous)
            {
                if(previous.Value1!=msg.Value1 || previous.HasString!=msg.HasString ||
                    previous.ParameterCount!=msg.ParameterCount)_conflict=true;
                return Reject(_conflict?"conflicting":"duplicate");
            }
            _observedSequence=msg.Sequence;
            _notice=msg;
            _reported=false;
            bool numeric=!msg.HasString && msg.ParameterCount>0;
            if(numeric && ChatWatchers.TryMapGoldChestOvercapSlot(msg.Value1,area,out var slot))
                attempt.PendingGoldOvercapSlotIndex=_slot=slot;
            _conflict|=Reopened || AwaitingReopen;
            Report(_slot==null?"unconfirmed-variant":"correlated");
            return "recorded";
        }
    }
    internal bool SameObject(ulong objectId)=>_object==objectId;
    internal bool Matches(ChestInteractionAttempt attempt,uint area,int floor,long generation)
        => IsOwner(attempt) && _sent && attempt.NativeDispatchCount>0 && _entity!=0 && _entity==attempt.EntityId &&
            (_area,_floor,_generation)==(area,floor,generation);

    internal GoldStep Decide(int stock,bool busy,bool usable)
    {
        lock(_sync)
        {
            if(_notice==null || !_sent)return GoldStep.Wait;
            if(_conflict || Reopened || _slot==null)
            {
                if(!_reported && _slot==null)DescribeVariant(_notice.Value);
                _reported=true;
                return GoldStep.Skip;
            }
            if(busy || stock<0 || stock>3)return GoldStep.Wait;
            if(_spent)return stock==2 ? GoldStep.Reopen : GoldStep.Wait;
            if(stock<3)return GoldStep.Skip;
            return usable ? GoldStep.Spend : GoldStep.Skip;
        }
    }
    partial void DescribeVariant(NativeDeepDungeonLogMessage message);
    internal void MarkSpent(){_spent=true;Report("relief-sent");}
    internal void PrepareReopen(ChestInteractionAttempt attempt)
    {
        lock(_sync)
        {
            if(!IsOwner(attempt) || !_spent || _conflict)return;
            Report("inventory-decreased");
            _notice=null;_slot=null;
            AwaitingReopen=true;
            attempt.PendingGoldOvercapSlotIndex=null;
            attempt.AcceptanceRecorded=false;
            attempt.NextInteractAt=DateTime.MinValue;
            attempt.Reapproaching=false;
        }
    }
    internal void Report(string stage,int? count=null)
    {
        TwTrace.Emit("tw-chest-result",new {stage,area=_area,floor=_floor,generation=_generation,entity=_entity,
            kind="Gold",slot=_slot,count,spent=_spent,reopen=Reopened,seq=_observedSequence,
            observed=_notice.HasValue,dispatches=_attempt?.NativeDispatchCount},
            "gold-"+stage,$"{_entity}/{_slot}/{count}");
    }
}
