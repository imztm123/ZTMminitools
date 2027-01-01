#nullable enable
using System;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Encounter;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed partial class FloorItemExecutor
{
    private RangedObservation _observation;
    private long _nextScan, _nextAttempt, _waitForPassageUntil;
    private uint _pullNameId;
    private bool _pull;
    private readonly SerenityWait _serenityWait=new();
    internal bool MonitoringRanged { get; private set; }

    private RangedThreat CurrentThreat => MonitoringRanged
        ? _observation.Snapshot(CombatPositionNavigation.CurrentYOffset < -0.0001f,_pull) : default;

    private object? ThreatLog(uint slot,ItemRule? chosen=null)
    {
        if (!MonitoringRanged || (chosen ?? Rule(slot))?.Threat is not { } filter) return null;
        return new { condition=filter.Kind.ToString(), filter.UndergroundOnly, seen=_observation.SeenId,
            nearby=_observation.NearId, nearbyCount=CurrentThreat.NearbyCount, engaged=_observation.EngagedId, pull=_pullNameId,
            offset=CombatPositionNavigation.CurrentYOffset };
    }

    private bool StillMatchesThreat(uint slot)
    {
        if (!MonitoringRanged) return true;
        var selected=Rule(slot);
        if (selected?.Threat == null) return !ReferenceEquals(selected,StrategyBook.Blocked);
        // No cached "nearby" or enmity observation can spend an item after
        // a kill. The final pre-pull target is already checked this frame.
        if (!_pull || selected.Threat.Kind is not (ThreatKind.BeforePull or ThreatKind.Unavoidable))
            SampleRangedThreats(refresh:true);
        return ReferenceEquals(selected,Rule(slot));
    }

    internal void SampleRangedThreats(bool refresh=false)
    {
        long now=Environment.TickCount64;
        if (!refresh && now < _nextScan) return;
        _nextScan=now+500;
        var duty=_ctx.Duty;
        var plan=_ctx.FarmingPlan;
        MonitoringRanged=false;
        var previous=_observation;
        _observation=default;
        if (_disposed || duty.IsTransitioning || duty.IsBossFloor || plan == null ||
            !FixedPartyItemPolicy.AllowsAutomaticFloorItems(plan.FixedParty) ||
            _ctx.Configuration.Strategies is not { } book || Service.LocalPlayer is not {IsDead:false} player) return;
        _partyThreat=false;
        int mode=StrategyBook.ModeKey(plan.Mode,plan.FixedParty.Enabled,plan.SummitRush);
        if (book.Smart) MonitoringRanged=!plan.ReusesSave;
        else foreach(var r in book.Rules)
        {
            if (r.Threat == null || r.Priority==0 || (r.Dungeon!=0 && r.Dungeon!=duty.DungeonId) ||
                !StrategyBook.MatchesMode(r.Mode,mode) || duty.Floor<r.First || duty.Floor>r.Last) continue;
            MonitoringRanged=true;
            break;
        }
        if (!MonitoringRanged) return;
        try
        {
            _observation=RangedObservation.Scan(duty.DungeonId,player.Position,player.GameObjectId,
                Service.GameObjects,ObserveEnemy);
        }
        catch (Exception error)
        {
            _nextScan=now+2000;
            RecordReplayEvent("ranged-threat-unavailable",new {floor=duty.Floor, error=error.GetType().Name});
            return;
        }
        bool ObserveEnemy(IBattleChara mob, ulong me)
        {
            bool mine=RangedObservation.AttackingPlayer(mob,me);
            if (book.Smart && !mine && !_partyThreat) _partyThreat=ThreatensParty(mob);
            return mine;
        }
        if (_observation!=previous)
            RecordReplayEvent("ranged-threat",new {dungeon=duty.DungeonId,floor=duty.Floor,
                seen=_observation.SeenId,nearby=_observation.NearId,nearbyCount=CurrentThreat.NearbyCount,engaged=_observation.EngagedId,
                offset=CombatPositionNavigation.CurrentYOffset});
    }

    // Run on the framework thread just before CombatAssist publishes a new target.
    // The pull flag exists for this call only. It cannot outlive a cancelled pull.
    internal unsafe bool BeforeCombat(IBattleChara? target,IPlayerCharacter player,float range,
        bool combat,bool holdFire,FloorSurveyController? survey)
    {
        const uint slot=FloorInitPlanner.SerenityPomanderSlotIndex;
        var duty=_ctx.Duty;
        if (!MonitoringRanged || _disposed || duty.IsTransitioning || duty.PassageOpen || duty.IsBossFloor ||
            _ctx.FarmingPlan is not { } plan ||
            !FixedPartyItemPolicy.AllowsAutomaticFloorItems(plan.FixedParty) || MechanicExecutionState.ActionsBlocked) return false;

        // A confirmed Mazeroot can precede the native passage update. Suppress
        // only fresh pulls during that handoff, never an already engaged fight.
        if (!combat && duty.DungeonId == 4 && Environment.TickCount64 < _waitForPassageUntil)
            return true;
        bool pull=false;
        if (target != null && RangedObservation.Live(duty.DungeonId,target))
        {
            bool engaged=RangedObservation.AttackingPlayer(target,player.GameObjectId);
            pull=RangedObservation.WillPull(target,player.Position,range,combat,holdFire);
            _observation=_observation.Add(target.NameId,player.Position,target.Position,engaged);
        }
        if (!pull && _observation.EngagedId==0)
            return _serenityWait.Update(Environment.TickCount64,false,false);
        EventFramework* framework=EventFramework.Instance();
        if (framework==null) return false;
        var dd=framework->GetInstanceContentDeepDungeon();
        if (dd==null || dd->Floor!=duty.Floor || dd->DeepDungeonId!=duty.DungeonId ||
            DeepDungeonHelper.IsPassageOpen(dd) || DutyState.ReadFloorEffects(dd)!=duty.FloorEffects) return false;
        long now=Environment.TickCount64;
        _pull=pull;
        _pullNameId=pull ? target!.NameId : 0;
        try
        {
            var rule=Rule(slot,combat);
            // The pre-pull path normally dispatches Serenity directly. Give a higher
            // priority crowded-floor Mazeroot rule the same chance as floor setup.
            if (dd->DeepDungeonId == 4 && survey != null && now >= _nextAttempt &&
                !Session.DispatchedThisUpdate && Session.Pending == null && _ctx.ChestInteraction?.InteractionAttemptedThisFrame != true &&
                (Smart ? TrySmartJump(dd,survey) :
                    Rule(StrategyBook.StoneBase + 2,combat) is { Threat.MinimumNearby: >= 2 } jump &&
                    jump.Priority > (rule?.Priority ?? 0) && TryConfiguredStone(dd,2,survey)))
            {
                _nextAttempt = now + 200;
                return !combat;
            }
            bool sealedFloor=dd->DeepDungeonBanId==DeepDungeonFloorItemUsePolicy.PomanderUseProhibitedBanId;
            bool pending=Session.Pending?.Key == new FloorItemUseKey(FloorItemUseKind.Pomander,slot);
            bool eligible=sealedFloor && (Smart || rule?.Threat!=null && ItemRule.IsFloorEffect(rule.Trigger) &&
                rule.MatchesEffects(duty.FloorEffects)) && (_customUsed & (1 << (int)slot))==0;
            bool canSpend=eligible && !pending && CanCleanse(dd);
            bool wasHolding=_serenityWait.Holding;
            bool wait=_serenityWait.Update(now,eligible,canSpend || pending);
            if (wait != wasHolding)
                RecordReplayEvent("serenity-threat-wait",new {floor=duty.Floor,wait,pull,
                    target=target?.NameId,engaged=_observation.EngagedId,stock=dd->Items[(int)slot].Count,
                    reserve=rule?.Reserve,pending,canSpend,offset=CombatPositionNavigation.CurrentYOffset});
            if (wait && _ctx.Encounters is EncounterMechanicHost host) host.PauseForSerenity(now);
            if (now>=_nextAttempt && !Session.DispatchedThisUpdate && Session.Pending==null &&
                _ctx.ChestInteraction?.InteractionAttemptedThisFrame != true)
            {
                if (canSpend)
                {
                    _nextAttempt=now+100;
                    TryUsePomander(slot,dd,pull?"ranged pre-pull":"ranged aggro");
                }
                else if (!Smart && pull && !wait)
                {
                    _nextAttempt=now+200;
                    TryConfigured(dd,survey:survey,pullOnly:true);
                }
            }
            return wait;
        }
        finally { _pull=false; _pullNameId=0; }
    }
}
