#nullable enable
using System;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Runtime;
using Dalamud.Game.ClientState.Objects.SubKinds;
using ServerClock=FFXIVClientStructs.FFXIV.Client.System.Framework.Framework;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal readonly record struct RescueMember(ulong Key,bool Alive,bool PendingRaise);
internal readonly record struct ReturnTurn(int Dead,ulong Operator,bool CanUse,bool Valid)
{
    internal bool OperatorWeak { get; init; }
}

// All clients compare stable member IDs, never local list indices or who happens
// to have a feather. Non-overlapping service windows let another survivor take
// over without any party chat or a new IPC dependency.
internal static class PartyReturnPolicy
{
    internal static uint ObjectId(uint area) => area switch
    {
        1=>2007187, 2=>2009506, 3=>2013286, 4=>2014755, _=>0
    };

    internal static bool Enabled(FarmingPlan? plan,uint area,int floor) =>
        plan is { FixedParty.Enabled:true, EmergencyTakeover:false, ReusesSave:false } &&
        plan.DungeonId==area && ObjectId(area)!=0 &&
        DeepDungeonFloorClassifier.Classify(area,floor)==DeepDungeonFloorKind.Mob;

    internal static ReturnTurn Elect(ReadOnlySpan<RescueMember> party,long serverSecond)
    {
        if (party.Length is <2 or >4) return default;
        Span<ulong> living=stackalloc ulong[4];
        int alive=0,dead=0,waiting=0;
        for(int i=0;i<party.Length;i++)
        {
            var p=party[i];
            if (p.Key==0) return default;
            for(int k=0;k<i;k++) if(party[k].Key==p.Key) return default;
            if(p.Alive) living[alive++]=p.Key;
            else { dead++; if(p.PendingRaise) waiting++; }
        }
        if (dead==waiting || alive==0) return new(dead,0,false,true);
        if (alive==1) return new(dead,living[0],true,true);
        if (serverSecond<=0) return new(dead,0,false,false);
        living[..alive].Sort();
        int rank=(int)((serverSecond/60)%alive);
        // Never begin an interaction across a change of operator.
        return new(dead,living[rank],serverSecond%60 is >=3 and <50,true);
    }

    // The elected survivor keeps the device. Weakness never grants a second
    // operator or lets the current one start a fight to charge the device.
    internal static bool WaitForRecovery(bool recovering,bool charged,bool unsafeToRise) =>
        recovering && (!charged || unsafeToRise);

    internal static bool NeedsClearing(float distanceSq,bool mimic) =>
        distanceSq <= (mimic ? 25*25 : 12*12);

    internal static float Cost(bool near,float toDeviceSq,float toPlayerSq,bool selected) =>
        (near ? 0 : 1000000) + (selected ? 0 : 1000) + (near ? toDeviceSq*.7f+toPlayerSq*.3f : toPlayerSq);

    // Some clients expose the original player Y, others the adjusted Y.
    // Only use the correction while approaching. The click uses raw live height.
    internal static bool InApproach(float distance,float signedHeight,float offset) =>
        distance<=2.4f && (Math.Abs(signedHeight)<=2.4f ||
            (float.IsFinite(offset) && Math.Abs(signedHeight-offset)<=2.4f));

    internal static bool CanTouch(bool authorized,bool ready,bool targetable,bool danger,
        float horizontal,float vertical,float offset,long settledMs) =>
        authorized && ready && targetable && !danger && horizontal<=2.4f && vertical<=2.4f &&
        float.IsFinite(offset) && Math.Abs(offset)<.1f && settledMs>=500;
}

internal sealed class PartyReturn
{
    private const string Lease="fixed-party:return";
    private uint _dungeon;
    private int _floor;
    private long _since,_stableSince,_nextScan,_nextLog,_groundSince,_sentUntil,_groundRequested;
    private int _sent;
    private ReturnTurn _turn;
    private string _stage="";
    private bool _zero;
    internal int Down => Active ? Math.Max(1,_turn.Dead) : 0;
    internal bool Active { get; private set; }
    internal bool Mine { get; private set; }
    internal bool Operating { get; set; }
    internal ulong Target { get; set; }
    internal bool Waiting(long now) => now<_sentUntil;
    internal bool CanUse(long now) => Mine && _turn.CanUse && !Waiting(now) && _sent<2;
    // Do not change the election. Every client can see a weakened operator
    // waiting for charge. Only that operator knows whether surfacing is safe.
    internal bool RecoveryWait(bool charged,bool localWeak,long now) =>
        Active && _turn is { Valid:true, Operator:not 0 } && !Waiting(now) &&
        (_turn.OperatorWeak && !charged ||
         Mine && localWeak && Operating && _stage=="weakness" && !HasLease);

    internal bool HasLease => _zero;

    internal void Reset()
    {
        Yield();
        _turn=default;
        _since=_stableSince=_nextScan=_nextLog=_sentUntil=0;
        _sent=_floor=0;
        _dungeon=0;
        Active=Mine=false;
        _stage="";
    }

    internal void Yield()
    {
        GroundOff();
        Operating=false;
        Target=0;
    }

    internal void GroundOff()
    {
        _groundSince=_groundRequested=0;
        if (!_zero) return;
        _zero=false;
        FixedPartyOffsetBridge.Release(Lease);
    }

    internal long EnsureGround(long now,float actual)
    {
        if (!_zero)
        {
            FixedPartyOffsetBridge.AcquireOnce(Lease);
            _zero=true;
            _groundRequested=now;
            return 0;
        }
        if (!float.IsFinite(actual) || Math.Abs(actual)>=.1f)
        {
            _groundSince=0;
            if (now-_groundRequested>=3500) { GroundOff(); return -1; }
            return 0;
        }
        if (_groundSince==0) _groundSince=now;
        return now-_groundSince;
    }

    internal void Sent(long now)
    {
        _sent++;
        _sentUntil=now+8000;
    }

    internal void Report(RunContext ctx,string stage,long now,object? detail=null)
    {
        if (_stage==stage && now<_nextLog) return;
        _stage=stage;
        _nextLog=now+8000;
        ctx.RecordDiagnostic?.Invoke("party-return",new {
            stage,dungeon=_dungeon,floor=_floor,dead=_turn.Dead,mine=Mine,stable=_turn.Valid,
            useWindow=_turn.CanUse,zero=_zero,attempts=_sent,detail
        });
    }

    internal void Observe(RunContext ctx,FarmingPlan plan,IPlayerCharacter self,long now,bool immediate=false)
    {
        var duty=ctx.Duty;
        if (duty.StateReadFailed || duty.IsTransitioning || DutyState.IsClientTransitioning ||
            !duty.IsInDuty || duty.IsBossFloor || ctx.DutyCompletionObserved || ctx.DutyFailureObserved ||
            !ctx.EntryReadyForDuty || ctx.Token.IsCancellationRequested || ctx.StatusIsError ||
            !PartyReturnPolicy.Enabled(plan,duty.DungeonId,duty.Floor))
        { Reset(); return; }
        if (_floor!=duty.Floor || _dungeon!=duty.DungeonId)
        {
            Reset();
            _dungeon=duty.DungeonId;
            _floor=duty.Floor;
        }
        if (!immediate && now<_nextScan) return;
        _nextScan=now+150;
        var who=Service.PlayerState.ContentId;
        var view=Read(plan,self,who);
        if (view.Valid && view.Dead==0 && Active) Report(ctx,"revived",now);
        ApplyTurn(view,who,now);
    }

    internal void ApplyTurn(ReturnTurn view,ulong who,long now)
    {
        if (view.Valid && view.Dead==0)
        {
            if(Active) Reset();
            _nextScan=now+150;
            return;
        }
        if (!Active && view.Dead==0) return;
        if (!Active) { Active=true; _since=now; }
        if (_turn.Operator!=view.Operator || _turn.Valid!=view.Valid || _turn.Dead!=view.Dead)
        {
            Yield();
            _stableSince=now;
            _sent=0;
        }
        _turn=view;
        Mine=view.Valid && who!=0 && who==view.Operator && now-_stableSince>=1000;
        if (!Mine || !view.CanUse) GroundOff();
    }

    // If the device is not yet charged, preserve an available short-distance
    // Phoenix Down. Never spend it at the same time as a device interaction.
    internal bool AllowFeather(long now,bool charged) =>
        Active && Mine && _turn.CanUse && !Waiting(now) && !_zero && Target==0 &&
        ((!charged && _turn.Dead==1) || now-_since>60000);

    private static ReturnTurn Read(FarmingPlan plan,IPlayerCharacter local,ulong self)
    {
        int n=Service.PartyList.Length;
        if(n is <2 or >4 || self==0 || (plan.IsTeam && plan.MemberCount>0 && plan.MemberCount+1!=n))
            return default;
        Span<RescueMember> members=stackalloc RescueMember[4];
        bool found=false,unknown=false;
        int fallen=0;
        for(int i=0;i<n;i++)
        {
            var member=Service.PartyList[i];
            if (member==null) return default;
            ulong key=(ulong)member.ContentId;
            bool me=key==self;
            found|=me;
            var pc=me ? local : member.GameObject as IPlayerCharacter;
            bool down=pc?.IsDead ?? (member.CurrentHP==0 && member.MaxHP>0);
            if (pc==null && (member.MaxHP==0 || member.Territory.RowId!=Service.ClientState.TerritoryType))
                unknown=true;
            bool raised=false;
            if (down)
            {
                fallen++;
                foreach(var status in member.Statuses)
                    if(status.StatusId is 148 or 1140) { raised=true; break; }
            }
            members[i]=new(key,!down,raised);
        }
        if(!found) return default;
        var selected=PartyReturnPolicy.Elect(members[..n],
            fallen>0 && n-fallen>1 ? ServerClock.GetServerTime() : 0);
        if (unknown) return new(selected.Dead,0,false,false);
        if (!selected.Valid || selected.Operator==0) return selected;
        // Read the winner only after all clients have selected the same
        // operator. An incomplete status observation cannot authorize a click.
        for (int i=0;i<n;i++)
        {
            var member=Service.PartyList[i];
            if (member==null || (ulong)member.ContentId!=selected.Operator) continue;
            var player=selected.Operator==self ? local : member.GameObject as IPlayerCharacter;
            if (player!=null)
                return selected with { OperatorWeak=RevivalWindow.ReadWeakness(player,out _)!=0 };
            foreach (var status in member.Statuses)
                if (RevivalWindow.Weakness(status.StatusId))
                    return selected with { OperatorWeak=true };
            break;
        }
        return selected;
    }
}
