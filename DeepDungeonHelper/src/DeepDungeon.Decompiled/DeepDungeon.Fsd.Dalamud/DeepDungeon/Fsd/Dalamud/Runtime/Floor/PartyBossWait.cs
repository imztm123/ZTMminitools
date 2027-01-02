#nullable enable
using System;
using Dalamud.Game.ClientState.Objects.SubKinds;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal readonly record struct PartyBossReading(bool Complete, bool Fighting, bool Weak, int Seconds);

// Only the initial pull is held. Once any living member is in combat the
// existing mechanic, re-entry and evade controllers always take precedence.
internal sealed class PartyBossWait
{
    private uint _dungeon;
    private int _floor;
    private long _clearSince=-1, _missingSince=-1, _lastCombat=-1, _lastSample=-1;
    private bool _cleared;
    internal bool Holding { get; private set; }
    internal bool ObservedWeak { get; private set; }
    internal bool Fighting { get; private set; }
    internal int Seconds { get; private set; }

    internal bool Applies(uint dungeon,int floor) =>
        dungeon==_dungeon && floor==_floor && floor>0;

    internal void Reset()
    {
        _floor=0;
        _dungeon=0;
        _clearSince=_missingSince=_lastCombat=_lastSample=-1;
        Holding=ObservedWeak=Fighting=_cleared=false;
        Seconds=0;
    }

    internal bool Decide(uint dungeon,int floor,long now,PartyBossReading reading)
    {
        if (!Applies(dungeon,floor))
        {
            Reset();
            _dungeon=dungeon;
            _floor=floor;
        }
        _lastSample=now;
        if (reading.Fighting) _lastCombat=now;
        // Do not resume a pre-pull wait on a single dropped combat flag.
        Fighting=reading.Fighting || _lastCombat>=0 && now-_lastCombat<1200;
        if (Fighting)
        {
            _cleared=true;
            _clearSince=now-550;
            _missingSince=-1;
            ObservedWeak=false;
            Seconds=0;
            return Holding=false;
        }
        if (reading.Weak)
        {
            ObservedWeak=true;
            _cleared=false;
            _clearSince=_missingSince=-1;
            Seconds=reading.Seconds;
            return Holding=true;
        }
        Seconds=0;
        // A roster update alone cannot halt an authorized approach. A
        // fresh positive status above always revokes the prior clearance.
        if (_cleared) return Holding=false;
        if (!reading.Complete)
        {
            _clearSince=-1;
            if (_missingSince<0) _missingSince=now;
            // Ordinary loading may briefly have an incomplete party. Do not
            // invent a debuff, or let missing data clear an observed debuff.
            if (ObservedWeak || now-_missingSince<4000) return Holding=true;
            _cleared=true;
            return Holding=false;
        }
        _missingSince=-1;
        if (_clearSince<0 || now<_clearSince) _clearSince=now;
        if (now-_clearSince<550) return Holding=true;
        ObservedWeak=false;
        _cleared=true;
        return Holding=false;
    }

    internal bool Update(RunContext context,uint area,int floor,bool inCombat,bool completed)
    {
        var plan=context.FarmingPlan;
        if (!RevivalWindow.Party(plan) || plan!.DungeonId!=area || completed ||
            DeepDungeonFloorClassifier.Classify(area,floor)!=DeepDungeonFloorKind.Boss)
        {
            if (_floor!=0) Reset();
            return false;
        }
        long now=Environment.TickCount64;
        bool same=Applies(area,floor);
        // The rotation runs before and after the host. Share its observation
        // with the boss controller; local combat may override it immediately.
        if (same && now-_lastSample<80 && !inCombat &&
            !(Holding && Service.LocalPlayer is { } pc && CombatTargetingHelpers.IsFighting(pc))) return Holding;
        if (same && Fighting && inCombat) { _lastCombat=now; return false; }
        bool before=Holding, weak=ObservedWeak;
        var reading=inCombat ? new PartyBossReading(true,true,false,0) : Read(plan);
        bool result=Decide(area,floor,now,reading);
        if (!same || before!=Holding || weak!=ObservedWeak)
            context.RecordDiagnostic?.Invoke("party-boss-weakness",new {area,floor,reading.Complete,
                fighting=Fighting,weak=ObservedWeak,remaining=Seconds,waiting=result});
        return result;
    }

    private static PartyBossReading Read(FarmingPlan plan)
    {
        var player=Service.LocalPlayer;
        if (player==null) return default;
        bool weak=RevivalWindow.ReadWeakness(player,out int seconds)!=0;
        bool fighting=CombatTargetingHelpers.IsFighting(player);
        var party=Service.PartyList;
        int n=party.Length;
        bool complete=n is >=2 and <=4 && (!plan.IsTeam || plan.MemberCount<=0 || n==plan.MemberCount+1);
        bool found=false;
        for (int i=0;i<n && i<4;i++)
        {
            var member=party[i];
            if (member==null || member.EntityId==0) { complete=false; continue; }
            if (member.EntityId==player.EntityId) { found=true; continue; }
            if (member.GameObject is not IPlayerCharacter who || who.EntityId!=member.EntityId)
            {
                // Off-screen actors may still have a populated party status
                // list. An empty row during loading is not a confirmed clear.
                bool statuses=false;
                foreach (var status in member.Statuses)
                {
                    if (status.StatusId==0) continue;
                    statuses=true;
                    if (!RevivalWindow.Weakness(status.StatusId)) continue;
                    weak=true;
                    seconds=Math.Max(seconds,RevivalWindow.DisplaySeconds(status.RemainingTime));
                }
                complete&=statuses && member.CurrentHP>0 && member.MaxHP>0 &&
                    member.Territory.RowId==Service.ClientState.TerritoryType;
                continue;
            }
            if (who.IsDead || who.CurrentHp==0) { complete=false; continue; }
            fighting|=CombatTargetingHelpers.IsFighting(who);
            weak|=RevivalWindow.ReadWeakness(who,out int remaining)!=0;
            seconds=Math.Max(seconds,remaining);
        }
        return new(complete && found,fighting,weak,seconds);
    }

    internal string Status => !ObservedWeak
        ? L10n.Text("正在确认队伍状态，暂缓开怪。","Checking party status before the pull.")
        : Seconds>0
            ? string.Format(L10n.Text("等待队伍衰弱消失 · 最长剩余 {0} 秒","Waiting for party Weakness · {0}s left"),Seconds)
            : L10n.Text("正在确认队伍衰弱已消失。","Confirming the party has recovered.");
}
