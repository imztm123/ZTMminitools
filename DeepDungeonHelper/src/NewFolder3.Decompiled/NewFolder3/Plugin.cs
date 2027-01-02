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

#if DDH_GLOBAL
public sealed class GlobalEntry(IDalamudPluginInterface pi, ICommandManager commands, IFramework framework,
    IPluginLog log, IObjectTable objects, IPartyList party, ISigScanner scanner, IDataManager data) : IAsyncDalamudPlugin
{
    private Plugin? host;
    private bool initialized;

    public async System.Threading.Tasks.Task LoadAsync(System.Threading.CancellationToken token)
    {
        Plugin.LogDependencies(log, data);
        token.ThrowIfCancellationRequested();
        // DR 2.3.3.1 schedules service work on the game thread and owns Expansion's lifetime.
        log.Information("[DDH startup] DService.InitAsync begin (includes ExpansionInterop.Init)");
        await DService.InitAsync(pi, new Type[] { typeof(ItemSourceManager), typeof(LogMessageManager),
            typeof(TargetManager), typeof(UseActionManager) }, token).ConfigureAwait(false);
        initialized = true;
        try
        {
            if (!DService.IsInitialized) throw new InvalidOperationException("OmenTools did not initialize.");
            log.Information("[DDH startup] DService.InitAsync returned. Check OmenTools for unresolved methods.");
            token.ThrowIfCancellationRequested();
            await framework.RunOnFrameworkThread(() =>
            {
                token.ThrowIfCancellationRequested();
                host = new Plugin(pi, commands, framework, log, objects, party, scanner, data);
            }).ConfigureAwait(false);
            log.Information("[DDH startup] Global DR candidate ready");
        }
        catch
        {
            await DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async System.Threading.Tasks.ValueTask DisposeAsync()
    {
        if (!initialized) return;
        initialized = false;
        try
        {
            if (host != null) await framework.RunOnFrameworkThread(host.Dispose).ConfigureAwait(false);
        }
        finally
        {
            await DService.UninitAsync().ConfigureAwait(false);
        }
    }
}

public sealed class Plugin : IDisposable
#else
public sealed class Plugin : IDalamudPlugin, IDisposable
#endif
{
	private readonly IDalamudPluginInterface _pluginInterface;

	private readonly ICommandManager _commandManager;

	private readonly IFramework _framework;

	private readonly IObjectTable _objectTable;
	private bool _legacyNoticePending;

	private readonly Configuration _configuration;

	private readonly WindowSystem _windows = new WindowSystem(ProductIdentity.InternalName);

	private readonly INewFolder3AccessGate _accessGate;

	private readonly CommunityEvidenceCollector? _communityEvidenceCollector;

	private readonly CommunityUsageTelemetryCollector? _usageTelemetryCollector;

	private readonly CommunityLongRunLogCollector? _longRunLogCollector;

	private readonly FsdApplication _application;

	private readonly YAxisAdjustController _yAxis;
	private readonly GuideShortcuts _shortcuts;
	private readonly ScreenshotMode _screenshotMode;
	private readonly ScreenshotControls _screenshots;

	private readonly FsdWindow _window;

	private readonly FsdMiniWindow _miniWindow;

	private readonly FsdWindowModeCoordinator _windowCoordinator;

	private FsdCommandDispatcher? _commandDispatcher;

	private bool _primaryRegistered;
	private bool _disposed;

	public string Name => ProductIdentity.DisplayName;

    internal static void LogDependencies(IPluginLog pluginLog, IDataManager gameData)
    {
            var runtime = typeof(IDalamudPluginInterface).Assembly.GetName().Version;
            var game = gameData.GameData.Repositories.TryGetValue("ffxiv",out var repo) ? repo.Version : "unknown";
#if DDH_TW
            const string region = "TW";
#elif DDH_GLOBAL
            const string region = "Global";
#else
            const string region = "CN";
#endif
            pluginLog.Information($"[DDH startup] region={region} api={runtime?.Major} Dalamud={runtime} game={game}");
            foreach (var lib in new[] { typeof(DService).Assembly, typeof(ExpansionInterop).Assembly })
            {
                string hash = "unavailable";
                try
                {
                    if (File.Exists(lib.Location))
                    {
                        using var stream = File.OpenRead(lib.Location);
                        hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
                    }
                }
                catch (IOException ex) { pluginLog.Warning($"[DDH startup] hashing {lib.GetName().Name}: {ex.Message}"); }
                catch (UnauthorizedAccessException ex) { pluginLog.Warning($"[DDH startup] hashing {lib.GetName().Name}: {ex.Message}"); }
                pluginLog.Information($"[DDH startup] {lib.GetName()} SHA256={hash}");
            }
    }

	public Plugin(IDalamudPluginInterface pluginInterface, ICommandManager commandManager, IFramework framework, IPluginLog pluginLog, IObjectTable objectTable, IPartyList partyList, ISigScanner sigScanner, IDataManager gameData)
	{
		_pluginInterface = pluginInterface ?? throw new ArgumentNullException("pluginInterface");
		_commandManager = commandManager ?? throw new ArgumentNullException("commandManager");
		_framework = framework ?? throw new ArgumentNullException("framework");
		_objectTable = objectTable;
		FsdApplication application = null;
		YAxisAdjustController yAxis = null;
		CommunityEvidenceCollector communityEvidenceCollector = null;
		CommunityUsageTelemetryCollector usageTelemetryCollector = null;
		CommunityLongRunLogCollector longRunLogCollector = null;
#if !DDH_GLOBAL
		bool omenInitialized = false;
		bool nativeInteropInitialized = false;
#endif
		bool drawSubscribed = false;
		bool configSubscribed = false;
		bool frameworkSubscribed = false;
		try
		{
#if !DDH_GLOBAL
            LogDependencies(pluginLog, gameData);
            pluginLog.Information("[DDH startup] DService.Init begin");
			DService.Init(pluginInterface, () => new DServiceInitOptions().Disable<ItemSourceManager>().Disable<LogMessageManager>().Disable<TargetManager>()
				.Disable<UseActionManager>());
            pluginLog.Information("[DDH startup] DService.Init returned, ExpansionInterop.Initialize begin");
			omenInitialized = true;
			nativeInteropInitialized = true;
			ExpansionInterop.Initialize(sigScanner.SearchBase);
            pluginLog.Information("[DDH startup] ExpansionInterop.Initialize returned");
#endif
			_configuration = ConfigurationUpgrade.Load(pluginInterface, pluginLog, out _legacyNoticePending);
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
			YAxisAdjustController yAxisController = new YAxisAdjustController(_configuration, objectTable, partyList, pluginLog, () => application?.HeightOffsetAllowed == true);
			yAxis = yAxisController;
			_yAxis = yAxisController;
			FixedPartyOffsetBridge.Register(yAxisController.AcquireTemporaryOffsetLease, yAxisController.ReleaseTemporaryZeroOffsetLease);
			application = FsdApplication.CreateStandalone(pluginInterface, _configuration, ProductIdentity.HostIdentity, text, NewFolder3BuildProfile.CreateDetailedMapHostOptions(), () => yAxisController.ActualYOffset, _communityEvidenceCollector, runTelemetryObserver2, _accessGate.TryAuthorizeFsdStart, () => _accessGate.FsdStartDenialNotice, null, yAxisController.BeginTemporaryZeroOffset, yAxisController.EndTemporaryZeroOffset, ProductIdentity.ReleaseDate, _configuration.Notifications, () => _configuration.SaveNotifications());
			_application = application;
			application.WriteTwStartupDiagnostics(pluginLog, gameData);
			_shortcuts = new GuideShortcuts(_configuration);
            _application.SetManualBindingDrawer(()=>_shortcuts.DrawBinding(GuideShortcut.Manual));
			_screenshotMode = ScreenshotMode.Create(pluginInterface, pluginLog);
			_screenshots = new ScreenshotControls(_screenshotMode, _shortcuts);
			_window = new FsdWindow(_application, _yAxis, _shortcuts, _screenshots, () => _windowCoordinator?.ToggleFromMain());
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
			RollBack(() => _screenshotMode?.Dispose(), list);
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
#if !DDH_GLOBAL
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
#endif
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
		if (_application.DrawLauncher(_screenshotMode.Enabled)) _windowCoordinator.ToggleMain();
		_yAxis.DrawOverlay();
		_windows.Draw();
		_application.ClearHiddenRemoteDraft();
		_application.DrawRunSummary();
		_application.DrawStartupReport(_configuration.AutoYAxisAdjustment, _yAxis.PartyOffsetDisabled,
			_yAxis.GroundedByRole, _yAxis.ActualYOffset);
		switch (_shortcuts.Poll(_application.CanToggleManual,_yAxis.HeightShortcutAllowed))
		{
            case GuideShortcut.Manual: _application.ToggleManualControl(); break;
			case GuideShortcut.Height: _yAxis.ApplyHeightShortcut(); break;
			case GuideShortcut.Screenshot: _screenshots.Toggle(); break;
		}
		_screenshots.DrawNotice();
	}

	private void OnFrameworkUpdate(IFramework framework)
	{
		// The plugin can load at the title screen, before local chat is visible.
		if (_legacyNoticePending && _objectTable.LocalPlayer != null)
		{
			_legacyNoticePending = false;
			_application.PrintCommandMessage(ConfigurationUpgrade.FallbackNotice(L10n.Current));
		}
        _shortcuts.SetScopes(_application.CanToggleManual,_yAxis.HeightShortcutAllowed);
		_shortcuts.GameInput();
		_screenshotMode.Update();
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
			_screenshotMode.Dispose();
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
#if !DDH_GLOBAL
			ExpansionInterop.Uninitialize();
			DService.Uninit();
#endif
			_disposed = true;
		}
	}
}
