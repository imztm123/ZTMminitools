#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using DeepDungeon.Fsd.Dalamud.Actions;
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
			item.ItemAction.ValueNullable is not { } action || !IsFood(action.Action.RowId, action.Data[0]))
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

	internal void Dispatched(long now) => _retryAt = now + 15000;

	internal bool Update(FsdSettings settings, in DeepDungeonStateSnapshot state)
	{
		long now = Environment.TickCount64;
		uint id = settings.FoodItemId;
		if (!settings.AutoUseFood || id == 0 || now < _checkAt) return false;
		_checkAt = now + 1000;
		if (!state.IsValid || !state.IsInDuty || state.IsTransitioning || !DeepDungeonHelper.IsInDeepDungeon() ||
			MechanicExecutionState.ActionsBlocked || GenericRecoveryPotionHelper.IsBlockedState() ||
			Service.LocalPlayer is not { IsDead: false, MaxHp: > 0, IsCasting: false } player) return false;
		bool hq = settings.FoodIsHq;
		if (!CanEat(now, player.StatusList.Any(s => s.StatusId == WellFed)) || Name(id) == null ||
			!DeepDungeonLootTracker.TryGetItemCount(id, hq, out int count, out _) || count <= 0 ||
			!FsdItemExecutor.IsItemReady(id, hq) || !FsdItemExecutor.UseItem(id, hq)) return false;
		Dispatched(now);
		return true;
	}
}
