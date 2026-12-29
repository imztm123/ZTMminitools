#nullable enable
using System;
using Dalamud.Game.ClientState.Conditions;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.moveHelper;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

// Owned by one RunContext. Nothing is restored from disk or shared across attempts.
internal sealed class GripExchangeController : IDisposable
{
	private enum Phase { Idle, Baseline, Approach, Menu, Confirm, Receipt, Return, Done }
	private Phase _phase;
	private readonly OutsideApproachController _approach = new();
	private NavigationHelper? _nav;
	private static bool EnglishDialogue => Service.DataManager.Language == global::Dalamud.Game.ClientLanguage.English;
	private GripVendor _vendor;
    private uint _resolvedVendorItem;
	private GripBatch? _batch;
	private uint _dungeon;
	private ulong _character;
	private ulong _npc;
	private readonly GripCountSample _stock = new();
	private int _initialReserve;
	private long _nextRead, _deadline, _nextAction, _sampleTime;
	private bool _enabledAtSample;
    private RunContext? _owner;
    internal void BeginAttempt()
    {
        _owner = null;
        _sample = null;
        _sampleTime = _nextRead = 0;
        _enabledAtSample = false;
    }
	private GripLevels? _sample;
	internal GripLevels? Levels => _batch?.Levels ?? _sample;
	internal int Received => _batch?.Received ?? 0;
	internal int Available(int reserve) => _batch?.Remaining(reserve) ?? _sample?.Available(reserve) ?? 0;
	internal bool Active => _phase is not (Phase.Idle or Phase.Done);

	internal unsafe void Capture(RunContext ctx)
	{
		if (_phase != Phase.Idle || !ctx.Configuration.AutoExchangeGrips || !ctx.EntryReadyForDuty || !ctx.Duty.IsInDuty || ctx.Duty.IsTransitioning
			|| ctx.Duty.StateReadFailed || ctx.FarmingPlan is not { } plan || plan.DungeonId != ctx.Duty.DungeonId) return;
		long now = Environment.TickCount64;
		if (now < _nextRead) return;
		_nextRead = now + 400;
		var framework = EventFramework.Instance();
		if (framework == null || GripVendor.For(plan.DungeonId) is not { } vendor) return;
		var dd = framework->GetInstanceContentDeepDungeon();
		if (dd == null || dd->DeepDungeonId != plan.DungeonId || dd->Floor == 0) return;
		var levels = new GripLevels(dd->WeaponLevel, dd->ArmorLevel);
		if (!levels.Valid || Service.PlayerState.ContentId == 0) return;
		if (_resolvedVendorItem != vendor.ItemId)
        {
            _resolvedVendorItem = vendor.ItemId;
            _vendor = vendor;
            if (!EnglishDialogue)
            {
                try
                {
                    string? localName = Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>()
                        .GetRowOrDefault(vendor.ItemId)?.Name.ToString();
                    if (!string.IsNullOrWhiteSpace(localName)) _vendor = vendor with { Name = localName };
                }
                catch (Exception ex)
                {
                    Service.Log.Warning($"[Grip] Item {vendor.ItemId} unavailable ({ex.GetType().Name}), exact fallback dialogue required");
                }
            }
        }
		_dungeon = plan.DungeonId;
		_character = Service.PlayerState.ContentId;
		_owner = ctx;
        _sample = levels;
		_sampleTime = now;
		_enabledAtSample = levels.Available(ctx.Configuration.GripReserve) > 0;
	}

	private unsafe bool ReadCount(out int count)
	{
		count = 0;
		var inventory = InventoryManager.Instance();
		if (inventory == null) return false;
		for (int i = 0; i < 4; ++i)
		{
			var bag = inventory->GetInventoryContainer((InventoryType)((int)InventoryType.Inventory1 + i));
			if (bag == null || !bag->IsLoaded) return false;
		}
		return DeepDungeonLootTracker.TryGetItemCount(_vendor.ItemId, out count, out _) && count >= 0;
	}

	// true means control can return to the owning scenario. An unexpected dialog
	// stops the run so entry/save controllers cannot answer it on the next tick.
	internal bool Update(RunContext ctx, DungeonData dungeon)
	{
		try { return Tick(ctx, dungeon); }
		catch (Exception ex)
		{
			Service.Log.Error(ex, "[Grip] exchange stopped");
			return Fail(ctx, "交互异常，请核对背包和对话框");
		}
	}

	private unsafe bool Tick(RunContext ctx, DungeonData dungeon)
	{
		var settings = ctx.Configuration;
		long now = Environment.TickCount64;
		int reserve = settings.GripReserve;
		if (_phase == Phase.Done) return true;
		if (_phase == Phase.Idle)
		{
			if (!settings.AutoExchangeGrips) return true;
            var levels = _sample.GetValueOrDefault();
            long age = now - _sampleTime;
            bool sameAttempt = ReferenceEquals(_owner, ctx) && ctx.FarmingPlan?.DungeonId == _dungeon;
            ulong character = Service.PlayerState.ContentId;
            bool canStart = _enabledAtSample && levels.CanStart(reserve, _dungeon, dungeon.DungeonId,
                age, sameAttempt, _character, character) && !ctx.AttemptAborted && !ctx.DutyFailureObserved && !ctx.StatusIsError;
            ctx.RecordDiagnostic?.Invoke("grip-settlement", new { sampleAgeMs = _sample.HasValue ? age : -1,
                enabledAtSample = _enabledAtSample, levels.Weapon, levels.Armor, reserve, sameAttempt,
                dungeonMatch = _dungeon == dungeon.DungeonId, characterMatch = character == _character,
                ctx.AttemptAborted, ctx.DutyFailureObserved, ctx.StatusIsError, canStart });
            if (!canStart)
            {
                Service.Log.Info($"[Grip] skipped sampleAgeMs={age} enabledAtSample={_enabledAtSample} levels={_sample} reserve={reserve} sameAttempt={sameAttempt} dungeonMatch={_dungeon == dungeon.DungeonId} characterMatch={character == _character} canStart=false");
                _phase = Phase.Done;
                return true;
            }
			// The in-duty sample determines only the budget. Inventory may still
			// be synchronizing during the transition to the entrance.
			_initialReserve = reserve;
			Service.Log.Info($"[Grip] dungeon={_dungeon} weapon={levels.Weapon} armor={levels.Armor} reserve={reserve} available={levels.Available(reserve)}");
			Go(Phase.Baseline, now, 12000, 600);
		}

		if (ctx.Token.IsCancellationRequested || ctx.Duty.IsInDuty || ctx.Duty.IsTransitioning || DutyState.IsClientTransitioning
			|| Service.PlayerState.ContentId != _character || Service.LocalPlayer is not { } player || player.IsDead
			|| Service.Condition[ConditionFlag.InCombat] || DeepDungeonUi.IsAddonVisible("ContentsFinderConfirm"))
			return Fail(ctx, "角色或副本状态已变更");
		if (now < _nextAction) return false;
		bool prompt = DeepDungeonUi.TryGetSelectYesNo(out var yes) && yes->IsVisible;
		bool menu = EntryUiReader.TryGetActiveAddon("SelectString", out var choices);
		bool talk = DeepDungeonUi.TryGetTalk(out var dialog) && dialog->IsVisible;
		bool busy = prompt || menu || talk || DeepDungeonUi.IsAddonVisible("DeepDungeonSaveData")
			|| DeepDungeonUi.IsAddonVisible("DeepDungeonMenu") || Service.Condition[ConditionFlag.OccupiedInQuestEvent];

		if (now >= _deadline)
		{
			if (_phase != Phase.Receipt || busy) return Fail(ctx, $"等待超时（{_phase}），请核对背包和对话框");
			// No new confirmation on missing acknowledgement. The exchange NPC
			// is idle, so it is safe to give the next run a fresh level sample.
			Service.Log.Warning($"[Grip] receipt timeout, skipping remaining exchanges; verified={Received}");
			ctx.RecordDiagnostic?.Invoke("grip-receipt-timeout", new { _vendor.ItemId, Received });
			Go(Phase.Return, now, 25000);
		}
		if (_phase == Phase.Return)
		{
			ctx.StatusLine = $"已核实兑换 {Received} 个{_vendor.Name}，返回入口";
			if (busy) return false;
			if (!Arrive(ctx, dungeon.NpcDataId)) return ctx.StatusIsError;
			Go(Phase.Done, now, 0);
			return true;
		}
		if (!ReadCount(out int count)) { _stock.Reset(); return false; }
		if (_phase == Phase.Baseline)
		{
			ctx.StatusLine = "核对出本后的聚魔柄库存";
			if (busy) { _stock.Reset(); return false; }
			if (!_stock.Stable(count, now)) return false;
			_batch = new GripBatch(_sample!.Value, _initialReserve, count);
			Service.Log.Info($"[Grip] item={_vendor.ItemId} baseline={count}");
			ctx.RecordDiagnostic?.Invoke("grip-baseline", new { _vendor.ItemId, count, _batch.Levels, reserve });
			Go(Phase.Approach, now, 25000);
		}
		var batch = _batch!;
		if (count != batch.ExpectedCount && !_stock.Stable(count, now)) return false;
		if (count == batch.ExpectedCount) _stock.Reset();
		// Confirm is reached only after verifying the NPC and exact crafting option.
		// Accept a stable +1 without sending Yes if that dialogue has already closed.
		bool closedBeforeConfirm = _phase == Phase.Confirm && !busy;
		var receipt = batch.ObserveCount(count, closedBeforeConfirm);
		if (receipt == GripReceipt.Unexpected)
		{
			// Never confirm another purchase with an unverified balance. Return
			// only after the vendor has closed every dialogue.
			if (busy) return false;
			Service.Log.Warning($"[Grip] skip remaining phase={_phase} expected={batch.ExpectedCount} actual={count} received={batch.Received}");
			ctx.RecordDiagnostic?.Invoke("grip-unexpected-count", new { phase = _phase.ToString(), _vendor.ItemId, expected = batch.ExpectedCount, count, batch.Received, batch.Pending });
			Go(Phase.Return, now, 25000);
			return false;
		}
		if (_phase == Phase.Receipt || (closedBeforeConfirm && receipt == GripReceipt.Received))
		{
			ctx.StatusLine = $"核对{_vendor.Name}到账，已兑换 {batch.Received} 个";
			if (busy || batch.Pending) return false;
			ctx.RecordDiagnostic?.Invoke("grip-verified", new { _vendor.ItemId, count, batch.Received, batch.Levels, closedBeforeConfirm, remaining = batch.Remaining(reserve) });
			Service.Log.Info($"[Grip] verified item={_vendor.ItemId} count={count} exchanged={batch.Received} remaining={batch.Remaining(reserve)}");
			Go(settings.AutoExchangeGrips && batch.Remaining(reserve) > 0 ? Phase.Approach : Phase.Return, now, 25000, 550);
			return false;
		}
		// An early close can also clear the NPC target before the inventory refresh.
		// Only observe here. Never repeat the purchase or relax the prompt checks.
		if (_phase == Phase.Confirm && !prompt && !talk) return false;
		if (!settings.AutoExchangeGrips || batch.Remaining(reserve) == 0)
		{
			if (_phase != Phase.Approach || busy) return Fail(ctx, "已取消兑换，未确认当前对话");
			Go(Phase.Return, now, 25000);
			return false;
		}
		var inventory = InventoryManager.Instance();
		if (inventory == null) return false;
		if (!GripBatch.HasBagSpace(count, inventory->GetEmptySlotsInBag()))
		{
			if (_phase != Phase.Approach) return Fail(ctx, "背包已满");
			Service.Log.Warning("[Grip] 背包已满，跳过剩余兑换");
			Go(Phase.Return, now, 25000);
			return false;
		}

		ctx.StatusLine = $"兑换{_vendor.Name}，已兑换 {batch.Received} 个，还可兑换 {batch.Remaining(reserve)} 个";
		if (_phase == Phase.Approach)
		{
			if (busy) return false;
			if (!Arrive(ctx, _vendor.NpcId)) return ctx.StatusIsError;
			var target = NpcInteractionGuard.FindByBaseId(_vendor.NpcId);
			if (target == null || !target.IsTargetable) return false;
			_npc = target.GameObjectId;
			if (NpcInteractionGuard.TryInteract(_vendor.NpcId, "Grip", out _))
				Go(Phase.Menu, now, 12000, 400);
			return false;
		}

		var npc = Service.TargetManager.Target;
		if (npc == null || npc.GameObjectId != _npc || npc.BaseId != _vendor.NpcId
			|| !NpcInteractionGuard.InteractionRange.Contains(player.Position, npc.Position))
			return Fail(ctx, "兑换 NPC 已变更");
		if (_phase == Phase.Menu && prompt) return Fail(ctx, "出现非预期确认框");
		if (talk && !prompt && !menu)
		{
			_nextAction = now + 500;
			DeepDungeonUi.Fire(dialog, 0);
			return false;
		}
		if (_phase == Phase.Menu && menu)
		{
			if (!EntryUiReader.TryReadMenu(choices, out var labels, out var list)) return false;
			if (!_vendor.MatchesMenu(labels, EnglishDialogue) || list->GetItemDisabledState(_vendor.MenuIndex))
				return Fail(ctx, "兑换菜单位置、名称不符或尚未解锁");
			if (!DeepDungeonUi.Fire(choices, _vendor.MenuIndex)) return Fail(ctx, "选择制作选项失败");
			batch.RecordMenuSelection();
			Go(Phase.Confirm, now, 12000, 350);
			ctx.RecordDiagnostic?.Invoke("grip-menu-selected", new { _vendor.NpcId, _vendor.ItemId, count, batch.Received });
			return false;
		}
		if (_phase == Phase.Confirm && prompt)
		{
			if (!DeepDungeonUi.TryGetConfirmationPromptText(yes, out var text, out _)) return false;
			if (!_vendor.MatchesPrompt(text, EnglishDialogue)) return Fail(ctx, "确认框物品或强化消耗不符");
			var button = ((AddonSelectYesno*)yes)->YesButton;
			if (button == null || !button->IsEnabled) return false;
			if (!batch.BeginConfirmation(reserve, count)) return Fail(ctx, "底线或库存校验失败");
			Go(Phase.Receipt, now, 15000, 350);
			if (!DeepDungeonUi.Fire(yes, 0)) return Fail(ctx, "确认结果未知，停止重试");
			ctx.RecordDiagnostic?.Invoke("grip-confirm-sent", new { _vendor.ItemId, count, batch.Received });
		}
		return false;
	}

	private bool Arrive(RunContext ctx, uint npcId)
	{
		var target = NpcInteractionGuard.FindByBaseId(npcId);
		var player = Service.LocalPlayer;
		if (target == null || player == null || !target.IsTargetable)
		{
			StopMovement();
			return false;
		}
		_nav ??= new NavigationHelper(ctx.Navigator);
		var range = NpcInteractionGuard.InteractionRange;
		var decision = _approach.Update(target.Position, player.Position, range.Radius, false, false, false,
			VNav.NavmeshReady(), DateTime.UtcNow, out var reason);
		switch (decision)
		{
			case OutsideApproachDecision.Arrived:
				StopMovement();
				return true;
			case OutsideApproachDecision.UseVNav:
				_nav.Navigate(target.Position, player.Position, range);
				break;
			case OutsideApproachDecision.Stopped:
			case OutsideApproachDecision.Failed:
				Fail(ctx, reason);
				break;
		}
		return false;
	}

	private void Go(Phase next, long now, int timeout, int delay = 0)
	{
		_phase = next;
		_deadline = now + timeout;
		_nextAction = now + delay;
	}

	private bool Fail(RunContext ctx, string reason)
	{
		Service.Log.Warning($"[Grip] phase={_phase} dungeon={_dungeon} verified={Received} reason={reason}");
		_phase = Phase.Done;
		StopMovement();
		ctx.StatusLine = "聚魔柄兑换已停止，" + reason;
		ctx.StatusIsError = true;
		return true;
	}

	private void StopMovement()
	{
		_approach.Reset();
		_nav?.Cancel();
	}

	public void Dispose()
	{
		_approach.Dispose();
		_nav?.Cancel();
	}
}

internal sealed class GripCountSample
{
	private int _value = -1;
	private long _since;
	internal void Reset() => _value = -1;
	internal bool Stable(int count, long now)
	{
		if (count != _value)
		{
			_value = count;
			_since = now;
			return false;
		}
		return now - _since >= 500;
	}
}
