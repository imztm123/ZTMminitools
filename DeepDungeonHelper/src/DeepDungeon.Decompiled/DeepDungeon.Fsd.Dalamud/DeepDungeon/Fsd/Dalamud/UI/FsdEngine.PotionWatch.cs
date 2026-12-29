using System;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal sealed class PotionWatch
{
	private uint _dedicated, _generic;
	private bool _lowDedicated, _lowGeneric;
	private int _empty;
	internal void Reset()
	{
		_empty = 0;
		_lowDedicated = _lowGeneric = false;
	}

	internal (bool Dedicated, bool Generic, bool Stop) Read(FsdSettings s, uint item, int dedicated, int generic)
	{
		if (_dedicated != item || _generic != s.GenericRecoveryPotionItemId)
		{
			Reset();
			_dedicated = item;
			_generic = s.GenericRecoveryPotionItemId;
		}
		bool lowD = s.AutoUseRecoveryPotion && s.WarnDedicatedPotion && dedicated < s.DedicatedPotionMinimum;
		bool lowG = s.AutoUseGenericRecoveryPotion && s.WarnGenericPotion && generic < s.GenericPotionMinimum;
		bool warnD = lowD && !_lowDedicated, warnG = lowG && !_lowGeneric;
		_lowDedicated = lowD;
		_lowGeneric = lowG;
		_empty = s.StopWhenPotionsEmpty && (s.AutoUseRecoveryPotion || s.AutoUseGenericRecoveryPotion)
			&& dedicated == 0 && generic == 0 ? _empty + 1 : 0;
		return (warnD, warnG, _empty == 3);
	}

	internal void Unavailable() => _empty = 0;
}

internal partial class FsdEngine
{
	private readonly PotionWatch _potionWatch = new();
	private long _nextStockRead;

	private static unsafe bool ReadPotionStock(uint dedicated, uint generic, out int special, out int common)
	{
		special = common = 0;
		var inv = InventoryManager.Instance();
		if (inv == null) return false;
		for (int i = 0; i < 4; i++)
		{
			var bag = inv->GetInventoryContainer((InventoryType)((int)InventoryType.Inventory1 + i));
			if (bag == null || !bag->IsLoaded) return false;
		}
		if (!DeepDungeonLootTracker.TryGetItemCount(dedicated, false, out special, out _) ||
			!DeepDungeonLootTracker.TryGetItemCount(generic, false, out int nq, out _) ||
			!DeepDungeonLootTracker.TryGetItemCount(generic, true, out int hq, out _)) return false;
		common = nq + hq;
		return special >= 0 && common >= 0;
	}

	private void CheckPotionStock()
	{
		var s = _configuration;
		if (_ddHost?.FsdActive != true)
		{
			_potionWatch.Reset();
			return;
		}
		if (_dutyState is not { IsInDuty: true, IsTransitioning: false, StateReadFailed: false } ||
			_ddHost.Context?.EntryReadyForDuty != true || Service.LocalPlayer is not { IsDead: false })
		{
			_potionWatch.Unavailable();
			return;
		}
		long now = Environment.TickCount64;
		if (now < _nextStockRead) return;
		_nextStockRead = now + 1000;
		try
		{
			var generic = GenericRecoveryPotionCatalog.GetOption(s.GenericRecoveryPotionItemId);
			if (!DeepDungeonHelper.TryGetRecoveryPotionForCurrentDungeon(out uint id, out _) ||
				!ReadPotionStock(id, generic.ItemId, out int dedicated, out int common))
			{
				_potionWatch.Unavailable();
				return;
			}
			_ddHost.Context?.Metrics?.Potions(id, generic.ItemId, dedicated, common);
            if ((!s.AutoUseGenericRecoveryPotion && !s.AutoUseRecoveryPotion) ||
                !(s.WarnDedicatedPotion || s.WarnGenericPotion || s.StopWhenPotionsEmpty)) { _potionWatch.Reset(); return; }
            var alerts = _potionWatch.Read(s, id, dedicated, common);
			if (alerts.Stop)
			{
				StopFullSelfDelving();
				_farmingError = L10n.Text("专用恢复药和所选通用恢复药均已耗尽，已停止探索。请手动接管。", "Both dungeon and selected general potions ran out. Run stopped. Take over manually.");
				Service.Chat.Print(L10n.Text("[深宫引路人] ", "[DDH] ") + _farmingError);
				return;
			}
			if (alerts.Dedicated)
			{
				string name = id switch { 20309 => L10n.Text("生者秘药", "Sustaining"), 23163 => L10n.Text("天之秘药", "Empyrean"), 38944 => L10n.Text("正统恢复药", "Orthos"), 47102 => L10n.Text("朝圣恢复药", "Pilgrim's"), _ => L10n.Text("专用恢复药", "Dungeon potion") };
				Service.Chat.Print((L10n.English ? $"[DDH] {name} remaining: {dedicated}. Check supplies before continuing." : L10n.Chinese($"[深宫引路人] {name}仅剩 {dedicated} 瓶，请留意后续探索安全。")));
			}
			if (alerts.Generic) Service.Chat.Print((L10n.English ? $"[DDH] {generic.Name} remaining: {common}. Check supplies before continuing." : L10n.Chinese($"[深宫引路人] {generic.Name}仅剩 {common} 瓶，请留意后续探索安全。")));
		}
		catch (Exception ex)
		{
			_potionWatch.Unavailable();
			Service.Log.Warning(ex, "[DDH] 无法核对恢复药库存");
		}
	}

	private void DrawPotionWarnings()
	{
		Section(L10n.Text("恢复药库存提醒", "Potion alerts"));
		var s = _configuration;
		void Row(string label, bool enabled, int minimum, Action<bool> toggle, Action<int> change)
		{
			if (ImGui.Checkbox(label + L10n.Text("低于", " below"), ref enabled)) { toggle(enabled); s.Save(); }
			InlineIfFits(8.8f*Em);
			ImGui.SetNextItemWidth(Em * 3.8f);
			if (ImGui.InputInt(L10n.Text("瓶时提醒##", "left##") + label, ref minimum, 0, 0))
			{
				change(Math.Clamp(minimum, 1, 9999));
				s.Save();
			}
		}
		Row(L10n.Text("专用药", "Dungeon"), s.WarnDedicatedPotion, s.DedicatedPotionMinimum, v => s.WarnDedicatedPotion = v, v => s.DedicatedPotionMinimum = v);
		Row(L10n.Text("通用药", "General"), s.WarnGenericPotion, s.GenericPotionMinimum, v => s.WarnGenericPotion = v, v => s.GenericPotionMinimum = v);
		bool stop = s.StopWhenPotionsEmpty;
		if (ImGui.Checkbox(L10n.Text("两种恢复药耗尽后停止探索", "Stop if both run out"), ref stop))
		{
			s.StopWhenPotionsEmpty = stop;
			s.Save();
		}
		if (ImGui.IsItemHovered()) ImGui.SetTooltip(L10n.Text("仅在开启自动用药时生效。当前深宫专用药和所选通用药均耗尽后停止，不自动退本。", "Requires auto potions. Stops when both selected and dungeon potions run out. Does not leave the duty."));
		if (!s.AutoUseGenericRecoveryPotion && !s.AutoUseRecoveryPotion && (stop || s.WarnGenericPotion || s.WarnDedicatedPotion))
			ImGui.TextWrapped(L10n.Text("未开启自动用药，提醒和停机暂不生效。", "Auto potions off. Alerts and automatic stops inactive."));
	}
}
