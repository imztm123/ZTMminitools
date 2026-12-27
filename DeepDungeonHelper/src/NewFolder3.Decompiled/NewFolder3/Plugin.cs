// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections.Generic;
using System.IO;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Runtime;
using FFXIVClientStructs.Expansion;
using OmenTools;
using OmenTools.OmenService;

namespace NewFolder3;

public sealed class Plugin : IDalamudPlugin, IDisposable
{
	private readonly IDalamudPluginInterface _pluginInterface;

	private readonly ICommandManager _commandManager;

	private readonly IFramework _framework;

	private readonly Configuration _configuration;

	private readonly WindowSystem _windows = new WindowSystem(ProductIdentity.InternalName);

	private readonly INewFolder3AccessGate _accessGate;

	private readonly CommunityEvidenceCollector? _communityEvidenceCollector;

	private readonly CommunityUsageTelemetryCollector? _usageTelemetryCollector;

	private readonly CommunityLongRunLogCollector? _longRunLogCollector;

	private readonly FsdApplication _application;

	private readonly YAxisAdjustController _yAxis;

	private readonly FsdWindow _window;

	private readonly FsdMiniWindow _miniWindow;

	private readonly FsdWindowModeCoordinator _windowCoordinator;

	private FsdCommandDispatcher? _commandDispatcher;

	private bool _primaryRegistered;
	private bool _disposed;

	public string Name => ProductIdentity.DisplayName;

	public Plugin(IDalamudPluginInterface pluginInterface, ICommandManager commandManager, IFramework framework, IPluginLog pluginLog, IObjectTable objectTable, IPartyList partyList, ISigScanner sigScanner)
	{
		_pluginInterface = pluginInterface ?? throw new ArgumentNullException("pluginInterface");
		_commandManager = commandManager ?? throw new ArgumentNullException("commandManager");
		_framework = framework ?? throw new ArgumentNullException("framework");
		FsdApplication application = null;
		YAxisAdjustController yAxis = null;
		CommunityEvidenceCollector communityEvidenceCollector = null;
		CommunityUsageTelemetryCollector usageTelemetryCollector = null;
		CommunityLongRunLogCollector longRunLogCollector = null;
		bool omenInitialized = false;
		bool nativeInteropInitialized = false;
		bool drawSubscribed = false;
		bool configSubscribed = false;
		bool frameworkSubscribed = false;
		try
		{
			DService.Init(pluginInterface, () => new DServiceInitOptions().Disable<ItemSourceManager>().Disable<LogMessageManager>().Disable<TargetManager>()
				.Disable<UseActionManager>());
			omenInitialized = true;
			nativeInteropInitialized = true;
			ExpansionInterop.Initialize(sigScanner.SearchBase);
			_configuration = ConfigurationUpgrade.Load(pluginInterface, pluginLog);
			DeleteLegacyRejectedUploads(pluginInterface.GetPluginConfigDirectory(), pluginLog);
			_accessGate = NewFolder3BuildProfile.CreateAccessGate(pluginInterface, pluginLog);
			string text = typeof(Plugin).Assembly.GetName().Version?.ToString() ?? throw new InvalidOperationException("Standalone host version is unavailable.");
			NewFolder3BuildCapabilities capabilities = NewFolder3BuildProfile.Capabilities;
			string text2 = null;
			if (capabilities.CommunityEvidenceEndpoint != null || capabilities.UsageTelemetryEndpoint != null || capabilities.LongRunLogEndpoint != null)
			{
				text2 = _configuration.GetOrCreateCommunityEvidenceInstallationToken();
			}
			Uri communityEvidenceEndpoint = capabilities.CommunityEvidenceEndpoint;
			if ((object)communityEvidenceEndpoint != null)
			{
				communityEvidenceCollector = new CommunityEvidenceCollector(pluginInterface.GetPluginConfigDirectory(), text2 ?? throw new InvalidOperationException("Installation token is required for community evidence upload."), communityEvidenceEndpoint, pluginLog);
			}
			Uri usageTelemetryEndpoint = capabilities.UsageTelemetryEndpoint;
			if ((object)usageTelemetryEndpoint != null)
			{
				usageTelemetryCollector = new CommunityUsageTelemetryCollector(pluginInterface.GetPluginConfigDirectory(), text2 ?? throw new InvalidOperationException("Installation token is required for usage telemetry."), text, usageTelemetryEndpoint, pluginLog);
			}
			Uri longRunLogEndpoint = capabilities.LongRunLogEndpoint;
			if ((object)longRunLogEndpoint != null)
			{
				longRunLogCollector = new CommunityLongRunLogCollector(pluginInterface.GetPluginConfigDirectory(), text2 ?? throw new InvalidOperationException("Installation token is required for long-run log upload."), text, longRunLogEndpoint, pluginLog);
			}
			_communityEvidenceCollector = communityEvidenceCollector;
			_usageTelemetryCollector = usageTelemetryCollector;
			_longRunLogCollector = longRunLogCollector;
			object obj;
			if (usageTelemetryCollector == null || longRunLogCollector == null)
			{
				IRunTelemetryObserver runTelemetryObserver = usageTelemetryCollector;
				obj = runTelemetryObserver ?? longRunLogCollector;
			}
			else
			{
				IRunTelemetryObserver runTelemetryObserver = new CompositeRunTelemetryObserver(usageTelemetryCollector, longRunLogCollector);
				obj = runTelemetryObserver;
			}
			IRunTelemetryObserver runTelemetryObserver2 = (IRunTelemetryObserver)obj;
			YAxisAdjustController yAxisController = new YAxisAdjustController(_configuration, objectTable, partyList, pluginLog);
			yAxis = yAxisController;
			_yAxis = yAxisController;
			FixedPartyOffsetBridge.Register(yAxisController.AcquireTemporaryOffsetLease, yAxisController.ReleaseTemporaryZeroOffsetLease);
			application = FsdApplication.CreateStandalone(pluginInterface, _configuration, ProductIdentity.HostIdentity, text, NewFolder3BuildProfile.CreateDetailedMapHostOptions(), () => yAxisController.ActualYOffset, _communityEvidenceCollector, runTelemetryObserver2, _accessGate.TryAuthorizeFsdStart, () => _accessGate.FsdStartDenialNotice, null, yAxisController.BeginTemporaryZeroOffset, yAxisController.EndTemporaryZeroOffset, ProductIdentity.ReleaseDate, _configuration.Notifications, () => _configuration.SaveNotifications());
			_application = application;
			_window = new FsdWindow(_application, _yAxis, () => _windowCoordinator?.ToggleFromMain());
			_miniWindow = new FsdMiniWindow(_application, () => _windowCoordinator?.ToggleFromMini());
			_windowCoordinator = new FsdWindowModeCoordinator(new WindowOpenState(_window), new WindowOpenState(_miniWindow));
			_windows.AddWindow(_window);
			_windows.AddWindow(_miniWindow);
			_commandDispatcher = new FsdCommandDispatcher(() => _windowCoordinator.ToggleMain(), _application.HandleCommand, _application.PrintCommandMessage, _windowCoordinator.ToggleMini);
			_primaryRegistered = _commandManager.AddHandler(ProductIdentity.Command, new CommandInfo(OnCommand)
			{
				HelpMessage = L10n.Text("深宫引路人：/ddh 打开窗口；/ddh help 查看命令。", "Deep Dungeon Helper. Use /ddh to open or /ddh help for commands.")
			});
			if (!_primaryRegistered)
				pluginLog.Warning("命令 /ddh 已被占用，可从插件列表打开深宫引路人。");
			_pluginInterface.UiBuilder.Draw += Draw;
			drawSubscribed = true;
			_pluginInterface.UiBuilder.OpenConfigUi += OpenWindow;
			configSubscribed = true;
			_framework.Update += OnFrameworkUpdate;
			frameworkSubscribed = true;
		}
		catch (Exception item)
		{
			List<Exception> list = new List<Exception>();
			RollBack(() =>
			{
				if (frameworkSubscribed)
				{
					_framework.Update -= OnFrameworkUpdate;
				}
			}, list);
			RollBack(() =>
			{
				if (configSubscribed)
				{
					_pluginInterface.UiBuilder.OpenConfigUi -= OpenWindow;
				}
			}, list);
			RollBack(() =>
			{
				if (drawSubscribed)
				{
					_pluginInterface.UiBuilder.Draw -= Draw;
				}
			}, list);
			RollBack(RemoveCommands, list);
			RollBack(_windows.RemoveAllWindows, list);
			RollBack(() =>
			{
				yAxis?.Dispose();
			}, list);
			RollBack(() =>
			{
				application?.Dispose();
			}, list);
			RollBack(() =>
			{
				communityEvidenceCollector?.Dispose();
			}, list);
			RollBack(() =>
			{
				usageTelemetryCollector?.Dispose();
			}, list);
			RollBack(() =>
			{
				longRunLogCollector?.Dispose();
			}, list);
			RollBack(() =>
			{
				if (nativeInteropInitialized)
				{
					ExpansionInterop.Uninitialize();
				}
			}, list);
			RollBack(() =>
			{
				if (omenInitialized)
				{
					DService.Uninit();
				}
			}, list);
			if (list.Count == 0)
			{
				throw;
			}
			list.Insert(0, item);
			throw new AggregateException("Standalone DDH startup and rollback both failed.", list);
		}
	}

	private static void DeleteLegacyRejectedUploads(string configDirectory, IPluginLog log)
	{
		string[] array = new string[3] { "DetailedMapEvidence", "UsageTelemetry", "LongRunLogs" };
		foreach (string text in array)
		{
			string path = Path.Combine(configDirectory, text, "rejected");
			if (!Directory.Exists(path))
			{
				continue;
			}
			try
			{
				foreach (string item in Directory.EnumerateFiles(path))
				{
					try
					{
						File.Delete(item);
					}
					catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
					{
						log.Warning(ex, "Rejected upload could not be deleted: {FileName}", Path.GetFileName(item));
					}
				}
			}
			catch (Exception ex2) when (ex2 is IOException || ex2 is UnauthorizedAccessException)
			{
				log.Warning(ex2, "Rejected upload directory could not be cleaned: {Spool}", text);
			}
		}
	}

	private static void RollBack(Action action, List<Exception> errors)
	{
		try
		{
			action();
		}
		catch (Exception item)
		{
			errors.Add(item);
		}
	}

	private void Draw()
	{
		_yAxis.DrawOverlay();
		_windows.Draw();
		_application.ClearHiddenRemoteDraft();
		_application.DrawRunSummary();
	}

	private void OnFrameworkUpdate(IFramework framework)
	{
		_yAxis.UpdateTemporaryZeroOffsetSafety(_application.CurrentDeepDungeonState);
		_application.Update(framework);
		_yAxis.Update(_application.CurrentDeepDungeonState);
		_communityEvidenceCollector?.ObserveRunState(_application.IsRunActive, _configuration.Fsd.UseDetailedMap, _application.ActiveDetailedMapReleaseId);
		_usageTelemetryCollector?.ObserveRunState(_application.IsRunActive, _configuration.Fsd.UseDetailedMap, CommunityUsageTelemetryScenarios.MapScenarioIndex(_configuration.Fsd.NecromancerFsdScenarioIndex));
	}

	private void RemoveCommands()
	{
		if (_yAxis != null)
			FixedPartyOffsetBridge.Unregister(_yAxis.AcquireTemporaryOffsetLease, _yAxis.ReleaseTemporaryZeroOffsetLease);
		if (_primaryRegistered) _commandManager.RemoveHandler(ProductIdentity.Command);
	}

	private void OnCommand(string command, string arguments)
	{
		try
		{
			_commandDispatcher?.Dispatch(arguments);
		}
		catch (Exception ex)
		{
			_application.PrintCommandMessage(L10n.Text("命令执行失败：", "Command failed: ") + ex.Message);
		}
	}

	private void OpenWindow()
	{
		if (_windowCoordinator != null)
		{
			_windowCoordinator.OpenMain();
		}
		else
		{
			_window.IsOpen = true;
		}
	}

	public void Dispose()
	{
		if (!_disposed)
		{
			_framework.Update -= OnFrameworkUpdate;
			_pluginInterface.UiBuilder.OpenConfigUi -= OpenWindow;
			_pluginInterface.UiBuilder.Draw -= Draw;
			RemoveCommands();
			_windows.RemoveAllWindows();
			_yAxis.Dispose();
			_application.Dispose();
			_communityEvidenceCollector?.Dispose();
			_usageTelemetryCollector?.Dispose();
			_longRunLogCollector?.Dispose();
			ExpansionInterop.Uninitialize();
			DService.Uninit();
			_disposed = true;
		}
	}
}
