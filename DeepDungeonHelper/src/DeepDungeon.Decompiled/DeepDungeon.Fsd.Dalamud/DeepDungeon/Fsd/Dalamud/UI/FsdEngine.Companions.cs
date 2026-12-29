// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Items;
using DeepDungeon.Fsd.Dalamud.moveHelper;
using DeepDungeon.Fsd.Runtime;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
	private static string[] DisplayProviders => L10n.Labels(DisplayProvidersZh, RotationProviderLabelsEn);
	private static readonly string[] DisplayProvidersZh =
		{ "Rotation Solver Reborn", "Wrath Combo", "Prome Rotation", "InsertNameHere3", "AEAssist4", "自定义" };

	private static string ProviderName(FsdRotationProvider provider)
	{
		int i = Array.IndexOf(RotationProviderOptions, provider);
		return i < 0 ? L10n.Text("自定义", "Custom") : DisplayProviders[i];
	}

	public void DrawCompanionSettings()
	{
		using var colors = new GuideTheme.ColorScope();
		DrawCompanions(true);
	}

	private string _navigationReason = "";
	private string _navigationLabel = L10n.Text("原生直线", "Direct");

	private void DrawCompanions(bool includeStock)
	{
		DrawRefreshCompanions();
		if (ImGui.BeginTable("##FsdCompanions", 3, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.BordersInnerH))
		{
			ImGui.TableSetupColumn("##Name", ImGuiTableColumnFlags.WidthStretch, 1f);
			ImGui.TableSetupColumn("##Provider", ImGuiTableColumnFlags.WidthStretch, 1.4f);
			ImGui.TableSetupColumn("##Status", ImGuiTableColumnFlags.WidthFixed, ImGui.CalcTextSize(L10n.Text("无法确认", "Unknown")).X);
			DrawCompanionRow("Palantir", "", _palantirInstalled, _palantirLoaded, _companionCheckFailed);
			string provider = ProviderName(_configuration.Rotation.Provider);
			bool? installed = _configuration.Rotation.Provider switch
			{
				FsdRotationProvider.RotationSolverReborn => (bool?)_rsrInstalled,
				FsdRotationProvider.WrathCombo => _wrathInstalled,
				FsdRotationProvider.PromeRotation => _promeInstalled,
				FsdRotationProvider.InsertNameHere3 => _inh3Installed,
				FsdRotationProvider.AEAssist4 => _aeAssist4Installed,
				_ => null,
			};
			bool? loaded = _configuration.Rotation.Provider switch
			{
				FsdRotationProvider.RotationSolverReborn => (bool?)_rsrLoaded,
				FsdRotationProvider.WrathCombo => _wrathLoaded,
				FsdRotationProvider.PromeRotation => _promeLoaded,
				FsdRotationProvider.InsertNameHere3 => _inh3Loaded,
				FsdRotationProvider.AEAssist4 => _aeAssist4Loaded,
				_ => null,
			};
			if (loaded == true && _configuration.Rotation.Provider == FsdRotationProvider.AEAssist4 && !string.IsNullOrEmpty(_aeAssist4Version))
			{
				provider += " " + _aeAssist4Version;
			}
			DrawCompanionRow(L10n.Text("自动输出", "Rotation"), provider, installed, loaded);
			ImGui.TableNextRow();
			ImGui.TableSetColumnIndex(0);
			ImGui.TextUnformatted(L10n.Text("导航优先级", "Navigation"));
			ImGui.TableSetColumnIndex(1);
			ImGui.TextUnformatted(_navigationLabel);
			ImGui.TableSetColumnIndex(2);
			ImGui.TextUnformatted(_vnavReady ? L10n.Text("就绪", "Ready") : L10n.Text("备用", "Backup"));
			ImGui.EndTable();
		}
		if (_navigationReason.Length != 0) ImGui.TextWrapped(_navigationReason);
		ImGui.Spacing();
		ImGui.Separator();
		ImGui.Spacing();
		ImGui.BeginDisabled(ProgressionPauseLocked);
		DrawRotationSettings();
		ImGui.EndDisabled();
		if (includeStock) DrawPotionStock();
	}

	partial void TraceTwDetection(string phase, bool force);

	private void DrawRefreshCompanions() => RefreshCompanions(force: false);

	private void RefreshCompanions(bool force)
	{
		if (!force && DateTime.UtcNow < _nextCompanionCheck)
		{
			return;
		}
		_nextCompanionCheck = DateTime.UtcNow.AddSeconds(1.0);
		_palantirInstalled = false;
		_palantirLoaded = false;
		_companionCheckFailed = false;
		_wrathInstalled = (_wrathLoaded = (_rsrInstalled = (_rsrLoaded = (_promeInstalled = (_promeLoaded = (_inh3Installed = (_inh3Loaded = (_aeAssist4Installed = (_aeAssist4Loaded = false)))))))));
		_aeAssist4Version = string.Empty;
		try
		{
			foreach (IExposedPlugin installedPlugin in Service.PluginInterface.InstalledPlugins)
			{
				bool loaded = installedPlugin.IsLoaded;
				if (Matches(installedPlugin.InternalName, "Palantir"))
				{
					_palantirInstalled = true;
					_palantirLoaded |= loaded;
				}
				if (MatchesRotationProvider(FsdRotationProvider.WrathCombo, installedPlugin.InternalName))
				{
					_wrathInstalled = true;
					_wrathLoaded |= loaded;
				}
				if (MatchesRotationProvider(FsdRotationProvider.RotationSolverReborn, installedPlugin.InternalName))
				{
					_rsrInstalled = true;
					_rsrLoaded |= loaded;
				}
				if (MatchesRotationProvider(FsdRotationProvider.PromeRotation, installedPlugin.InternalName))
				{
					_promeInstalled = true;
					_promeLoaded |= loaded;
				}
				if (MatchesRotationProvider(FsdRotationProvider.InsertNameHere3, installedPlugin.InternalName))
				{
					_inh3Installed = true;
					_inh3Loaded |= loaded;
				}
				if (MatchesRotationProvider(FsdRotationProvider.AEAssist4, installedPlugin.InternalName))
				{
					_aeAssist4Installed = true;
					_aeAssist4Loaded |= loaded;
					_aeAssist4Version = installedPlugin.Version?.ToString() ?? string.Empty;
				}
			}
		}
		catch (Exception ex)
		{
			_companionCheckFailed = true;
			_palantirLoaded = false;
			Service.Log.Warning($"[FsdEngine] Companion plugin query failed: {ex.Message}");
		}
		try
		{
			string previous = _navigationReason;
			(_navigationLabel, _vnavReady, _navigationReason) = VNav.Inspect();
			if (previous != _navigationReason)
				Service.Log.Debug($"[DDH/Nav] provider={_navigationLabel} reason={_navigationReason}");
		}
		catch
		{
			_vnavReady = false;
			_navigationReason = L10n.Text("无法读取导航插件状态。", "Could not read navigation status.");
		}
		try
		{
			_rotationPreflightError = TryValidateRotationCore(out string rotationError) ? string.Empty : rotationError;
		}
		catch
		{
			_rotationPreflightError = L10n.Text("自动输出状态暂时无法确认，请稍后重试。", "Cannot detect rotation status. Try again later.");
		}
		TraceTwDetection("refresh", force);
	}

	private uint _stockGenericId;
	private int? _stockGenericCount;

	private void RefreshPotionStock(bool force = false)
	{
		if (!force && _stockGenericId == _configuration.GenericRecoveryPotionItemId && DateTime.UtcNow < _nextPotionStockCheck)
		{
			return;
		}
		_stockGenericId = _configuration.GenericRecoveryPotionItemId;
		_stockGenericCount = Service.LocalPlayer != null &&
			DeepDungeonLootTracker.TryGetItemCount(_stockGenericId, false, out int nq, out _) &&
			DeepDungeonLootTracker.TryGetItemCount(_stockGenericId, true, out int hq, out _) ? nq + hq : null;
		_nextPotionStockCheck = DateTime.UtcNow.AddSeconds(1.0);
		for (int i = 0; i < DungeonCatalog.All.Length; i++)
		{
			DungeonData dungeonData = DungeonCatalog.All[i];
			ItemInfo orRegister = ItemManager.GetOrRegister(dungeonData.RecoveryPotionItemId);
			_recoveryPotionNames[i] = (orRegister.IsValid ? orRegister.Name : dungeonData.RecoveryPotionName);
			_recoveryPotionCounts[i] = ((Service.LocalPlayer != null && DeepDungeonLootTracker.TryGetItemCount(dungeonData.RecoveryPotionItemId, out int count, out string _)) ? new int?(count) : ((int?)null));
		}
	}

	private void DrawPotionStock()
	{
		RefreshPotionStock();
		Section(L10n.Text("恢复药库存", "Potion stock"));
		if (!ImGui.BeginTable("##FsdRecoveryPotions", 2, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg))
		{
			return;
		}
		ImGui.TableSetupColumn("##Potion", ImGuiTableColumnFlags.WidthStretch);
		ImGui.TableSetupColumn("##Count", ImGuiTableColumnFlags.WidthFixed, ImGui.CalcTextSize("9999").X);
		for (int j = 0; j < _recoveryPotionCounts.Length; j++)
		{
			ImGui.TableNextRow();
			ImGui.TableSetColumnIndex(0);
			var item = ItemManager.GetOrRegister(DungeonCatalog.All[j].RecoveryPotionItemId);
			DrawIcon(item.Icon);
			ImGui.AlignTextToFramePadding();
			ImGui.TextUnformatted(item.IsValid ? _recoveryPotionNames[j] : DungeonCatalog.All[j].RecoveryPotionItemId switch
			{
				20309 => L10n.Text("生者秘药", "Sustaining"),
				23163 => L10n.Text("天之秘药", "Empyrean"),
				38944 => L10n.Text("正统恢复药", "Orthos"),
				47102 => L10n.Text("朝圣恢复药", "Pilgrim's"),
				_ => _recoveryPotionNames[j]
			});
			ImGui.TableSetColumnIndex(1);
			ImGui.AlignTextToFramePadding();
			int? num = _recoveryPotionCounts[j];
			if (num.HasValue)
			{
				int valueOrDefault = num.GetValueOrDefault();
				if (valueOrDefault < (_configuration.WarnDedicatedPotion ? _configuration.DedicatedPotionMinimum : 20))
				{
					ImGui.TextColored(ErrorText, valueOrDefault.ToString());
				}
				else
				{
					ImGui.TextUnformatted(valueOrDefault.ToString());
				}
			}
			else
			{
				ImGui.TextUnformatted("-");
			}
		}
		ImGui.TableNextRow();
		ImGui.TableSetColumnIndex(0);
		DrawIcon(ItemManager.GetOrRegister(_stockGenericId).Icon);
		ImGui.AlignTextToFramePadding();
		ImGui.TextUnformatted(GenericRecoveryPotionCatalog.GetOption(_stockGenericId).Name + L10n.Text("（含 HQ）", "(incl. HQ)"));
		ImGui.TableSetColumnIndex(1);
		ImGui.AlignTextToFramePadding();
		ImGui.TextColored(_stockGenericCount < (_configuration.WarnGenericPotion ? _configuration.GenericPotionMinimum : 20)
			? ErrorText : Ivory, _stockGenericCount?.ToString() ?? "-");
		ImGui.EndTable();
	}

	private void DrawRotationSettings()
	{
		FsdRotationSettings rotation = _configuration.Rotation;
		ImGui.Text(L10n.Text("自动输出", "Rotation"));
		int currentItem = Array.IndexOf(RotationProviderOptions, rotation.Provider);
		ImGui.SetNextItemWidth(ImGui.GetFontSize() * 18f);
		if (ImGui.Combo("##FsdRotationProvider", ref currentItem, DisplayProviders, DisplayProviders.Length))
		{
			rotation.Provider = RotationProviderOptions[currentItem];
			_configuration.Save();
			_nextCompanionCheck = default(DateTime);
		}
		if (rotation.Provider == FsdRotationProvider.Custom)
		{
			string on = rotation.CustomEnableCommand ?? string.Empty;
			string off = rotation.CustomDisableCommand ?? string.Empty;
			if (DrawCustomCompanionCommands("FsdRotation", ref on, ref off))
			{
				rotation.CustomEnableCommand = on;
				rotation.CustomDisableCommand = off;
				_configuration.Save();
				_nextCompanionCheck = default(DateTime);
			}
		}
		FsdRotationProvider? failedProvider = _rotationControl.FailedProvider;
		if (failedProvider.HasValue)
		{
			FsdRotationProvider valueOrDefault = failedProvider.GetValueOrDefault();
			Vector4 col = ErrorText;
			ImU8String text = new ImU8String(5, 2);
			text.AppendLiteral(L10n.Text("无法", "Cannot "));
			text.AppendFormatted(_rotationControl.DesiredEnabled ? L10n.Text("启用", "Enable") : L10n.Text("关闭", "Disable"));
			text.AppendLiteral(L10n.Text("输出：", "Rotation "));
			text.AppendFormatted(ProviderName(valueOrDefault));
			ImGui.TextColored(in col, text);
		}
	}

	private static bool DrawCustomCompanionCommands(string id, ref string on, ref string off)
	{
		int num;
		if (ImGui.GetContentRegionAvail().X >= ImGui.GetFontSize() * 32f)
		{
			ImU8String strId = new ImU8String(10, 1);
			strId.AppendLiteral("##");
			strId.AppendFormatted(id);
			strId.AppendLiteral("Commands");
			num = (ImGui.BeginTable(strId, 2, ImGuiTableFlags.SizingStretchSame) ? 1 : 0);
		}
		else
		{
			num = 0;
		}
		bool flag = (byte)num != 0;
		if (flag)
		{
			ImGui.TableNextRow();
			ImGui.TableSetColumnIndex(0);
		}
		ImGui.Text(L10n.Text("启用指令", "Enable command"));
		ImGui.SetNextItemWidth(-1f);
		ImU8String label = new ImU8String(8, 1);
		label.AppendLiteral("##");
		label.AppendFormatted(id);
		label.AppendLiteral("Enable");
		bool flag2 = ImGui.InputText(label, ref on, 500);
		if (flag)
		{
			ImGui.TableSetColumnIndex(1);
		}
		ImGui.Text(L10n.Text("关闭指令", "Disable command"));
		ImGui.SetNextItemWidth(-1f);
		ImU8String label2 = new ImU8String(9, 1);
		label2.AppendLiteral("##");
		label2.AppendFormatted(id);
		label2.AppendLiteral("Disable");
		bool result = flag2 | ImGui.InputText(label2, ref off, 500);
		if (flag)
		{
			ImGui.EndTable();
		}
		return result;
	}

	private static void DrawCompanionRow(string name, string provider, bool? installed, bool? loaded = null, bool queryFailed = false)
	{
		ImGui.TableNextRow();
		ImGui.TableSetColumnIndex(0);
		ImGui.TextUnformatted(name);
		ImGui.TableSetColumnIndex(1);
		ImGui.TextUnformatted(provider);
		ImGui.TableSetColumnIndex(2);
		if (queryFailed)
		{
			ImGui.TextColored(WarningText, L10n.Text("无法确认", "Unknown"));
		}
		else if (loaded.HasValue)
		{
			bool isLoaded = loaded.Value;
			string status = isLoaded ? L10n.Text("已启用", "Enabled") : (installed == true ? L10n.Text("未启用", "Disabled") : L10n.Text("未安装", "Missing"));
			ImGui.TextColored(isLoaded ? SuccessText : ErrorText, status);
		}
		else if (installed.HasValue)
		{
			ImGui.TextColored(installed.Value ? SuccessText : ErrorText, installed.Value ? L10n.Text("已安装", "Installed") : L10n.Text("未安装", "Missing"));
		}
		else
		{
			ImGui.TextUnformatted("-");
		}
	}
}
