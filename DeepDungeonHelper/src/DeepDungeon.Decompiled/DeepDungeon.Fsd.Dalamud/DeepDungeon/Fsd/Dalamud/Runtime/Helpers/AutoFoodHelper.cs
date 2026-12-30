#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game;
using MasterPlayer.MechanicRuntime;
using Item = Lumina.Excel.Sheets.Item;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

internal sealed class AutoFoodHelper
{
	internal const uint WellFed = 48;
	internal readonly record struct Choice(uint Id, bool Hq, string Label);
	private Choice[] _choices = Array.Empty<Choice>();
	private long _refreshAt, _checkAt, _retryAt;

	internal static bool IsFood(uint action, uint status) => action is 844 or 845 && status == WellFed;

	internal static string? Name(uint id)
	{
		if (id == 0 || Service.DataManager.GetExcelSheet<Item>().GetRowOrDefault(id) is not { } item ||
			item.ItemAction.ValueNullable is not { } action || !IsFood(ItemActionCompat.GetActionId(action), action.Data[0]))
			return null;
		return item.Name.ToString();
	}

	internal unsafe Choice[] Choices()
	{
		long now = Environment.TickCount64;
		if (now < _refreshAt) return _choices;
		_refreshAt = now + 1000;
		var inventory = InventoryManager.Instance();
		if (inventory == null) return _choices = Array.Empty<Choice>();
		var totals = new Dictionary<(uint Id, bool Hq), int>();
		for (int i = 0; i < 4; ++i)
		{
			var bag = inventory->GetInventoryContainer((InventoryType)((int)InventoryType.Inventory1 + i));
			if (bag == null || !bag->IsLoaded) return _choices = Array.Empty<Choice>();
			for (int j = 0; j < bag->Size; ++j)
			{
				var slot = bag->GetInventorySlot(j);
				if (slot == null || slot->IsSymbolic || slot->ItemId == 0 || slot->Quantity <= 0 || slot->IsCollectable()) continue;
				var key = (slot->ItemId, slot->IsHighQuality());
				totals[key] = totals.GetValueOrDefault(key) + slot->Quantity;
			}
		}
		var choices = new List<Choice>();
		foreach (var (key, count) in totals)
			if (Name(key.Id) is { } name)
				choices.Add(new(key.Id, key.Hq, $"{name}{(key.Hq ? " HQ" : "")} ×{count}"));
		return _choices = choices.OrderBy(x => x.Label).ToArray();
	}

	internal bool CanEat(long now, bool fed)
	{
		if (fed) _retryAt = 0;
		return !fed && now >= _retryAt;
	}

	internal long DispatchSequence { get; private set; }
	internal void Dispatched(long now)
	{
		_retryAt = now + 15000;
		DispatchSequence++;
	}

	internal string Status { get; private set; } = "";
	private bool Wait(string reason)
	{
		Status = reason;
		return false;
	}

	internal static bool Matches(uint selectedId, bool selectedHq, uint slotId, bool slotHq, int count)
		=> selectedId != 0 && selectedId == slotId && selectedHq == slotHq && count > 0;

	// Food is an inventory interaction. Resolve the exact bag and slot again on the game thread.
	// Never use the cached menu choice as a slot reference or infer success from the native return.
	private unsafe bool UseFromBag(uint id, bool hq, long now)
	{
		var inventory = InventoryManager.Instance();
		var agent = AgentInventoryContext.Instance();
		var actions = ActionManager.Instance();
		if (inventory == null || agent == null || actions == null)
			return Wait(L10n.Text("等待背包就绪", "Waiting for inventory"));
		if (actions->AnimationLock > 0.05f)
			return Wait(L10n.Text("等待动作后摇结束", "Waiting for animation lock"));
		for (int i = 0; i < 4; i++)
		{
			var type = (InventoryType)((int)InventoryType.Inventory1 + i);
			var bag = inventory->GetInventoryContainer(type);
			if (bag == null || !bag->IsLoaded)
				return Wait(L10n.Text("等待背包加载", "Loading inventory"));
			for (int j = 0; j < bag->Size; ++j)
			{
				var slot = bag->GetInventorySlot(j);
				if (slot == null || slot->IsSymbolic || slot->ItemId != id || slot->IsCollectable()
					|| !Matches(id, hq, slot->ItemId, slot->IsHighQuality(), slot->Quantity)) continue;

				Dispatched(now);
				agent->UseItem(slot->GetItemId(), type, (uint)j, 0);
				Status = L10n.Text("已请求使用食物，等待进食效果", "Food requested. Waiting for Well Fed");
				return true;
			}
		}
		return Wait(L10n.Text("未找到所选品质的食物", "Selected quality out of stock"));
	}

	// Food uses its own commit guard, independent of sprint navigation decisions.
	internal static string DelayReason(bool dutyBusy, bool recoveryDispatched, bool interactionProtected)
	{
		if (dutyBusy) return L10n.Text("等待副本切换结束", "Waiting for duty transition");
		if (recoveryDispatched) return L10n.Text("等待恢复药使用结束", "Waiting for potion use");
		if (interactionProtected) return L10n.Text("等待开箱或副本道具交互结束", "Waiting for coffer or duty item interaction");
		return "";
	}

	internal bool Update(FsdSettings settings, in DeepDungeonStateSnapshot state, string delayReason)
	{
		long now = Environment.TickCount64;
		uint id = settings.FoodItemId;
		if (!settings.AutoUseFood || id == 0 || now < _checkAt) return false;
		_checkAt = now + 500;
		if (!state.IsValid || !state.IsInDuty || state.IsTransitioning || !DeepDungeonHelper.IsInDeepDungeon() ||
			Service.LocalPlayer is not { IsDead: false, MaxHp: > 0 } player)
			return Wait(L10n.Text("等待进入深宫", "Waiting for dungeon entry"));
		bool fed = player.StatusList.Any(s => s.StatusId == WellFed);
		if (!CanEat(now, fed)) return Wait(fed ? L10n.Text("已有进食效果", "Well Fed active") : L10n.Text("等待进食效果生效", "Waiting for Well Fed"));
		if (delayReason.Length != 0) return Wait(delayReason);
		if (MechanicExecutionState.ActionsBlocked) return Wait(L10n.Text("等待机制操作结束", "Waiting for mechanics"));
		if (GenericRecoveryPotionHelper.IsBlockedState() || player.IsCasting)
			return Wait(L10n.Text("等待施法或过场结束", "Waiting for cast or cutscene"));
		if (Name(id) == null) return Wait(L10n.Text("请选择有效食物", "Choose valid food"));
		return UseFromBag(id, settings.FoodIsHq, now);
	}
}
