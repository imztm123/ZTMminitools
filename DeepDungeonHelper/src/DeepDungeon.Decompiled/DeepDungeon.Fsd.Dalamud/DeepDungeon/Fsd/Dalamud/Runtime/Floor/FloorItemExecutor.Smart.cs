#nullable enable
using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Actions;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal enum ItemReason { Sent, Reserve, Conditions, ClosedGroup, NoThreat, NoStock, Passage, Blocked, ReArm, NoConfirmation }
internal sealed record ItemDecision(uint Dungeon,int Floor,int Slot,int Stock,int Keep,ItemReason Reason,
    int Priority,int Nearby,int SecondsLeft,int BudgetSeconds,long ReadyAt,string Detail,ItemTrigger? Trigger,int Group);

internal sealed partial class FloorItemExecutor
{
    internal bool Smart => _ctx?.Configuration?.Strategies?.Smart == true && _ctx.FarmingPlan != null;
    private int _secondsLeft, _hp = 100;
    private bool _medicineReady = true, _partyThreat, _timerUnavailable;
    private long _sampleAfter;
    private RunVitals Vitals => new(_secondsLeft,_secondsLeft>0 ? Policy.BudgetSeconds : 0,_hp,_medicineReady);
    private readonly Dictionary<(int,ItemReason),long> _logged = new();
    private readonly Dictionary<(ulong chest,uint slot),int> _reliefAttempts = new();
    private long _discoveryWait;
    private bool _checkRevive;
    private long _lastActiveRaising, _reviveWindow;
    private const int ClearMask = (1<<17)|(1<<18)|(1<<19)|(1<<20);
    internal bool ClearedHoH => (_customUsed & (ClearMask | (1<<15))) != 0;
    private bool UsedIncense => (_customUsed & ((1<<17)|(1<<18))) != 0;

    internal SmartItemPolicy Policy => new(_ctx.Duty.DungeonId,_ctx.Duty.Floor,
        _ctx.FarmingPlan?.Mode ?? FarmingMode.DeepProgression,_ctx.Duty.FloorEffects,
        CurrentThreat,_secondsLeft,_hp,_medicineReady,_partyThreat);

    private bool ThreatensParty(IBattleChara mob)
    {
        if (!_ctx.Configuration.SmartProtectPartyFromRanged || _ctx.FarmingPlan?.FixedParty.Enabled != true ||
            !CombatTargetingHelpers.IsFighting(mob) || mob.TargetObjectId == 0) return false;
        var party=Service.PartyList;
        for (int i=0;i<party.Length;i++)
            if (party[i] is { } member && member.EntityId==mob.TargetObjectId && member.CurrentHP>0) return true;
        return false;
    }

    private bool ReadyPotion()
    {
        var config = _ctx.Configuration;
        if (config.AutoUseRecoveryPotion && DeepDungeonHelper.TryGetRecoveryPotionForCurrentDungeon(out var entry,out _) &&
            DeepDungeonLootTracker.TryGetItemCount(entry,out var count,out _) && count>0 && FsdItemExecutor.IsItemReady(entry)) return true;
        if (!config.AutoUseGenericRecoveryPotion) return false;
        var id = GenericRecoveryPotionCatalog.NormalizeGenericRecoveryPotionItemId(config.GenericRecoveryPotionItemId);
        return DeepDungeonLootTracker.TryGetItemCount(id,true,out var hq,out _) && hq>0 && FsdItemExecutor.IsItemReady(id,true)
            || DeepDungeonLootTracker.TryGetItemCount(id,false,out var nq,out _) && nq>0 && FsdItemExecutor.IsItemReady(id);
    }

    internal unsafe void SampleItems(InstanceContentDeepDungeon* dd)
    {
        if (dd == null || _disposed || _ctx.Duty.IsTransitioning || dd->Floor != _ctx.Duty.Floor ||
            dd->DeepDungeonId != _ctx.Duty.DungeonId || IsFixedPartyMember()) return;
        long now=Environment.TickCount64;
        if (_checkRevive && now>_reviveWindow) _checkRevive=false;
        if (dd->Items[14].IsActive) _lastActiveRaising=now;
        if (_checkRevive && Session.Pending==null && !dd->Items[14].IsActive)
        {
            _checkRevive=false;
            _customUsed &= ~(1<<14);
            Explain(14,dd->Items[14].Count,0,ItemReason.ReArm,null,"raising-consumed");
        }
        if (!_ctx.Duty.IsBossFloor) SampleRangedThreats();
        if (now<_sampleAfter) return;
        _sampleAfter=now+500;
        if (!Smart && !_ctx.Configuration.Strategies.Rules.Exists(static r => r.Situation != RunGate.None))
        {
            _secondsLeft=0;
            _hp=100;
            _medicineReady=true;
            return;
        }
        if (Service.LocalPlayer is not {IsDead:false} pc) return;
        _hp=pc.MaxHp>0 ? (int)Math.Ceiling(100.0*pc.CurrentHp/pc.MaxHp) : 100;
        _medicineReady=_hp>45 || (_ctx.Duty.FloorEffects.Ban!=1 && ReadyPotion());
        _secondsLeft=0;
        if (_timerUnavailable) return;
        try
        {
            if (dd->HasTimer())
            {
                int seconds=dd->GetTimeRemaining((int)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                if (seconds is >0 and <=86400) _secondsLeft=seconds;
            }
        }
        catch (Exception e)
        {
            _timerUnavailable=true;
            RecordReplayEvent("item-clock-unavailable",new {floor=dd->Floor,error=e.GetType().Name});
        }
    }

    internal bool JustHadRaising(long now) => _lastActiveRaising != 0 && now-_lastActiveRaising is >=0 and <=1000;
    internal void ObserveRevival(bool hadRaising)
    {
        _lastActiveRaising=0;
        _checkRevive=hadRaising;
        _reviveWindow=Environment.TickCount64+4000;
    }
    internal bool HasSpentOnChest(ulong chest,uint slot) => _reliefAttempts.ContainsKey((chest,slot));
    internal bool MayRetryChest(ulong chest,uint slot) => !_reliefAttempts.TryGetValue((chest,slot),out int n) || n<2;
    internal void RecordChestSpend(ulong chest,uint slot) =>
        _reliefAttempts[(chest,slot)]=_reliefAttempts.GetValueOrDefault((chest,slot))+1;

    internal bool WaitForDiscoveryCleanse(bool possible,long now)
    {
        if (!possible) return false;
        if (_discoveryWait==0) _discoveryWait=now+12000;
        return now<_discoveryWait;
    }

    internal static bool HoardAlreadyKnown(FloorKnowledge? floor, bool sight = false) => floor != null &&
        ((!sight && (floor.HasCurrentFloorIntuitionUse || floor.ChatSaysHoard)) ||
         floor.HoardAcquired || floor.HasPendingHoardChest || floor.HoardChestRetry.HasResolvedOrExhausted ||
         floor.ChatSaysNoHoard || floor.InheritedNoHoardInferred || floor.ExactHoardPosition.HasValue ||
         floor.ObservedBandedPositions.Count>0);

    private void Explain(int slot,int stock,int keep,ItemReason reason,ItemRule? rule,string detail)
    {
        if (_ctx?.Duty == null || _ctx.FarmingPlan == null) return;
        var now=Environment.TickCount64;
        var key=(slot,reason);
        if (reason != ItemReason.Sent && _logged.TryGetValue(key,out long next) && next>now) return;
        _logged[key]=now+15000;
        var policy=Policy;
        long ready=now+Math.Max(0,(long)(Session.NextUseAtUtc-DateTime.UtcNow).TotalMilliseconds);
        var decision=new ItemDecision(policy.Dungeon,policy.Floor,slot,stock,keep,reason,rule?.Priority ?? 0,
            policy.Threat.NearbyCount,policy.SecondsLeft,policy.BudgetSeconds,ready,detail,rule?.Trigger,rule?.UseGroup ?? 0);
        // Immutable copies keep the UI independent of the framework tick.
        var previous = _ctx.RecentItemDecisions ?? Array.Empty<ItemDecision>();
        var recent = new ItemDecision[Math.Min(8, previous.Length + 1)];
        recent[0] = decision;
        Array.Copy(previous, 0, recent, 1, recent.Length - 1);
        _ctx.RecentItemDecisions = recent;
        string explanation = FsdEngine.ItemDecisionLine(decision,policy,_ctx.FarmingPlan,Smart,rule,ready-now);
        RecordReplayEvent("item-decision",new { explanation,decision.Dungeon,decision.Floor,slot,stock,keep,
            reason=reason.ToString(),detail,smart=Smart,mode=policy.Mode.ToString(),rule,
            policy.Effects,policy.HpPercent, recoveryReady=(Smart || rule?.Situation==RunGate.Critical) && policy.HpPercent<=45 ? (bool?)policy.RecoveryReady : null,
            policy.Threat,policy.PartyThreat,
            policy.SecondsLeft,policy.BudgetSeconds,policy.TimeTight,cooldownMs=ready-now });
    }

    private unsafe int SmartReserve(InstanceContentDeepDungeon* dd,int slot)
    {
        if (!Smart) return 0;
        var p=Policy;
        if (slot==101 && p.Climb && p.Dungeon==4 && CapacityWindow(dd,100) &&
            ClimbCapacity.MixedIncense(CountStock(dd,101),CountStock(dd,102),CountStock(dd,103))) return 0;
        if (slot==102 && p.Dungeon==4) return p.JumpReserve(CountStock(dd,10));
        if (slot>100) return p.StoneKeep((byte)(slot-100),CountStock(dd,slot),CountStock(dd,100),CountStock(dd,103));
        if (slot==14) return ClimbCapacity.RaisingKeep(p.Reserve(slot),p.Dungeon,p.Floor,
            _ctx.Duty.PassageOpen || DeepDungeonHelper.IsPassageOpen(dd),CountStock(dd,14));
        if (slot!=10) return p.Reserve(slot);
        int total=p.Dungeon==2 && ClearedHoH ? 0 : CountStock(dd,100);
        int spendable=p.Dungeon switch
        {
            3 => Math.Max(0,total-p.CompanionReserve),
            4 => p.JumpAfterCleanse ? CountStock(dd,102) : 0,
            _ => total
        };
        int keep=p.SerenityReserve(total,spendable);
        if (keep==3 && p.Climb && CapacityWindow(dd,10) && ClimbCapacity.SevereDebuffs(p)) return 2;
        return keep;
    }

    private unsafe bool SmartPomanderAllowed(InstanceContentDeepDungeon* dd,uint slot,int count)
    {
        if (!Smart) return true;
        var p=Policy;
        if (slot==10 && (DutyState.ReadFloorEffects(dd)!=p.Effects ||
            UsedIncense && p.Dungeon==4 && !p.Urgent)) return false;
        if (slot==15 && p.Dungeon==2 && (ClearedHoH || _ctx.Duty.PassageOpen || DeepDungeonHelper.IsPassageOpen(dd))) return false;
        int keep=SmartReserve(dd,(int)slot);
        if (count>keep) return true;
        Explain((int)slot,count,keep,keep==3 && slot==10 ? ItemReason.NoThreat : ItemReason.Reserve,null,"smart");
        return false;
    }

    private unsafe bool SmartStoneAllowed(InstanceContentDeepDungeon* dd,byte id,int count)
    {
        if (!Smart) return true;
        var p=Policy;
        if (p.Climb && p.Dungeon==3 && !p.Boss && (_customUsed & ClearMask)!=0) return false;
        if (p.Dungeon==4 && id!=3 && (UsedIncense || _ctx.Duty.PassageOpen || DeepDungeonHelper.IsPassageOpen(dd))) return false;
        if (p.Dungeon==2 && (ClearedHoH || _ctx.Knowledge?.Floor?.WasStoneUseConfirmed(id)==true)) return false;
        int keep=SmartReserve(dd,100+id);
        if (count>keep) return true;
        Explain(100+id,count,keep,ItemReason.Reserve,null,"smart");
        return false;
    }

    internal unsafe bool CanCleanse(InstanceContentDeepDungeon* dd)
    {
        const uint slot=10;
        if (dd==null || dd->Items.Length<=10) return false;
        if (dd->Items[10].Count==0 || !dd->Items[10].IsUsable ||
            DeepDungeonHelper.IsPassageOpen(dd) || _ctx.Duty.PassageOpen)
        {
            if (dd->DeepDungeonBanId==1)
                Explain(10,dd->Items[10].Count,0,dd->Items[10].Count==0 ? ItemReason.NoStock :
                    !dd->Items[10].IsUsable ? ItemReason.Blocked : ItemReason.Passage,null,"item penalty");
            return false;
        }
        if (IsPomanderBlockedForFloor(slot) || (!Smart && !AllowedByRule(slot)) ||
            !SmartPomanderAllowed(dd,slot,dd->Items[10].Count)) return false;
        var plan=_ctx.FarmingPlan;
        return CanDispatchPomander(slot,dd,plan?.Mode,FloorItemUsePurpose.Automatic,_ctx.Duty.IsBossFloor,
            plan?.FixedParty ?? FixedPartyOptions.Disabled,Environment.TickCount64,EnemyChaseHelper.CountAggroedHostiles);
    }

    internal unsafe bool TrySmartJump(InstanceContentDeepDungeon* dd,FloorSurveyController? survey)
    {
        if (!Smart || survey==null || !Policy.Jump || UsedIncense || CountStock(dd,102)<1) return false;
        if (MonitoringRanged && Environment.TickCount64>=_nextScan-350) SampleRangedThreats(refresh:true);
        if (!Policy.Jump || DutyState.ReadFloorEffects(dd)!=_ctx.Duty.FloorEffects ||
            !TryConfiguredStone(dd,2,survey)) return false;
        _waitForPassageUntil=Environment.TickCount64+2000;
        return true;
    }

    internal unsafe bool TrySmartPom(InstanceContentDeepDungeon* dd,int slot,string why)
    {
        if (!Smart || dd==null || slot<0 || slot>=dd->Items.Length) return false;
        var item=dd->Items[slot];
        if (!item.IsUsable || item.Count==0 || item.IsActive) return false;
        uint buff=slot switch { 2=>687,3=>1100,11 when dd->DeepDungeonId==4=>4718,_=>0 };
        if (buff!=0 && FloorExplorationController.HasLocalPlayerStatus(buff)) return false;
        return TryUsePomander((uint)slot,dd,why);
    }

    internal unsafe bool TrySmartBossStone(InstanceContentDeepDungeon* dd, bool combat)
    {
        if (!Smart || dd->DeepDungeonId!=2 || dd->Floor!=90 || !Policy.Climb || !combat || ClearedHoH ||
            !DeepDungeonFloorItemUsePolicy.CanUseStones(2,dd->DeepDungeonBanId)) return false;
        var id=SmartItemPolicy.Magicite(dd->Magicite,false,true,IsStoneUnavailable);
        return id!=0 && TryConfiguredStone(dd,id,null);
    }

    internal unsafe bool WaitingForOdin(InstanceContentDeepDungeon* dd) =>
        Smart && dd->DeepDungeonId==2 && dd->Floor==90 && Policy.Climb &&
        DeepDungeonFloorItemUsePolicy.CanUseStones(2,dd->DeepDungeonBanId) &&
        !IsStoneUnavailable(4) && CountStock(dd,104)>0;

    internal unsafe byte SmartCompanion(InstanceContentDeepDungeon* dd,bool boss)
    {
        if (!Smart || !Policy.Climb || dd->DeepDungeonId!=3 || dd->DeepDungeonBanId==6) return 0;
        ReadOnlySpan<byte> order = boss && dd->Floor==99 ? [3,1,2] : [2,3,1];
        foreach (var id in order)
        {
            int stock=CountStock(dd,100+id);
            if (stock>0 && SmartStoneAllowed(dd,id,stock) && !IsStoneUnavailable(id)) return id;
        }
        return 0;
    }

    internal unsafe void TryRecovery(InstanceContentDeepDungeon* dd, FloorSurveyController survey)
    {
        if (dd==null || IsFixedPartyMember() || _ctx.Duty.IsBossFloor || Session.Pending!=null) return;
        // The ordinary dispatch path validates stock, reserves, mutual exclusion,
        // role, status flags and the existing use/confirmation cooldown.
        if (Smart)
        {
            if (Policy.Effects.Ban==1)
            {
                if (!_ctx.Duty.PassageOpen && CanCleanse(dd)) TrySmartPom(dd,10,"smart item penalty");
                return;
            }
            if (FloorExplorationController.HasLocalPlayerStatus(1087) && TrySmartPom(dd,7,"smart purity")) return;
            if (Policy.Climb || Policy.Urgent) TrySmartPom(dd,14,"smart raising");
            return;
        }
        if (TryConfigured(dd,survey:survey,emergencyOnly:true)) return;
        if (dd->DeepDungeonBanId==1) return;
        if (FloorExplorationController.HasLocalPlayerStatus(1087) && TryUsePomander(7,dd,"revival purity")) return;
        if (_ctx.FarmingPlan?.Mode==FarmingMode.DeepProgression)
            TryUsePomander(14,dd,"auto raising");
    }

    internal unsafe bool TrySmartNormal(InstanceContentDeepDungeon* dd,FloorSurveyController survey,bool emergencyOnly)
    {
        if (!Smart || _ctx.FarmingPlan!.ReusesSave || IsFixedPartyMember() || !CanAttemptPomanderUse() ||
            _ctx.Duty.IsBossFloor || _ctx.Duty.IsTransitioning || dd->Floor!=_ctx.Duty.Floor) return false;
        var p=Policy;
        bool combat=Service.Condition[ConditionFlag.InCombat];
        bool closed=!_ctx.Duty.PassageOpen && !DeepDungeonHelper.IsPassageOpen(dd);
        int aggro=combat ? EnemyChaseHelper.CountAggroedHostiles() : 0;
        if (_phase==FloorPhase.FloorSetup && p.Dungeon==3 && aggro>=3 &&
            TryUsePomander(12,dd,"EO storms (3+ aggroed mobs)",FloorItemUsePurpose.EurekaOrthosStormsEmergency)) return true;
        if (closed && (!emergencyOnly || p.Urgent || aggro>=3) && p.Dungeon==2 && !ClearedHoH && (p.Climb || p.Mode==FarmingMode.SpeedLeveling))
        {
            if (p.Effects.Ban==5 && p.Tier==3 && CanCleanse(dd) && TrySmartPom(dd,10,"smart magicite seal")) return true;
            if (p.ClearHoH(CountStock(dd,100),aggro) ||
                !emergencyOnly && p.Climb && p.Effects.Ban!=5 && CapacityWindow(dd,100))
            {
                byte id=SmartItemPolicy.Magicite(dd->Magicite,p.Climb && p.Floor<90,false,IsStoneUnavailable);
                if (id!=0 && TryConfiguredStone(dd,id,null)) return true;
            }
            if ((p.Petrify(aggro) || !emergencyOnly && p.Climb && CapacityWindow(dd,15)) &&
                TrySmartPom(dd,15,"smart petrification")) return true;
        }
        if (closed && p.Dungeon==4 && TrySmartJump(dd,survey)) return true;
        if (closed && p.Effects.Ban==1 && CanCleanse(dd) && TrySmartPom(dd,10,"smart item penalty")) return true;
        if (FloorExplorationController.HasLocalPlayerStatus(1087) && TrySmartPom(dd,7,"smart purity")) return true;
        if (p.Dungeon==4 && closed && p.Poisonfruit(aggro) && (aggro>=3 || p.Urgent) &&
            TryConfiguredStone(dd,1,survey)) return true;
        if (p.Urgent && combat && TrySmartPom(dd,3,"smart low hp")) return true;
        if ((p.Climb || p.Urgent) && TrySmartPom(dd,14,"smart raising")) return true;
        if (closed && (p.Climb || p.Urgent) && (p.Dangerous || p.Effects.Ban>=5 || p.Effects.Status==1) &&
            CanCleanse(dd) && TrySmartPom(dd,10,"smart floor hazard")) return true;
        if (emergencyOnly) return false;
        if (p.Dungeon==4 && closed && p.Poisonfruit(aggro) && TryConfiguredStone(dd,1,survey)) return true;
        if (p.Climb && closed)
        {
            if (p.Dungeon==3 && (p.Floor==98 || CapacityWindow(dd,11)) &&
                TrySmartPom(dd,11,"smart lethargy")) return true;
            if (p.Dungeon==2 && CapacityWindow(dd,11) && TrySmartPom(dd,11,"full capacity"))return true;
            if ((p.CanSummonOnMobFloor(combat) || p.Dungeon==3 && CapacityWindow(dd,100)) &&
                (_customUsed & ClearMask)==0)
            {
                byte id=SmartCompanion(dd,false);
                if (id!=0 && TryConfiguredStone(dd,id,null)) return true;
            }
            if (p.Dungeon==4 && (p.TimeTight || combat || CapacityWindow(dd,11)) && TrySmartPom(dd,11,"smart haste")) return true;
            if (p.Dungeon==4 && TryFullIncense(dd,survey)) return true;
            if (combat && p.AtRisk && TrySmartPom(dd,3,"smart steel")) return true;
            if ((combat || p.TimeTight) && TrySmartPom(dd,2,"smart strength")) return true;
            if (CapacityWindow(dd,3) && TrySmartPom(dd,3,"full capacity"))return true;
            if (CapacityWindow(dd,2) && TrySmartPom(dd,2,"full capacity"))return true;
        }
        return false;
    }

    // Use the same order at a silver chest as in the rule editor when the
    // player explicitly set capacity priorities. Zero leaves the old order intact.
    internal unsafe byte PreferredFullMagicite(InstanceContentDeepDungeon* dd)
    {
        if (Smart || dd == null || dd->DeepDungeonId != 2 || !CapacityWindow(dd,100)) return 0;
        byte selected = 0;
        int best = 0;
        foreach (byte id in dd->Magicite)
        {
            if (id is <1 or >4 || Rule((uint)(100+id)) is not { Trigger: ItemTrigger.AtCapacity } candidate ||
                candidate.Priority <= best || IsStoneUnavailable(id)) continue;
            selected = id;
            best = candidate.Priority;
        }
        return selected;
    }

    private bool CapacitySpent(int slot) => slot==100 ? (_customUsed & ClearMask)!=0 :
        (_customUsed & (1 << (slot < 16 ? slot : 16+slot-StrategyBook.StoneBase))) != 0;

    private unsafe bool CapacityWindow(InstanceContentDeepDungeon* dd,int slot)
    {
        if (dd==null || _ctx?.Duty==null || _ctx.Duty.IsTransitioning || _ctx.Duty.StateReadFailed ||
            _ctx.Duty.IsBossFloor || dd->DeepDungeonId!=_ctx.Duty.DungeonId || dd->Floor!=_ctx.Duty.Floor ||
            _ctx.Duty.PassageOpen || DeepDungeonHelper.IsPassageOpen(dd))return false;
        bool stone=slot>=StrategyBook.StoneBase;
        return ClimbCapacity.Eligible(dd->DeepDungeonId,dd->Floor,false,CountStock(dd,stone ? 100 : slot)) &&
            ClimbCapacity.Fresh(dd->DeepDungeonId,slot,!stone && dd->Items[slot].IsActive,
                CapacitySpent(slot),ClearedHoH,UsedIncense);
    }

    internal bool IsCapacityRule(uint slot) => Rule(slot)?.Trigger == ItemTrigger.AtCapacity;

    internal unsafe bool FullGoldAllowed(InstanceContentDeepDungeon* dd,uint slot)
    {
        if(dd==null || slot>=dd->Items.Length || !CapacityWindow(dd,(int)slot))return false;
        return ClimbCapacity.FullGold(dd->DeepDungeonId,dd->Floor,slot,dd->Items[(int)slot].Count,
            _ctx.Duty.PassageOpen,dd->Items[(int)slot].IsActive,CapacitySpent((int)slot),ClearedHoH,
            Smart && Policy.Climb,IsCapacityRule(slot));
    }

    // Non-serenity incenses have their own safety and confirmation protocol.
    // Always dispatch them through the normal survey checks, even at capacity.
    internal unsafe bool TryFullIncense(InstanceContentDeepDungeon* dd, FloorSurveyController survey)
    {
        if (dd==null || dd->DeepDungeonId!=4 || _ctx.FarmingPlan?.Mode!=FarmingMode.DeepProgression ||
            !CapacityWindow(dd,100) || !DeepDungeonFloorItemUsePolicy.CanUseStones(4,dd->DeepDungeonBanId))return false;
        ReadOnlySpan<byte> candidates=[3,1,2];
        foreach(byte id in candidates)
        {
            if(!Smart && Rule((uint)(100+id))?.Trigger!=ItemTrigger.AtCapacity)continue;
            if (TryConfiguredStone(dd,id,survey))return true;
        }
        return false;
    }


    // An opt-in event, independent of the normal once-per-floor quota. It
    // cannot be reached from TryCustom, TrySmartPom or a pending combat buff.
    internal unsafe bool? GoldRefreshAllowed(InstanceContentDeepDungeon* dd,uint slot,bool dispatch,
        out ItemRule? chosen)
    {
        chosen=null;
        if (dd==null || !StrategyBook.GoldBuff(dd->DeepDungeonId,(int)slot)) return null;
        if (_disposed || _ctx?.FarmingPlan is not { } plan || _ctx.Duty is not { } duty ||
            duty.IsTransitioning || duty.StateReadFailed || duty.DungeonId!=dd->DeepDungeonId ||
            plan.DungeonId!=duty.DungeonId || duty.Floor!=dd->Floor || duty.IsBossFloor ||
            slot>=dd->Items.Length) return false;
        if (!Smart)
        {
            var book=_ctx.Configuration.Strategies;
            int mode=StrategyBook.ModeKey(plan.Mode,plan.FixedParty.Enabled,plan.SummitRush);
            if (dispatch && MonitoringRanged) SampleRangedThreats(refresh:true);
            chosen=book.GoldRule(duty.DungeonId,mode,duty.Floor,slot,
                duty.PassageOpen || DeepDungeonHelper.IsPassageOpen(dd),_usedGroups,
                _readInventory ??= ReadPhysicalStock,Vitals,CurrentThreat);
            if (chosen==null) return null;
            if (ReferenceEquals(chosen,StrategyBook.Blocked)) return false;
        }
        var item=dd->Items[(int)slot];
        return ClimbCapacity.CanRefresh(dd->DeepDungeonId,dd->Floor,slot,plan.Mode,plan.FixedParty,
                item.Count,item.IsUsable,dd->DeepDungeonBanId,Smart ? Policy.Reserve((int)slot) : chosen!.Reserve) &&
            !IsPomanderBlockedForFloor(slot) && CanUsePomanderOnFloor(slot,dd,plan.Mode);
    }

    internal unsafe bool RefreshFromGold(InstanceContentDeepDungeon* dd,uint slot,uint entity)
    {
        if (entity==0 || HasSpentOnChest(entity,slot) || Session.DispatchedThisUpdate ||
            !CanAttemptPomanderUse() || Service.Condition[ConditionFlag.InCombat] ||
            GoldRefreshAllowed(dd,slot,true,out var chosen)!=true || !_pomanderManager.IsUsable(slot))
            return false;
        uint status=slot switch {2=>687,3=>1100,_=>4718};
        bool active=dd->Items[(int)slot].IsActive || FloorExplorationController.HasLocalPlayerStatus(status);
        string reason=active ? "gold overcap refresh" : "gold overcap buff";
        if (!DispatchPomander(slot,dd,reason,FloorItemUsePurpose.GoldChestOvercap,3,chosen))return false;
        RecordReplayEvent("gold-buff-overflow",new {floor=dd->Floor,dungeon=dd->DeepDungeonId,
            entity,slot,active,smart=Smart,passageOpen=_ctx.Duty.PassageOpen,group=chosen?.UseGroup ?? 0});
        return true;
    }

}
