// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Runtime;

namespace NewFolder3;

internal static class ConfigurationUpgrade
{
	internal static Configuration Load(IDalamudPluginInterface plugin, IPluginLog log, out bool skippedLegacy)
	{
		skippedLegacy = false;
		var file = plugin.ConfigFile;
		if (File.Exists(file.FullName))
		{
			var current = plugin.GetPluginConfig() as Configuration
				?? throw new InvalidDataException("无法读取深宫引路人配置，已保留原文件。");
			current.Initialize(plugin);
			current.Notifications ??= new FsdNotificationSettings();
			return current;
		}

		string previous = Path.Combine(file.DirectoryName!, "NewFolder3.json");
		if (File.Exists(previous))
		{
			// Only this optional import may fall back. Never replace an unreadable current config.
			Configuration imported;
			string stage = "read";
			try
			{
				var json = File.ReadAllText(previous);
				stage = "validate";
				imported = ReadLegacy(json);
				// Mirror the standalone startup checks before persisting the migrated file.
				imported.Fsd.Rotation.NormalizeProvider();
				FsdSettingsValidator.ValidateOrThrow(imported.Fsd);
				imported.Initialize(plugin);
				stage = "save";
				plugin.SavePluginConfig(imported);
			}
			catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException or AccessViolationException))
			{
				// Do not log JSON, paths or parser messages that can contain private settings.
				log.Warning("[DDH startup] NewFolder3.json import failed at {Stage} ({ErrorType}). Original retained, using defaults.",
					stage, ex.GetType().Name);
				skippedLegacy = true;
				return Defaults(plugin);
			}
			log.Information("深宫引路人已导入旧版设置，原配置文件已保留。");
			return imported;
		}
		return Defaults(plugin);
	}

	private static Configuration Defaults(IDalamudPluginInterface plugin)
	{
		var config = new Configuration();
		config.Initialize(plugin);
		return config;
	}

	internal static string FallbackNotice(UiLanguage language) => language switch
	{
		UiLanguage.Traditional => "[深宮引路人] 無法匯入舊設定 NewFolder3.json，已保留原檔。本次使用預設值，請在探索前確認設定。",
		UiLanguage.English => "[DDH] Could not import NewFolder3.json. The original file is unchanged. Please review the default settings before exploring.",
		_ => "[深宫引路人] 旧配置 NewFolder3.json 导入失败，已保留原文件。本次使用默认设置，请在探索前检查设置。"
	};

	// Never resolve old CLR type names from JSON. Only bind the current settings model.
	internal static Configuration ReadLegacy(string json)
	{
		var root = JsonNode.Parse(json) as JsonObject;
		if (root?["Fsd"] is not JsonObject settings)
			throw new InvalidDataException("旧配置缺少探索设置，已保留原文件。");

		if (settings["AutoSprintCustomSkipStatusIds"] is JsonObject list && list["$values"] is JsonArray ids)
			settings["AutoSprintCustomSkipStatusIds"] = ids.DeepClone();

		RemoveTypeHints(root);
		var config = root.Deserialize<Configuration>();
		if (config?.Fsd?.Farming?.Preferences == null || config.Fsd.Rotation == null)
			throw new InvalidDataException("旧配置的探索计划或输出设置无效，已保留原文件。");
		config.Notifications ??= new FsdNotificationSettings();
		return config;
	}

	private static void RemoveTypeHints(JsonNode node)
	{
		if (node is JsonObject obj)
		{
			obj.Remove("$type");
			foreach (var pair in obj) RemoveTypeHints(pair.Value);
		}
		else if (node is JsonArray array)
		{
			foreach (var element in array) RemoveTypeHints(element);
		}
	}
}
