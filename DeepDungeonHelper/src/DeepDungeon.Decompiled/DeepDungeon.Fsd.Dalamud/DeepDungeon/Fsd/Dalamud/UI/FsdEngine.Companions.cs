// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Items;
using DeepDungeon.Fsd.Runtime;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
	private static readonly string[] DisplayProviders =
		{ "Rotation Solver Reborn", "Wrath Combo", "Prome Rotation", "InsertNameHere3", "AEAssist4", "自定义" };

	private static string ProviderName(FsdRotationProvider provider)
	{
		int i = Array.IndexOf(RotationProviderOptions, provider);
		return i < 0 ? "自定义" : DisplayProviders[i];
	}

	public void DrawCompanionSettings() => DrawCompanions(true);

	private void DrawCompanions(bool includeStock)
	{
		DrawRefreshCompanions();
		if (ImGui.BeginTable("##FsdCompanions", 3, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.BordersInnerH))
		{
			ImGui.TableSetupColumn("##Name", ImGuiTableColumnFlags.WidthStretch, 1f);
			ImGui.TableSetupColumn("##Provider", ImGuiTableColumnFlags.WidthStretch, 1.4f);
			ImGui.TableSetupColumn("##Status", ImGuiTableColumnFlags.WidthFixed, ImGui.CalcTextSize("未安装").X);
			DrawCompanionRow("Palantir", "", _palantirInstalled);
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
			if (installed == true && _configuration.Rotation.Provider == FsdRotationProvider.AEAssist4 && !string.IsNullOrEmpty(_aeAssist4Version))
			{
				provider += " " + _aeAssist4Version;
			}
			DrawCompanionRow("自动输出", provider, installed);
			ImGui.EndTable();
		}
		ImGui.Spacing();
		ImGui.Separator();
		ImGui.Spacing();
		ImGui.BeginDisabled(ProgressionPauseLocked);
		DrawRotationSettings();
		ImGui.EndDisabled();
		if (includeStock) DrawPotionStock();
	}

	private void DrawRefreshCompanions()
	{
		if (DateTime.UtcNow >= _nextCompanionCheck)
		{
			_nextCompanionCheck = DateTime.UtcNow.AddSeconds(1.0);
			_palantirInstalled = false;
			_wrathInstalled = (_rsrInstalled = (_promeInstalled = (_inh3Installed = false)));
			_aeAssist4Installed = false;
			_aeAssist4Version = string.Empty;
			foreach (IExposedPlugin installedPlugin in Service.PluginInterface.InstalledPlugins)
			{
				_palantirInstalled |= Matches(installedPlugin.InternalName, "Palantir");
				_wrathInstalled |= MatchesRotationProvider(FsdRotationProvider.WrathCombo, installedPlugin.InternalName);
				_rsrInstalled |= MatchesRotationProvider(FsdRotationProvider.RotationSolverReborn, installedPlugin.InternalName);
				_promeInstalled |= MatchesRotationProvider(FsdRotationProvider.PromeRotation, installedPlugin.InternalName);
				_inh3Installed |= MatchesRotationProvider(FsdRotationProvider.InsertNameHere3, installedPlugin.InternalName);
				if (MatchesRotationProvider(FsdRotationProvider.AEAssist4, installedPlugin.InternalName))
				{
					_aeAssist4Installed = true;
					_aeAssist4Version = installedPlugin.Version?.ToString() ?? string.Empty;
				}
			}
			for (int i = 0; i < DungeonCatalog.All.Length; i++)
			{
				DungeonData dungeonData = DungeonCatalog.All[i];
				ItemInfo orRegister = ItemManager.GetOrRegister(dungeonData.RecoveryPotionItemId);
				_recoveryPotionNames[i] = (orRegister.IsValid ? orRegister.Name : dungeonData.RecoveryPotionName);
				_recoveryPotionCounts[i] = ((Service.LocalPlayer != null && DeepDungeonLootTracker.TryGetItemCount(dungeonData.RecoveryPotionItemId, out int count, out string _)) ? new int?(count) : ((int?)null));
			}
		}
	}

	private void DrawPotionStock()
	{
		Section("恢复药库存");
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
				20309 => "生者秘药",
				23163 => "天之秘药",
				38944 => "正统恢复药",
				47102 => "朝圣恢复药",
				_ => _recoveryPotionNames[j]
			});
			ImGui.TableSetColumnIndex(1);
			ImGui.AlignTextToFramePadding();
			int? num = _recoveryPotionCounts[j];
			if (num.HasValue)
			{
				int valueOrDefault = num.GetValueOrDefault();
				if (valueOrDefault < 20)
				{
					ImGui.TextColored(new Vector4(0.95f, 0.45f, 0.45f, 1f), valueOrDefault.ToString());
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
		ImGui.EndTable();
	}

	private void DrawRotationSettings()
	{
		FsdRotationSettings rotation = _configuration.Rotation;
		ImGui.Text("自动输出");
		int currentItem = Array.IndexOf(RotationProviderOptions, rotation.Provider);
		ImGui.SetNextItemWidth(ImGui.GetFontSize() * 18f);
		if (ImGui.Combo("##FsdRotationProvider", ref currentItem, DisplayProviders, DisplayProviders.Length))
		{
			rotation.Provider = RotationProviderOptions[currentItem];
			_configuration.Save();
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
			}
		}
		FsdRotationProvider? failedProvider = _rotationControl.FailedProvider;
		if (failedProvider.HasValue)
		{
			FsdRotationProvider valueOrDefault = failedProvider.GetValueOrDefault();
			Vector4 col = new Vector4(0.95f, 0.45f, 0.45f, 1f);
			ImU8String text = new ImU8String(5, 2);
			text.AppendLiteral("无法");
			text.AppendFormatted(_rotationControl.DesiredEnabled ? "启用" : "关闭");
			text.AppendLiteral("输出：");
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
		ImGui.Text("启用指令");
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
		ImGui.Text("关闭指令");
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

	private static void DrawCompanionRow(string name, string provider, bool? installed)
	{
		ImGui.TableNextRow();
		ImGui.TableSetColumnIndex(0);
		ImGui.TextUnformatted(name);
		ImGui.TableSetColumnIndex(1);
		ImGui.TextUnformatted(provider);
		ImGui.TableSetColumnIndex(2);
		if (installed.HasValue)
		{
			ImGui.TextColored(installed.Value ? new Vector4(0.45f, 0.85f, 0.6f, 1f) : new Vector4(0.95f, 0.45f, 0.45f, 1f), installed.Value ? "已安装" : "未安装");
		}
		else
		{
			ImGui.TextUnformatted("-");
		}
	}
}
