// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Runtime;
using NewFolder3;
using Xunit;

namespace FsdInteractionChecks;

public sealed class Batch12StartupAndCommandsTests
{
	[Fact]
	public void Command_catalog_is_single_source_and_excludes_retired_commands()
	{
		string help = FsdCommandCatalog.BuildHelpText();
		Assert.Contains("/ddh start", help);
		Assert.Contains("/ddh mini", help);
		Assert.Contains("/ddh status", help);
		Assert.Contains("/ddh help", help);
		Assert.Contains("confirm=start-pt-ddh", help);
		Assert.DoesNotContain("FSD", help);
		Assert.DoesNotContain("NewFolder3", help);
		Assert.DoesNotContain("/cc", help);
		Assert.DoesNotContain("/newfolder3", help);
		Assert.DoesNotContain("start-pt-fsd", help);
		Assert.DoesNotContain("reroll-pt", help);
		Assert.DoesNotContain("map-check", help);
		Assert.DoesNotContain("map-freeze", help);
		foreach (string operation in FsdCommandCatalog.KnownOperations)
		{
			Assert.Contains("/ddh " + operation, help);
		}
	}

	[Fact]
	public void Command_dispatcher_rejects_old_forms_unknown_options_and_bad_confirmations()
	{
		int toggles = 0;
		List<string[]> executed = new List<string[]>();
		List<string> chats = new List<string>();
		FsdCommandDispatcher dispatcher = new FsdCommandDispatcher(
			() => toggles++,
			args => executed.Add(args),
			message => chats.Add(message));

		Assert.True(dispatcher.Dispatch(string.Empty));
		Assert.Equal(1, toggles);
		Assert.Empty(executed);

		Assert.False(dispatcher.Dispatch("fsd start"));
		Assert.False(dispatcher.Dispatch("/newfolder3"));
		Assert.False(dispatcher.Dispatch("start bogus=1"));
		Assert.False(dispatcher.Dispatch("status extra"));
		Assert.False(dispatcher.Dispatch("start-pt startFloor=21 confirm=start-pt-fsd"));
		Assert.False(dispatcher.Dispatch("leave confirm=wrong"));
		Assert.False(dispatcher.Dispatch("delete-save slotNumber=1 confirm=wrong"));
		Assert.Empty(executed);
		Assert.Equal(7, chats.Count);
		Assert.Equal(1, toggles);

		Assert.True(dispatcher.Dispatch("start stopAfterFloor=10"));
		Assert.Single(executed);
		Assert.Equal("start", executed[0][0]);
		Assert.True(dispatcher.Dispatch("start-pt startFloor=21 confirm=start-pt-ddh"));
		Assert.Equal(2, executed.Count);
		Assert.True(dispatcher.Dispatch("leave confirm=leave-deep-dungeon"));
		Assert.True(dispatcher.Dispatch("delete-save slotNumber=1 confirm=delete-pt-save-slot"));
		Assert.Equal(4, executed.Count);
	}

	[Fact]
	public void Help_lines_are_short_clean_and_keep_all_commands()
	{
		string[] lines = FsdCommandCatalog.BuildHelpLines();
		Assert.True(lines.Length > 1);
		Assert.All(lines, line => Assert.DoesNotContain("\r", line));
		Assert.Equal(string.Join("\n", lines), FsdCommandCatalog.BuildHelpText());
		foreach (FsdCommandEntry entry in FsdCommandCatalog.Common.Concat(FsdCommandCatalog.AdvancedCommands))
		{
			Assert.Contains(lines, line => line.Contains(entry.Syntax, StringComparison.Ordinal));
		}
	}

	[Fact]
	public void Bare_start_routes_to_resume_only_when_paused_and_has_no_extra_arguments()
	{
		Assert.True(FsdStartCommandRouter.BareStartShouldResume(1, progressionPauseLocked: true));
		Assert.False(FsdStartCommandRouter.BareStartShouldResume(1, progressionPauseLocked: false));
		Assert.False(FsdStartCommandRouter.BareStartShouldResume(2, progressionPauseLocked: true));
	}

	[Fact]
	public void Command_status_chat_text_uses_activity_snapshot_and_has_no_retired_terms()
	{
		FsdActivitySnapshot idleSnapshot = new FsdActivitySnapshot(0L, false, false, null, null, false, FsdActivityKind.Standby, null, null, null, null, null);
		string idle = FsdCommandStatusFormatter.Format(in idleSnapshot);
		Assert.Equal("[深宫引路人] 待命中 · 当前不在深宫内", idle);
		Assert.DoesNotContain("FSD", idle);
		FsdActivitySnapshot runningSnapshot = new FsdActivitySnapshot(1L, true, true, "朝圣交错路", 23, true, FsdActivityKind.AdjustingChestPosition, "普通宝箱", 1.2f, 2, 0.5, null);
		string running = FsdCommandStatusFormatter.Format(in runningSnapshot);
		Assert.Contains("朝圣交错路", running);
		Assert.Contains("第 23 层", running);
		Assert.Contains("调整开箱位置", running);
		Assert.DoesNotContain("FSD", running);
	}

	[Fact]
	public void Startup_policy_messages_distinguish_missing_unknown_and_rotation_states()
	{
		Assert.Null(FsdStartupPolicy.PalantirBlockMessage(loaded: true, queryFailed: false));
		Assert.Equal(FsdStartupPolicy.PalantirMissing, FsdStartupPolicy.PalantirBlockMessage(loaded: false, queryFailed: false));
		Assert.Equal(FsdStartupPolicy.PalantirUnknown, FsdStartupPolicy.PalantirBlockMessage(loaded: false, queryFailed: true));
		Assert.Equal("未检测到 AEAssist4，请确认已安装并启用。", FsdStartupPolicy.RotationMissingMessage("AEAssist4"));
		Assert.Equal("自动输出插件不可用：AEAssist4。", FsdStartupPolicy.RotationUnavailableMessage("AEAssist4"));
		Assert.Equal("自订输出指令不可用，请确认插件已载入。", FsdStartupPolicy.RotationCustomUnavailable);
		Assert.Contains("Navex 和 vnavmesh 尚未就绪", FsdStartupPolicy.VNavReminder);
		var date=Assert.Single(typeof(ProductIdentity).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute),false)
            .Cast<System.Reflection.AssemblyMetadataAttribute>(),a=>a.Key=="ReleaseDate");
        Assert.Equal(date.Value,ProductIdentity.ReleaseDate);
        Assert.True(DateOnly.TryParseExact(ProductIdentity.ReleaseDate,"yyyy-MM-dd",
            System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out _));
		Assert.Null(FsdEngine.ResolveHostReleaseDate(null));
		Assert.Null(FsdEngine.ResolveHostReleaseDate("  "));
		Assert.Equal("2026-12-23", FsdEngine.ResolveHostReleaseDate(" 2026-12-23 "));
	}

	[Fact]
	public void Host_manifest_description_lists_only_common_commands()
	{
		// The console runner may have its own manifest in AppContext.BaseDirectory.
		var host = typeof(NewFolder3.Configuration).Assembly;
		string manifestPath = Path.Combine(Path.GetDirectoryName(host.Location)!, "DeepDungeonHelper.json");
		using JsonDocument document = JsonDocument.Parse(File.ReadAllText(manifestPath));
		Assert.Equal(host.GetName().Version?.ToString(), document.RootElement.GetProperty("AssemblyVersion").GetString());
		Assert.Equal("DeepDungeonHelper", document.RootElement.GetProperty("InternalName").GetString());
		Assert.Equal(typeof(Dalamud.Plugin.IDalamudPluginInterface).Assembly.GetName().Version!.Major,
			document.RootElement.GetProperty("DalamudApiLevel").GetInt32());
		string description = document.RootElement.GetProperty("Description").GetString() ?? string.Empty;
		Assert.Contains("/ddh", description);
		Assert.Contains("/ddh mini", description);
		Assert.Contains("/ddh start", description);
		Assert.Contains("/ddh stop", description);
		Assert.Contains("/ddh status", description);
		Assert.Contains("/ddh help", description);
		Assert.DoesNotContain("start-pt", description);
		Assert.DoesNotContain("delete-save", description);
		Assert.DoesNotContain("/ddh leave", description);
		Assert.DoesNotContain("FSD", description);
		Assert.DoesNotContain("NewFolder3", description);
		Assert.DoesNotContain("/cc", description);
		Assert.DoesNotContain("/newfolder3", description);
	}

	[Fact]
	public void Incident_directory_opens_creates_when_missing_and_reports_failure()
	{
		string root = Path.Combine(Path.GetTempPath(), "ddh-incident-dir-" + Guid.NewGuid().ToString("N"));
		try
		{
			string missing = Path.Combine(root, "new", "Incidents");
			List<string> launched = new List<string>();
			Assert.True(FsdIncidentDirectory.TryOpen(missing, path => launched.Add(path), out string error));
			Assert.True(Directory.Exists(missing));
			Assert.Single(launched);
			Assert.Equal(missing, launched[0]);
			Assert.Equal(string.Empty, error);

			Assert.True(FsdIncidentDirectory.TryOpen(missing, path => launched.Add(path), out error));
			Assert.Equal(2, launched.Count);

			Assert.False(FsdIncidentDirectory.TryOpen(missing, _ => throw new InvalidOperationException("boom"), out error));
			Assert.Contains("打开异常快照目录失败", error);
		}
		finally
		{
			if (Directory.Exists(root))
			{
				Directory.Delete(root, recursive: true);
			}
		}
	}
}
