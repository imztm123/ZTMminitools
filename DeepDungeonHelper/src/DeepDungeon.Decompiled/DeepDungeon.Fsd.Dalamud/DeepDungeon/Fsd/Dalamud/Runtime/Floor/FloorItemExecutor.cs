#nullable enable
#nullable disable warnings
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-24.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed partial class FloorItemExecutor : IDisposable
{
	private readonly RunContext _ctx;

	private readonly PomanderManager _pomanderManager;

	private readonly ChatWatchers? _chatWatchers;

	private readonly Func<FloorPhase> _getPhase;

	private readonly Action<string, bool> _recordNative;

	private readonly Action<string, object> RecordReplayEvent;

	private bool _disposed;

	private FloorPhase _phase => _getPhase();

	public FloorItemUseSession Session { get; } = new FloorItemUseSession();

	public PendingIntuitionState PendingIntuition { get; } = new PendingIntuitionState();

	public FloorItemExecutor(RunContext context, PomanderManager pomanders, ChatWatchers? watchers, Func<FloorPhase> getPhase, Action<string, bool> recordNative, Action<string, object> record)
	{
		_ctx = context;
		_pomanderManager = pomanders;
		_chatWatchers = watchers;
		_getPhase = getPhase;
		_recordNative = recordNative;
		RecordReplayEvent = record;
	}

	private void RecordNativeIntuitionState(string checkpoint, bool force)
	{
		_recordNative(checkpoint, force);
	}

	public void Dispose()
	{
		_disposed = true;
		Session.Cancel();
	}

	public bool CanAttemptPomanderUse()
	{
		return CanAttemptPomanderUse(this);
	}

	public static bool CanAttemptPomanderUse(FloorItemExecutor? executor)
	{
		if (executor?.Session.Pending == null && !Service.Condition[ConditionFlag.Casting])
		{
			IPlayerCharacter? localPlayer = Service.LocalPlayer;
			if ((localPlayer == null || !localPlayer.IsCasting) && PomanderManager.CanDispatchItemRequest() && !Service.Condition[ConditionFlag.BetweenAreas] && !Service.Condition[ConditionFlag.BetweenAreas51])
			{
				DateTime utcNow = DateTime.UtcNow;
				DateTime? dateTime = executor?.Session.NextUseAtUtc;
				if (utcNow < dateTime)
				{
					return false;
				}
				return true;
			}
		}
		return false;
	}

	private int _customUsed;
    private int _usedGroups, _pendingGroup;
    private Func<int,int>? _readInventory;

    private unsafe int ReadPhysicalStock(int slot)
    {
        if (_ctx.Duty.IsTransitioning) return -1;
        var framework = FFXIVClientStructs.FFXIV.Client.Game.Event.EventFramework.Instance();
        if (framework == null) return -1;
        var dd = framework->GetInstanceContentDeepDungeon();
        if (dd == null || dd->Floor != _ctx.Duty.Floor || dd->DeepDungeonId != _ctx.Duty.DungeonId) return -1;
        return CountStock(dd, slot);
    }

    internal static unsafe int CountStock(InstanceContentDeepDungeon* dd, int slot)
    {
        if (dd == null || !StockGate.ValidReference(dd->DeepDungeonId,slot)) return -1;
        if (slot < 16) return slot < dd->Items.Length ? dd->Items[slot].Count : -1;
        int count = 0;
        foreach (byte id in dd->Magicite)
            if (id > 0 && id <= StrategyBook.StoneTypes(dd->DeepDungeonId) &&
                (slot == StrategyBook.StoneBase || slot == StrategyBook.StoneBase + id)) count++;
        return count;
    }

    private ItemRule? Rule(uint slot, bool? combat = null, int? enemies = null, Func<int>? countEnemies = null,
        FloorEffectIds? observedEffects = null)
    {
        var plan = _ctx?.FarmingPlan;
        if (plan == null || _ctx.Configuration?.Strategies is not { Smart: false } book) return null;
        var duty = _ctx.Duty;
        var scope = book.Find(plan.DungeonId, StrategyBook.ModeKey(plan.Mode, plan.FixedParty.Enabled, plan.SummitRush),
            duty.Floor, slot, out bool multiple);
        if (scope == null) return null;
        if (scope.Trigger == ItemTrigger.GoldOverflow) return StrategyBook.Blocked;
        if (!multiple)
        {
            if (scope.GroupUsed(_usedGroups)) return StrategyBook.Blocked;
            return Vitals.Matches(scope.Situation,duty.PassageOpen) && scope.MeetsThreat(duty.IsBossFloor,CurrentThreat) &&
                (!scope.NeedsInventory() || scope.MeetsInventory(_readInventory ??= ReadPhysicalStock)) ? scope : StrategyBook.Blocked;
        }
        // A changed floor effect can change which reserve wins. Wait one update
        // for the fresh snapshot rather than spending against the previous tier.
        if (observedEffects.HasValue && observedEffects.Value != duty.FloorEffects) return StrategyBook.Blocked;
        bool stone = StrategyBook.IsStone((int)slot);
        int bit = stone ? 16 + (int)slot - StrategyBook.StoneBase : (int)slot;
        if ((_customUsed & (1 << bit)) != 0 &&
            !(duty.DungeonId == 3 && slot == EurekaOrthosPolicy.StormsPomanderSlotIndex)) return StrategyBook.Blocked;
        var selected = book.SelectInScope(scope, duty.IsBossFloor, combat ?? (Service.Condition?[ConditionFlag.InCombat] == true),
            plan.Mode == FarmingMode.Hoard, duty.PassageOpen, duty.FloorEffects, enemies,
            countEnemies ?? EnemyChaseHelper.CountAggroedHostiles, CurrentThreat, _readInventory ??= ReadPhysicalStock, Vitals);
        return selected.GroupUsed(_usedGroups) ? StrategyBook.Blocked : selected;
    }

    private bool AllowedByRule(uint slot)
    {
        var rule = Rule(slot);
        if (rule == null)
        {
            if (!Smart) return true;
            if (_ctx.FarmingPlan?.Mode==FarmingMode.Aetherpool && slot is 4 or 5 or 6 or 8 or 14) return false;
            if (slot==14)
            {
                int stock14=_pomanderManager.GetCount(slot);
                int keep=ClimbCapacity.RaisingKeep(Policy.Reserve(14),_ctx.Duty.DungeonId,_ctx.Duty.Floor,_ctx.Duty.PassageOpen,stock14);
                if (stock14>0 && stock14<=keep) Explain(14,stock14,keep,ItemReason.Reserve,null,"raising");
                return stock14>keep;
            }
            return true;
        }
        int stock = _pomanderManager.GetCount(slot);
        if (!rule.AllowsStock(stock))
        {
            if (stock>0) Explain((int)slot,stock,ReferenceEquals(rule,StrategyBook.Blocked) ? 0:rule.Reserve,
                ReferenceEquals(rule,StrategyBook.Blocked) || rule.Priority==0 || rule.Trigger==ItemTrigger.Never
                    ? ItemReason.Conditions : ItemReason.Reserve,rule,"configured");
            return false;
        }
        bool storm = _ctx.Duty.DungeonId == 3 && slot == EurekaOrthosPolicy.StormsPomanderSlotIndex;
        if (!storm && rule.Trigger != ItemTrigger.Default && (_customUsed & (1 << (int)slot)) != 0) return false;
        return rule.Allows(stock, _ctx.Duty.IsBossFloor,
            Service.Condition[ConditionFlag.InCombat], _ctx.FarmingPlan?.Mode == FarmingMode.Hoard,
            rule.NeedsAggro() ? EnemyChaseHelper.CountAggroedHostiles() : 0, _ctx.Duty.PassageOpen, _ctx.Duty.FloorEffects, CurrentThreat,Vitals);
    }

    internal bool StoneRuleAllows(byte id, int stock, bool? combat = null, int? enemies = null)
    {
        var rule = Rule((uint)(StrategyBook.StoneBase + id),combat,enemies);
        if (rule == null) return true;
        if (rule.WhenOwned is { } alternate)
        {
            if (_ctx.Duty.IsTransitioning || _ctx.Duty.DungeonId != rule.Dungeon ||
                !alternate.Valid(rule.Dungeon, rule.Slot))
                return false;
            // Raw inventory includes the protected last copy of the other type.
            int otherCount = _pomanderManager.GetStoneCount((byte)(alternate.OtherSlot - StrategyBook.StoneBase));
            if (!rule.AllowsStock(stock,otherCount))
            {
                if (stock>0) Explain(100+id,stock,rule.ReserveFor(otherCount),ItemReason.Reserve,rule,"linked");
                return false;
            }
        }
        else if (!rule.AllowsStock(stock))
        {
            if (stock>0) Explain(100+id,stock,rule.Reserve,ReferenceEquals(rule,StrategyBook.Blocked)
                ? ItemReason.Conditions : ItemReason.Reserve,rule,"stone");
            return false;
        }
        if (rule.Trigger != ItemTrigger.Default && (_customUsed & (1 << (16 + id))) != 0) return false;
        return rule.Triggered(_ctx.Duty.IsBossFloor,
            combat ?? (rule.Trigger == ItemTrigger.Combat && Service.Condition[ConditionFlag.InCombat]),
            _ctx.FarmingPlan?.Mode == FarmingMode.Hoard,
            enemies ?? (rule.NeedsAggro() ? EnemyChaseHelper.CountAggroedHostiles() : 0),
            _ctx.Duty.PassageOpen, _ctx.Duty.FloorEffects, CurrentThreat,Vitals);
    }

    internal static bool CheckLinkedStoneStock(ItemRule rule, byte id, uint dungeon, ReadOnlySpan<byte> inventory,
        out int stock, out int otherCount)
    {
        stock = otherCount = 0;
        if (rule.WhenOwned is not { } alternate || rule.Dungeon != dungeon ||
            rule.Slot != StrategyBook.StoneBase + id || !alternate.Valid(rule.Dungeon,rule.Slot)) return false;
        foreach (byte type in inventory)
        {
            if (type == id) stock++;
            if (type == alternate.OtherSlot - StrategyBook.StoneBase) otherCount++;
        }
        return rule.AllowsStock(stock, otherCount);
    }

    // Recheck the live director at dispatch. Serenity can clear the effect
    // between a floor snapshot and a queued use, including chest overflow.
    private unsafe bool MatchesCurrentEffect(ItemRule rule, InstanceContentDeepDungeon* dd) =>
        !_ctx.Duty.IsTransitioning && !_ctx.Duty.IsBossFloor &&
        _ctx.FarmingPlan?.DungeonId == dd->DeepDungeonId && _ctx.Duty.Floor == dd->Floor &&
        rule.MatchesEffects(DutyState.ReadFloorEffects(dd));

    private unsafe bool TryConfiguredStone(InstanceContentDeepDungeon* dd, byte id, FloorSurveyController? survey)
    {
        if (_ctx.Duty.PassageOpen || DeepDungeonHelper.IsPassageOpen(dd) ||
            _ctx.FarmingPlan?.Mode == FarmingMode.HoardDiscovery || GetStoneCountAvailableForFloorUse(id) <= 0) return false;
        bool boss = _ctx.Duty.IsBossFloor;
        var floor = _ctx.Knowledge?.Floor;
        FloorItemUsePurpose purpose;
        switch (dd->DeepDungeonId)
        {
            case 2:
                // Do not waste a magicite on a boss which has not been pulled.
                if (boss && !Service.Condition[ConditionFlag.InCombat]) return false;
                for (uint i = 1; i <= 4; ++i)
                    if (floor?.WasStoneUseConfirmed(i) == true) return false;
                purpose = FloorItemUsePurpose.FloorClear;
                break;
            case 3:
                if (IsFriendlyDemiclonePresent() || FloorExplorationController.HasLocalPlayerStatus(3489u)) return false;
                if (!boss && (floor?.WasStoneUseConfirmed(1) == true || floor?.WasStoneUseConfirmed(2) == true ||
                             floor?.WasStoneUseConfirmed(3) == true)) return false;
                purpose = boss ? FloorItemUsePurpose.BossDemiclone : FloorItemUsePurpose.ConfiguredStone;
                break;
            case 4:
                if (id == 3 && FloorExplorationController.HasLocalPlayerStatus(4584u)) return false;
                if (id != 3 && (boss || survey == null || survey.NaturalPoisonfruitAttempted ||
                    survey.NaturalMazerootAttemptedOrAdopted || (id == 2 && !survey.CanDispatchNaturalPassageOpeningStoneSafely(dd)) ||
                    floor?.WasStoneUseConfirmed(1) == true || floor?.WasStoneUseConfirmed(2) == true)) return false;
                purpose = id switch { 1 => FloorItemUsePurpose.NaturalPoisonfruit,
                    2 => FloorItemUsePurpose.NaturalPassageMazeroot, _ => FloorItemUsePurpose.ConfiguredStone };
                break;
            default: return false;
        }
        string reason = !Smart ? "custom strategy" : dd->DeepDungeonId switch
        {
            2 => boss ? "smart boss magicite" : "smart floor clear",
            3 => boss ? "smart boss demiclone" : "smart surplus demiclone",
            4 when id==2 => Policy.Dangerous ? "smart crowded jump" : "smart time pressure",
            4 when id==1 => "smart poisonfruit",
            _ => "smart special item"
        };
        return TryDispatchFloorStone(id,dd,reason,purpose);
    }

    internal unsafe bool TryConfigured(InstanceContentDeepDungeon* dd, bool stonesOnly = false, FloorSurveyController? survey = null,
        bool pullOnly = false, bool emergencyOnly = false)
    {
        if (_ctx?.Configuration?.Strategies is not { Smart: false } book || book.Rules.Count == 0 ||
            dd == null || !CanAttemptPomanderUse() || _ctx.FarmingPlan is not { } plan ||
            !FixedPartyItemPolicy.AllowsAutomaticFloorItems(plan.FixedParty)) return false;
        int mode = StrategyBook.ModeKey(plan.Mode,plan.FixedParty.Enabled,plan.SummitRush);
        for (int priority = 9; priority > 0; --priority)
        foreach (var rule in book.Rules)
        {
            if (!StrategyBook.MatchesMode(rule.Mode,mode) || rule.Dungeon != 0 && rule.Dungeon != dd->DeepDungeonId ||
                dd->Floor < rule.First || dd->Floor > rule.Last) continue;
            if (rule.Priority != priority || rule.Trigger is ItemTrigger.Default or ItemTrigger.Never or ItemTrigger.GoldOverflow) continue;
            if (rule.GroupUsed(_usedGroups))
            {
                Explain(rule.Slot,CountStock(dd,rule.Slot),rule.Reserve,ItemReason.ClosedGroup,rule,"group");
                continue;
            }
            if (emergencyOnly && rule.Trigger != ItemTrigger.Emergency &&
                !(rule.Slot is 3 or 7 or 10 or 14 && rule.Priority >= 7)) continue;
            if (pullOnly && rule.Threat?.Kind is not (ThreatKind.BeforePull or ThreatKind.Unavoidable)) continue;
            uint slot = (uint)rule.Slot;
            bool storms = plan.IsEurekaOrthos && slot == EurekaOrthosPolicy.StormsPomanderSlotIndex;
            if (plan.Mode == FarmingMode.HoardDiscovery && !storms) continue;
            if (StrategyBook.IsStone(rule.Slot))
            {
                if (rule.Dungeon == dd->DeepDungeonId && ReferenceEquals(Rule(slot),rule) &&
                    TryConfiguredStone(dd,(byte)(rule.Slot - StrategyBook.StoneBase),survey)) return true;
                continue;
            }
            if (stonesOnly || slot >= dd->Items.Length || dd->Items[rule.Slot].IsActive ||
                !ReferenceEquals(Rule(slot), rule)) continue;
            int stock = dd->Items[rule.Slot].Count;
            if (!dd->Items[rule.Slot].IsUsable || stock <= rule.Reserve)
            {
                if (stock>0) Explain(rule.Slot,stock,rule.Reserve,stock<=rule.Reserve ?
                    ItemReason.Reserve : ItemReason.Blocked,rule,"configured");
                continue;
            }
            if (slot == FloorInitPlanner.IntuitionPomanderSlotIndex)
            {
                var floor = _ctx.Knowledge?.Floor;
                if (floor == null || floor.HasCurrentFloorIntuitionUse || floor.ChatSaysNoHoard ||
                    floor.HoardAcquired || floor.HasPendingHoardChest || floor.ExactHoardPosition.HasValue ||
                    floor.InheritedNoHoardInferred || !FloorsetHoardDistributionPolicy.AllowsHoardPomander(
                        DeepDungeonFloorsetTracker.GetCurrentOpportunity(dd->DeepDungeonId, dd->Floor))) continue;
            }
            if ((slot is 2 or 3 || (slot == 11 && dd->DeepDungeonId == 4)) && Service.LocalPlayer is { } pc)
            {
                bool active = false;
                foreach (var status in pc.StatusList)
                    if (status.StatusId == (slot == 2 ? 687u : slot == 3 ? 1100u : 4718u) && Math.Abs(status.RemainingTime) > 3f) active = true;
                if (active) continue;
            }
            if (storms
                ? TryUsePomander(slot, dd, "custom strategy", FloorItemUsePurpose.EurekaOrthosStormsEmergency)
                : TryUsePomander(slot, dd, "custom strategy")) return true;
        }
        return false;
    }

    public bool IsPomanderAvailableForFloorUse(uint slotIndex)
	{
		if (!IsPomanderBlockedForFloor(slotIndex) && AllowedByRule(slotIndex))
		{
			return _pomanderManager.IsUsable(slotIndex);
		}
		return false;
	}

	internal static bool PassageBlocks(uint slot, bool open) => open && slot is 0 or 1 or FloorInitPlanner.SerenityPomanderSlotIndex;

	public bool IsPomanderBlockedForFloor(uint slotIndex)
	{
		return PassageBlocks(slotIndex, _ctx?.Duty.PassageOpen == true)
			|| Session.IsBlocked(new FloorItemUseKey(FloorItemUseKind.Pomander, slotIndex), DateTime.UtcNow);
	}

	public bool IsStoneBlockedForFloor(byte stoneId)
	{
		return Session.IsBlocked(new FloorItemUseKey(FloorItemUseKind.Stone, stoneId), DateTime.UtcNow);
	}

	public bool IsStoneUnavailable(byte id) => IsStoneBlockedForFloor(id) ||
        (Rule((uint)(StrategyBook.StoneBase + id)) != null && !StoneRuleAllows(id,_pomanderManager.GetStoneCount(id)));

    public int GetStoneCountAvailableForFloorUse(byte stoneId)
	{
		if (!IsStoneBlockedForFloor(stoneId))
		{
			int stock = _pomanderManager.GetStoneCount(stoneId);
            return stock > 0 && StoneRuleAllows(stoneId,stock) ? stock : 0;
		}
		return 0;
	}

    // Rules with their own timing participate in the normal priority queue.
    // The early emergency shortcut is reserved for unconfigured/default timing.
    internal bool DefaultStormsTiming() =>
        Rule(EurekaOrthosPolicy.StormsPomanderSlotIndex) is null or { Trigger:ItemTrigger.Default };

	internal unsafe bool CanDispatchPomander(uint slot, InstanceContentDeepDungeon* dd, FarmingMode? mode,
		FloorItemUsePurpose purpose, bool bossFloor, FixedPartyOptions party, long nowMs, Func<int> countAggroed)
	{
		if (_disposed || dd == null || !FixedPartyItemPolicy.AllowsAutomaticFloorItems(party)) return false;
        var rule = Rule(slot, countEnemies: countAggroed, observedEffects: DutyState.ReadFloorEffects(dd));
        if (PassageBlocks(slot, _ctx?.Duty.PassageOpen == true)) return false;
        if (rule?.Trigger == ItemTrigger.AtCapacity && (bossFloor ||
            !CapacityWindow(dd,(int)slot) || dd->Items[(int)slot].IsActive)) return false;
        if (rule != null && (slot >= dd->Items.Length || !rule.AllowsStock(dd->Items[(int)slot].Count) ||
            (rule.Trigger == ItemTrigger.PassageOpen && !DeepDungeonHelper.IsPassageOpen(dd)))) return false;
        bool effectRule = rule != null && ItemRule.IsFloorEffect(rule.Trigger);
        if (effectRule && (bossFloor || !MatchesCurrentEffect(rule!, dd))) return false;
        if (purpose != FloorItemUsePurpose.EurekaOrthosStormsEmergency)
		{
			return CanUsePomanderOnFloor(slot, dd, slot == 5 && mode == FarmingMode.DeepProgression &&
                rule?.Trigger == ItemTrigger.Floor ? null : mode,
                (rule is { Trigger: not (ItemTrigger.Default or ItemTrigger.Never) } ||
                 Smart && slot==11 && mode==FarmingMode.DeepProgression &&
                 (dd->Floor==98 || CapacityWindow(dd,11))) && !bossFloor,
                allowSealedSerenity: !bossFloor && (effectRule || rule == null || rule.Trigger == ItemTrigger.Default));
		}

		// Only the Storms path may use slot 12 outside the usual Orthos whitelist.
        if (slot != EurekaOrthosPolicy.StormsPomanderSlotIndex || slot >= dd->Items.Length ||
            !EurekaOrthosPolicy.IsEurekaOrthos(dd->DeepDungeonId)) return false;
        var kind = DeepDungeonFloorClassifier.Classify(dd->DeepDungeonId, dd->Floor);
        if (kind is not (DeepDungeonFloorKind.Mob or DeepDungeonFloorKind.Boss) ||
            (kind == DeepDungeonFloorKind.Boss) != bossFloor) return false;
        var item = dd->Items[(int)slot];
        if (rule is { Trigger: not ItemTrigger.Default })
        {
            if (!EurekaOrthosStormsPolicy.CanRequest(dd->DeepDungeonId, mode, item.Count,
                item.IsUsable, item.IsActive, Session.Pending != null, dd->DeepDungeonBanId, party) ||
                _pomanderManager.StormsOnCooldown(nowMs, rule.Storms?.IntervalSeconds ?? 0)) return false;
            return rule.Triggered(bossFloor, Service.Condition?[ConditionFlag.InCombat] == true,
                mode == FarmingMode.Hoard, rule.NeedsAggro() ? countAggroed() : 0,
                _ctx.Duty.PassageOpen, _ctx.Duty.FloorEffects, CurrentThreat, Vitals);
        }
        bool cooldown = _pomanderManager.StormsOnCooldown(nowMs);
		bool pending = Session.Pending != null;
		// Skip the object table scan while we cannot use Storms.
		int aggroed = !cooldown && !pending && item.Count > 0 && item.IsUsable && !item.IsActive ? countAggroed() : 0;
		return EurekaOrthosStormsPolicy.ShouldUse(dd->DeepDungeonId, mode, bossFloor, aggroed,
			item.Count, item.IsUsable, item.IsActive, cooldown, pending, dd->DeepDungeonBanId, party);
	}

	internal static unsafe bool CanUsePomanderOnFloor(uint slot, InstanceContentDeepDungeon* dd, FarmingMode? mode = null, bool configured = false, bool allowSealedSerenity = false)
    {
        if (dd == null) return false;
        bool orthosOverride = configured && dd->DeepDungeonId == 3 && slot is 11 or 15 &&
            mode is not (FarmingMode.HoardDiscovery or FarmingMode.SpeedLeveling);
		return !PassageBlocks(slot, DeepDungeonHelper.IsPassageOpen(dd))
			&& (orthosOverride || EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(dd->DeepDungeonId, slot, mode))
            && (DeepDungeonFloorItemUsePolicy.CanUsePomanders(dd->DeepDungeonBanId)
                || (allowSealedSerenity && slot == FloorInitPlanner.SerenityPomanderSlotIndex
                    && slot < dd->Items.Length && dd->Items[(int)slot].Count > 0 && dd->Items[(int)slot].IsUsable))
			&& DeepDungeonFloorItemUsePolicy.AllowsNextFloorEffect(slot, SmartItemPolicy.HasNextMob(dd->DeepDungeonId,dd->Floor,mode));
	}

	internal static EurekaOrthosStonePurpose ToOrthosStonePurpose(FloorItemUsePurpose purpose)
	{
		return purpose switch
		{
			FloorItemUsePurpose.ConfiguredStone => EurekaOrthosStonePurpose.ConfiguredDemiclone,
            FloorItemUsePurpose.BossDemiclone => EurekaOrthosStonePurpose.BossDemiclone,
			FloorItemUsePurpose.SilverChestOvercap => EurekaOrthosStonePurpose.SilverChestOvercap, 
			FloorItemUsePurpose.SpeedLevelingDemiclone => EurekaOrthosStonePurpose.SpeedLevelingDemiclone, 
			_ => EurekaOrthosStonePurpose.None
		};
	}

	internal static bool IsFriendlyDemiclonePresent()
	{
		try
		{
			foreach (IGameObject gameObject in Service.GameObjects)
			{
				if (gameObject is IBattleChara battleChara && !battleChara.IsDead && EurekaOrthosPolicy.IsDemicloneFriendlyNameId(battleChara.NameId))
				{
					return true;
				}
			}
		}
		catch
		{
		}
		return false;
	}

	public unsafe bool TryUsePomander(uint slotIndex, InstanceContentDeepDungeon* dd, string reason, FloorItemUsePurpose purpose = FloorItemUsePurpose.Automatic)
	{
		var plan = _ctx?.FarmingPlan;
		if (!CanDispatchPomander(slotIndex, dd, plan?.Mode, purpose, _ctx?.Duty.IsBossFloor ?? false,
				plan?.FixedParty ?? FixedPartyOptions.Disabled, Environment.TickCount64, EnemyChaseHelper.CountAggroedHostiles)
			|| !CanAttemptPomanderUse() || !IsPomanderAvailableForFloorUse(slotIndex) || !StillMatchesThreat(slotIndex))
		{
			return false;
		}
		int count = dd->Items[(int)slotIndex].Count;
        if (Smart && slotIndex==10 && MonitoringRanged) SampleRangedThreats(refresh:true);
        if (count <= 0 || !SmartPomanderAllowed(dd,slotIndex,count)) return false;
        if (slotIndex == 14 && dd->Items[14].IsActive) return false;
        if (slotIndex == 13 && (HoardAlreadyKnown(_ctx?.Knowledge?.Floor) ||
            dd->Items[(int)slotIndex].IsActive)) return false;
        var chosen = Rule(slotIndex);
        if (ReferenceEquals(chosen, StrategyBook.Blocked)) return false;
        if (chosen?.Trigger==ItemTrigger.AtCapacity) reason += " (full capacity)";
        return DispatchPomander(slotIndex,dd,reason,purpose,count,chosen);
    }

    // Normal and receipt-authorized uses share the exact same send, cooldown,
    // group and inventory-confirmation machinery.
    private unsafe bool DispatchPomander(uint slotIndex,InstanceContentDeepDungeon* dd,string reason,
        FloorItemUsePurpose purpose,int count,ItemRule? chosen)
    {
        long sightLogSequenceBeforeDispatch = _chatWatchers?.SightLogSequence ?? 0;
		long mazerootLogSequenceBeforeDispatch = _chatWatchers?.MazerootLogSequence ?? 0;
		if (slotIndex == 13)
		{
			RecordNativeIntuitionState("before-intuition-use:" + reason, force: true);
		}
		long num = 0L;
		_ = DateTime.MinValue;
		if (slotIndex == 13)
		{
			DateTime utcNow = DateTime.UtcNow;
			num = _chatWatchers?.ExpectIntuitionResult(dd->Floor) ?? 0;
			PendingIntuition.MarkUsed(dd->Floor, utcNow, num);
		}
		if (_pomanderManager.Use(slotIndex))
		{
			DateTime utcNow2 = DateTime.UtcNow;
            _pendingGroup = chosen?.UseGroup ?? 0;
			bool blocksFloorSetup = _phase == FloorPhase.FloorSetup && (slotIndex == 1 || slotIndex == 13);
			PendingFloorItemUse pendingFloorItemUse = Session.Begin(new FloorItemUseKey(FloorItemUseKind.Pomander, slotIndex), purpose, count, utcNow2, reason, blocksFloorSetup, sightLogSequenceBeforeDispatch, mazerootLogSequenceBeforeDispatch, num);
			Explain((int)slotIndex, count, chosen?.Reserve ?? SmartReserve(dd,(int)slotIndex), ItemReason.Sent, chosen,reason);
			Service.Log.Info($"[FloorPhase] Dispatched pomander slot {slotIndex} request ({reason}) on floor {dd->Floor}; awaiting confirmation");
			RecordReplayEvent("floor-item-use-dispatched", new
			{
				floor = dd->Floor,
				kind = pendingFloorItemUse.Key.Kind.ToString(),
				itemId = pendingFloorItemUse.Key.ItemId,
				purpose = pendingFloorItemUse.Purpose.ToString(),
				attempt = pendingFloorItemUse.AttemptNumber,
				reason = reason,
				countBeforeDispatch = count,
                group = _pendingGroup, stockCheck = chosen?.Stock,
                threat = ThreatLog(slotIndex,chosen),
				intuitionAttemptId = num
			});
			if (slotIndex == 13)
			{
				RecordNativeIntuitionState("after-intuition-use:" + reason + ":dispatched", force: true);
			}
			return true;
		}
		if (slotIndex == 13)
		{
			PendingIntuition.CancelAttempt(num);
			_chatWatchers?.CancelExpectedIntuitionResult(num);
			RecordNativeIntuitionState("after-intuition-use:" + reason + ":failed", force: true);
		}
		Session.DelayRejectedRequest(DateTime.UtcNow);
		return false;
	}

	public unsafe bool TryDispatchFloorStone(byte stoneId, InstanceContentDeepDungeon* dd, string reason, FloorItemUsePurpose purpose)
	{
        if (dd == null || _ctx?.FarmingPlan?.Mode == FarmingMode.HoardDiscovery) return false;
        if ((purpose==FloorItemUsePurpose.FloorClear || dd->DeepDungeonId==4 && stoneId!=3) &&
            (_ctx?.Duty.PassageOpen==true || DeepDungeonHelper.IsPassageOpen(dd))) return false;
        if (IsFixedPartyMember())
		{
			return false;
		}
		if (!EurekaOrthosPolicy.AllowsAutomaticStone(dd->DeepDungeonId, stoneId, ToOrthosStonePurpose(purpose), _ctx?.FarmingPlan?.Mode))
		{
			return false;
		}
		if (_disposed || !CanAttemptPomanderUse() || !DeepDungeonFloorItemUsePolicy.CanUseStones(dd->DeepDungeonId, dd->DeepDungeonBanId) || GetStoneCountAvailableForFloorUse(stoneId) <= 0)
		{
			return false;
		}
        if (!StillMatchesThreat((uint)(StrategyBook.StoneBase + stoneId))) return false;
        var rule = Rule((uint)(StrategyBook.StoneBase + stoneId),observedEffects: DutyState.ReadFloorEffects(dd));
        if (ReferenceEquals(rule,StrategyBook.Blocked)) return false;
        // The entry survey and chest recovery can run before the general item queue.
        // Respect an explicit higher-priority Serenity in the same exclusion group.
        if (dd->DeepDungeonId == 4 && stoneId == 1 && rule is { UseGroup: > 0 } &&
            Rule(10) is { } cleanse && cleanse.UseGroup == rule.UseGroup && cleanse.Priority > rule.Priority &&
            IsPomanderAvailableForFloorUse(10) && !DeepDungeonHelper.IsPassageOpen(dd)) return false;
        if (rule != null && ItemRule.IsFloorEffect(rule.Trigger) && !MatchesCurrentEffect(rule, dd)) return false;
        int stoneCount, otherCount = 0;
        if (rule?.WhenOwned != null)
        {
            if (_ctx.Duty.IsTransitioning || dd->Floor != _ctx.Duty.Floor ||
                !CheckLinkedStoneStock(rule,stoneId,dd->DeepDungeonId,dd->Magicite,out stoneCount,out otherCount))
                return false;
        }
        else stoneCount = CountStock(dd,StrategyBook.StoneBase+stoneId);
        if (stoneCount < 1 || !SmartStoneAllowed(dd,stoneId,stoneCount)) return false;
        if (rule != null && !rule.AllowsStock(stoneCount,otherCount)) return false;
        if (rule?.Trigger == ItemTrigger.AtCapacity)
        {
            if(!CapacityWindow(dd,100+stoneId))return false;
            reason += " (shared capacity)";
        }
		long sightLogSequenceBeforeDispatch = _chatWatchers?.SightLogSequence ?? 0;
		long mazerootLogSequenceBeforeDispatch = _chatWatchers?.MazerootLogSequence ?? 0;
		if (!_pomanderManager.UseStone(stoneId))
		{
			return false;
		}
		DateTime utcNow = DateTime.UtcNow;
        _pendingGroup = rule?.UseGroup ?? 0;
        if (dd->DeepDungeonId == 4 && stoneId == 2 && (Smart || rule?.Threat is { MinimumNearby: >= 2 }))
            _waitForPassageUntil = Environment.TickCount64 + 2000;
		PendingFloorItemUse pendingFloorItemUse = Session.Begin(new FloorItemUseKey(FloorItemUseKind.Stone, stoneId), purpose, stoneCount, utcNow, reason, _phase == FloorPhase.FloorSetup && purpose == FloorItemUsePurpose.NaturalReveal, sightLogSequenceBeforeDispatch, mazerootLogSequenceBeforeDispatch, 0L);
		Explain(100+stoneId,stoneCount,rule?.ReserveFor(otherCount) ?? SmartReserve(dd,100+stoneId),ItemReason.Sent,rule,reason);
		Service.Log.Info($"[FloorPhase] Dispatched stone {stoneId} request ({reason}) in dungeon {dd->DeepDungeonId} floor {dd->Floor}; awaiting confirmation");
		RecordReplayEvent("floor-item-use-dispatched", new
		{
			floor = dd->Floor,
			kind = pendingFloorItemUse.Key.Kind.ToString(),
			itemId = pendingFloorItemUse.Key.ItemId,
			purpose = pendingFloorItemUse.Purpose.ToString(),
			attempt = pendingFloorItemUse.AttemptNumber,
			reason = reason,
			countBeforeDispatch = stoneCount,
            group = _pendingGroup, stockCheck = rule?.Stock,
            reserve = rule?.ReserveFor(otherCount),
            threat = ThreatLog((uint)(StrategyBook.StoneBase + stoneId)),
            otherSlot = rule?.WhenOwned?.OtherSlot,
            otherCount = rule?.WhenOwned == null ? (int?)null : otherCount
		});
		return true;
	}

	public unsafe FloorItemUseResolution? ResolvePending(InstanceContentDeepDungeon* dd)
	{
		return ResolvePendingCore(dd);
	}

	private bool IsFixedPartyMember()
	{
		FarmingPlan? plan = _ctx?.FarmingPlan;
		return plan != null && plan.FixedParty.Enabled && plan.FixedParty.Role == FixedPartyRole.Member;
	}

	private unsafe FloorItemUseResolution? ResolvePendingCore(InstanceContentDeepDungeon* dd)
	{
		PendingFloorItemUse pending = Session.Pending;
		if (pending == null)
		{
			return null;
		}
		// Do not mistake a failed second lookup for spending the last copy.
        if (dd == null || _ctx?.Duty == null || _ctx.Duty.IsTransitioning ||
            _ctx.Duty.DungeonId != dd->DeepDungeonId || _ctx.Duty.Floor != dd->Floor) return null;
        int currentCount = CountStock(dd, (int)pending.Key.ItemId +
            (pending.Key.Kind == FloorItemUseKind.Stone ? StrategyBook.StoneBase : 0));
		int num;
		if (!pending.AuthoritativeConfirmationObserved)
		{
			FloorItemUseKey key = pending.Key;
			if (key.Kind != FloorItemUseKind.Pomander || key.ItemId != 1 || (_chatWatchers?.SightLogSequence ?? 0) <= pending.SightLogSequenceBeforeDispatch)
			{
				if (dd->DeepDungeonId == 4)
				{
					key = pending.Key;
					if (key.Kind == FloorItemUseKind.Stone && key.ItemId == 2)
					{
						num = (((_chatWatchers?.MazerootLogSequence ?? 0) > pending.MazerootLogSequenceBeforeDispatch) ? 1 : 0);
						goto IL_00e7;
					}
				}
				num = 0;
				goto IL_00e7;
			}
		}
		num = 1;
		goto IL_00e7;
		IL_00e7:
		bool authoritativeConfirmation = (byte)num != 0;
		FloorItemUseConfirmationDecisionKind floorItemUseConfirmationDecisionKind = Session.Observe(currentCount, authoritativeConfirmation, DateTime.UtcNow);
		switch (floorItemUseConfirmationDecisionKind)
		{
		case FloorItemUseConfirmationDecisionKind.PendingConfirmation:
			return null;
		case FloorItemUseConfirmationDecisionKind.Confirmed:
			ConfirmPending(pending, Environment.TickCount64);
			return new FloorItemUseResolution(pending, floorItemUseConfirmationDecisionKind, currentCount);
		case FloorItemUseConfirmationDecisionKind.WaitingToRetry:
			RecordUnconfirmedFloorItemUse(dd, pending, currentCount, exhausted: false);
			return null;
		case FloorItemUseConfirmationDecisionKind.RetryReady:
			RecordUnconfirmedFloorItemUse(dd, pending, currentCount, exhausted: false);
			CancelPendingIntuitionAttempt(pending);
			Session.ReleaseForRetry(pending);
			return null;
		case FloorItemUseConfirmationDecisionKind.Exhausted:
			RecordUnconfirmedFloorItemUse(dd, pending, currentCount, exhausted: true);
			CancelPendingIntuitionAttempt(pending);
			Session.Exhaust(pending, DateTime.UtcNow);
            Explain((int)pending.Key.ItemId + (pending.Key.Kind==FloorItemUseKind.Stone ? 100:0),
                currentCount,0,ItemReason.NoConfirmation,null,pending.Reason);
			return new FloorItemUseResolution(pending, floorItemUseConfirmationDecisionKind, currentCount);
		default:
			return null;
		}
	}

	internal void ConfirmPending(PendingFloorItemUse pending, long nowMs)
	{
		if (Session.Pending != pending) return;
		Session.Confirm(pending);
        if (_pendingGroup > 0) _usedGroups |= 1 << _pendingGroup;
        _pendingGroup = 0;
        if (pending.Key.Kind == FloorItemUseKind.Stone && pending.Key.ItemId is >= 1 and <= 4)
            _customUsed |= 1 << (16 + (int)pending.Key.ItemId);
        if (pending.Key.Kind == FloorItemUseKind.Pomander)
        {
            _customUsed |= 1 << (int)pending.Key.ItemId;
            _ctx?.Metrics?.Pomander();
        }
		if (pending.Purpose == FloorItemUsePurpose.EurekaOrthosStormsEmergency
			&& pending.Key == new FloorItemUseKey(FloorItemUseKind.Pomander, EurekaOrthosPolicy.StormsPomanderSlotIndex))
		{
			_pomanderManager.ConfirmStorms(nowMs);
		}
	}

	public void CancelPendingIntuitionAttempt(PendingFloorItemUse pending)
	{
		FloorItemUseKey key = pending.Key;
		if (key.Kind == FloorItemUseKind.Pomander && key.ItemId == 13)
		{
			PendingIntuition.CancelAttempt(pending.IntuitionAttemptId);
			_chatWatchers?.CancelExpectedIntuitionResult(pending.IntuitionAttemptId);
		}
	}

	private unsafe void RecordUnconfirmedFloorItemUse(InstanceContentDeepDungeon* dd, PendingFloorItemUse pending, int currentCount, bool exhausted)
	{
		if (pending.TryRecordUnconfirmed())
		{
			Service.Log.Warning($"[FloorPhase] Floor item request was not confirmed: {pending.Key.Kind} {pending.Key.ItemId}, attempt {pending.AttemptNumber}, reason={pending.Reason}, exhausted={exhausted}");
			RecordReplayEvent("floor-item-use-unconfirmed", new
			{
				floor = dd->Floor,
				kind = pending.Key.Kind.ToString(),
				itemId = pending.Key.ItemId,
				purpose = pending.Purpose.ToString(),
				attempt = pending.AttemptNumber,
				countBeforeDispatch = pending.CountBeforeDispatch,
				currentCount = currentCount,
				exhausted = exhausted,
				reason = pending.Reason
			});
		}
	}
}
