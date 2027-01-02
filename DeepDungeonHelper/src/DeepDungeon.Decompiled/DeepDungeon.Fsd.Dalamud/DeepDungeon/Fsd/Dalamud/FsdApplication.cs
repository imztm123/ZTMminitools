// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Encounter;
using DeepDungeon.Fsd.Dalamud.Map;
using DeepDungeon.Fsd.Dalamud.Movement;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Runtime;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud;

public sealed class FsdApplication : IFsdApplication, IDisposable
{
	private LosDebugOverlay? _losDebug;

	private readonly IEncounterSource _encounters;

	private EncounterMechanicHost? _ownedEncounter;

	private readonly SpinningMob _spin = new SpinningMob();

	private readonly string _hostIdentity;

	private readonly string _hostVersion;

	private readonly DetailedMapHostOptions _detailedMapHostOptions;

	private readonly FsdSettings _settings;

	private readonly FsdExecutionLease _lease;

	private readonly FsdEngine _module;

	private readonly Func<float> _playerYOffsetProvider;

	private readonly Action? _beginTemporaryZeroOffset;

	private readonly Action? _endTemporaryZeroOffset;

	private readonly FsdFacadeLifecycle _lifecycle = new FsdFacadeLifecycle();

	public SpinningMob BossSpin => _spin;

	public FsdSettings Settings => _settings;

	public bool IsRunActive => _module.IsRunActive;

	public void WriteTwStartupDiagnostics(IPluginLog log, IDataManager data)
	{
		try
		{
			TwStartupDiagnostics.Write(_module, log, data);
		}
		catch (Exception ex)
		{
			try { log.Warning("[DDH startup][TW-Diag] diagnostics outer failure: " + ex.Message); } catch { }
		}
	}

	public string? ActiveDetailedMapReleaseId => _module.ActiveDetailedMapReleaseId;

	public DeepDungeonStateSnapshot CurrentDeepDungeonState => _module.CurrentDeepDungeonState;

	public bool HeightOffsetAllowed => _module.HeightOffsetAllowed;

	public void HandleCommand(string[] args)
	{
		string text = "help";
		try
		{
			ArgumentNullException.ThrowIfNull(args, "args");
			if (args.Length != 0)
			{
				if (string.IsNullOrWhiteSpace(args[0]))
				{
					throw new ArgumentException("命令操作不能为空。请使用 /ddh help 查看帮助。");
				}
				text = args[0].ToLowerInvariant();
			}
			ThrowIfDisposed();
			object result;
			switch (text)
			{
			case "help":
				ReadCommandOptions(args, null);
				result = new
				{
					ok = true,
					commands = FsdCommandCatalog.CommandLines,
					diagnosticFloors = "stopAfterFloor 必须为十层边界；startFloor 必须为十层组起点。现有启动与存档校验继续生效。"
				};
				break;
			case "status":
				ReadCommandOptions(args, null);
				result = Snapshot();
				break;
			case "start":
				result = HandleStartCommand(args);
				break;
			case "reroll-pt":
			case "map-check":
			case "map-freeze":
				result = new
				{
					ok = false,
					error = "debug probe commands removed"
				};
				break;
			case "stop":
				ReadCommandOptions(args, null);
				result = Stop();
				break;
			case "terrain-capture":
				result = (FloorMapSource.Live ?? throw new InvalidOperationException("此构建仅使用内建底图。")).Configure(ReadCommandOptions(args, null, "compiler", "sqpack", "output", "enabled"));
				break;
			case "terrain-export":
			{
				ReadCommandOptions(args, null);
				ILiveFloorMaps liveFloorMaps = FloorMapSource.Live ?? throw new InvalidOperationException("此构建仅使用内建底图。");
				liveFloorMaps.UpdateExportStatus();
				if (!liveFloorMaps.Exporting)
				{
					liveFloorMaps.Export();
				}
				result = new
				{
					ok = true,
					status = liveFloorMaps.ExportStatus
				};
				break;
			}
			case "nav-debug":
			{
				if (ReadCommandOptions(args, "goto", "goto").TryGetValue("goto", out string value2) && value2 != null)
				{
					if (value2.Equals("stop", StringComparison.OrdinalIgnoreCase))
					{
						NavDebug.StopGoto("stopped");
						result = new
						{
							ok = true,
							navgoto = "stopped"
						};
						break;
					}
					string[] array = value2.Split(',');
					if (array.Length != 2 || !float.TryParse(array[0], out var result2) || !float.TryParse(array[1], out var result3))
					{
						throw new ArgumentException("goto must be x,z or stop.");
					}
					result = new
					{
						ok = true,
						navgoto = NavDebug.StartGoto(new Vector3(result2, 0f, result3))
					};
				}
				else
				{
					result = NavDebug.Build();
				}
				break;
			}
			case "los":
				result = InspectLineOfSight(ReadCommandOptions(args, "y", "y", "yOffset", "hover"));
				break;
			case "preflight":
			{
				int startFloor2 = ReadOptionalCommandInt(ReadCommandOptions(args, "startFloor", "startFloor"), "startFloor", 21, 71) ?? 21;
				RequirePilgrimsTraverseStartFloor(startFloor2);
				result = GetPilgrimsTraverseFsdPreflight(startFloor2);
				break;
			}
			case "close-entry":
				ReadCommandOptions(args, null);
				result = CloseDeepDungeonEntryWindowsForBridge();
				break;
			case "leave":
			{
				Dictionary<string, string> options2 = ReadCommandOptions(args, null, "confirm");
				result = StartDeepDungeonLeaveDuty(ReadRequiredCommandString(options2, "confirm"));
				break;
			}
			case "delete-save":
			{
				Dictionary<string, string> options = ReadCommandOptions(args, "slotNumber", "slotNumber", "confirm");
				int slotNumber = ReadOptionalCommandInt(options, "slotNumber", 1, 2) ?? throw new ArgumentException("slotNumber is required (1 or 2).");
				result = StartPilgrimsTraverseDeleteSaveSlot(slotNumber, ReadRequiredCommandString(options, "confirm"));
				break;
			}
			case "start-pt":
			{
				Dictionary<string, string> dictionary = ReadCommandOptions(args, "startFloor", "startFloor", "targetLoops", "infinite", "confirm", "leaveMode");
				int startFloor = ReadOptionalCommandInt(dictionary, "startFloor", 21, 71) ?? throw new ArgumentException("startFloor is required (21, 31, or 71).");
				RequirePilgrimsTraverseStartFloor(startFloor);
				int targetLoops = ReadOptionalCommandInt(dictionary, "targetLoops", 1, int.MaxValue) ?? Math.Max(1, _settings.NecromancerFsdLoopCount);
				bool infinite = ReadOptionalCommandBool(dictionary, "infinite") ?? _settings.NecromancerFsdLoopInfinite;
				dictionary.TryGetValue("leaveMode", out var value);
				bool flag = value != null;
				if (flag)
				{
					bool flag2;
					switch (value.ToLowerInvariant())
					{
					case "default":
					case "minutes":
					case "finish":
					case "hoard":
					case "immediate":
					case "boss":
					case "afterfinishdungeon":
					case "afterhoard":
					case "onbossfloorentry":
					case "afternminutes":
						flag2 = true;
						break;
					default:
						flag2 = false;
						break;
					}
					flag = !flag2;
				}
				if (flag)
				{
					throw new ArgumentException("leaveMode must be default, finish, hoard, immediate, boss, or minutes.");
				}
				result = StartPilgrimsTraverseFsd(startFloor, targetLoops, infinite, ReadRequiredCommandString(dictionary, "confirm"), value);
				break;
			}
			case "smart-tp":
				result = _module.HandleSmartDiveTpCommand(args);
				break;
			default:
				throw new ArgumentException("未知命令 '" + text + "'。使用 /ddh help 查看帮助。");
			}
			LogCommandResult(text, result);
			PrintCommandFeedback(text, result);
		}
		catch (Exception ex)
		{
			LogCommandResult(text, new
			{
				ok = false,
				error = ex.Message,
				exception = ((ex is ArgumentException) ? null : ex.ToString())
			});
			PrintChat("命令执行失败：" + ex.Message);
		}
	}

	private object HandleStartCommand(string[] args)
	{
		if (args.Length == 1)
		{
			return _module.StartDefault();
		}
		Dictionary<string, string> options = ReadCommandOptions(args, null, "stopAfterFloor", "startFloor", "resumeSlot", "holdOnFailure", "holdAfterClear");
		int? stopAfterFloor = ReadOptionalCommandInt(options, "stopAfterFloor", 10, 200);
		if (stopAfterFloor.HasValue && stopAfterFloor.Value % 10 != 0)
		{
			throw new ArgumentException("stopAfterFloor must be a ten-floor boundary between 10 and 200.");
		}
		int? diagnosticStartFloor = ReadOptionalCommandInt(options, "startFloor", 1, 191);
		if (diagnosticStartFloor.HasValue && diagnosticStartFloor.Value % 10 != 1)
		{
			throw new ArgumentException("startFloor must begin a ten-floor group between 1 and 191.");
		}
		int? resumeSlot = ReadOptionalCommandInt(options, "resumeSlot", 0, 1);
		bool valueOrDefault = ReadOptionalCommandBool(options, "holdOnFailure") == true;
		return Start(new FsdStartRequest(stopAfterFloor, diagnosticStartFloor, resumeSlot, valueOrDefault)
		{
			HoldAfterClear = (ReadOptionalCommandBool(options, "holdAfterClear") == true)
		});
	}

	private static Dictionary<string, string> ReadCommandOptions(string[] args, string? positionalName, params string[] allowedNames)
	{
		Dictionary<string, string> dictionary = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		for (int i = 1; i < args.Length; i++)
		{
			string text = args[i];
			if (string.IsNullOrWhiteSpace(text))
			{
				throw new ArgumentException("命令参数不能为空。");
			}
			int num = text.IndexOf('=');
			string name;
			string value;
			if (num < 0 && positionalName != null && i == 1)
			{
				name = positionalName;
				value = text;
			}
			else
			{
				if (num <= 0 || num == text.Length - 1 || text.IndexOf('=', num + 1) >= 0)
				{
					throw new ArgumentException("参数格式应为 name=value，收到 '" + text + "'。");
				}
				name = text.Substring(0, num);
				value = text.Substring(num + 1);
			}
			if (!Array.Exists(allowedNames, (string allowed) => string.Equals(allowed, name, StringComparison.OrdinalIgnoreCase)))
			{
				throw new ArgumentException("未知参数 '" + name + "'。");
			}
			if (!dictionary.TryAdd(name, value))
			{
				throw new ArgumentException("重复参数 '" + name + "'。");
			}
		}
		return dictionary;
	}

	private object InspectLineOfSight(Dictionary<string, string> options)
	{
		bool? flag = ReadOptionalCommandBool(options, "hover");
		if (flag.HasValue)
		{
			bool valueOrDefault = flag == true;
			if (options.Count != 1)
			{
				throw new ArgumentException("Use hover separately from y or yOffset.");
			}
			if (valueOrDefault)
			{
				if (_losDebug == null)
				{
					_losDebug = new LosDebugOverlay();
				}
			}
			else
			{
				_losDebug = null;
			}
			return new
			{
				ok = true,
				hover = valueOrDefault
			};
		}
		if (options.Count > 1)
		{
			throw new ArgumentException("Specify either y or yOffset.");
		}
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		IGameObject target = Service.TargetManager.Target;
		if (localPlayer == null || target == null)
		{
			return new
			{
				ok = false,
				error = "A local player and a selected target are required."
			};
		}
		Vector3 position = localPlayer.Position;
		Vector3 vector = CombatPositionNavigation.SightEndpoint(position);
		Vector3 vector2 = CombatPositionNavigation.SightEndpoint(target.Position);
		bool flag2 = options.TryGetValue("y", out string value);
		if (flag2 || options.TryGetValue("yOffset", out value))
		{
			if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var result) || !float.IsFinite(result))
			{
				throw new ArgumentException("The ray height must be a finite number.");
			}
			vector.Y = (flag2 ? result : (vector.Y + result));
		}
		if (!CombatPositionPolicy.IsFinite(vector) || !CombatPositionPolicy.IsFinite(vector2))
		{
			return new
			{
				ok = false,
				error = "Ray endpoints must be finite."
			};
		}
		CombatSight combatSight = CombatPositionNavigation.SightBetween(vector, vector2, out var hitPoint);
		return new
		{
			ok = (combatSight != CombatSight.Unknown),
			sight = combatSight.ToString(),
			targetId = target.GameObjectId,
			playerY = position.Y,
			origin = Point(vector),
			end = Point(vector2),
			hit = ((combatSight == CombatSight.Blocked) ? Point(hitPoint) : null)
		};
		static object Point(Vector3 p)
		{
			return new
			{
				x = p.X,
				y = p.Y,
				z = p.Z
			};
		}
	}

	private static int? ReadOptionalCommandInt(Dictionary<string, string> options, string name, int minimum, int maximum)
	{
		if (!options.TryGetValue(name, out string value))
		{
			return null;
		}
		if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var result) || result < minimum || result > maximum)
		{
			throw new ArgumentException($"{name} must be an integer between {minimum} and {maximum}.");
		}
		return result;
	}

	private static bool? ReadOptionalCommandBool(Dictionary<string, string> options, string name)
	{
		if (!options.TryGetValue(name, out string value))
		{
			return null;
		}
		if (!bool.TryParse(value, out var result))
		{
			throw new ArgumentException(name + " must be true or false.");
		}
		return result;
	}

	private static string ReadRequiredCommandString(Dictionary<string, string> options, string name)
	{
		if (!options.TryGetValue(name, out string value))
		{
			throw new ArgumentException(name + " is required.");
		}
		return value;
	}

	private static void RequirePilgrimsTraverseStartFloor(int startFloor)
	{
		if (startFloor != 21 && startFloor != 31 && startFloor != 71)
		{
			throw new ArgumentException("startFloor must be 21, 31, or 71.");
		}
	}

	private static void LogCommandResult(string operation, object result)
	{
		Service.Log.Information("[FSD.Command] operation={Operation:l} data={Result:l}", operation, JsonSerializer.Serialize(result));
	}

	public void PrintCommandMessage(string message)
	{
		PrintChat(message);
	}

	private static void PrintChat(string message)
	{
		if (string.IsNullOrWhiteSpace(message))
		{
			return;
		}
		try
		{
			Service.Chat?.Print(message);
		}
		catch
		{
		}
	}

	private void PrintCommandFeedback(string operation, object result)
	{
		if (operation == "help")
		{
			foreach (string line in FsdCommandCatalog.BuildHelpLines())
			{
				PrintChat(line);
			}
			return;
		}
		if (operation == "status")
		{
			PrintChat(_module.GetCommandStatusSummary());
			return;
		}
		if (operation == "smart-tp")
		{
			string? message = result?.GetType().GetProperty("message")?.GetValue(result) as string;
			if (!string.IsNullOrWhiteSpace(message))
			{
				PrintChat(message);
			}
			return;
		}
		if (result is FsdControlResult control)
		{
			if (!control.Ok)
			{
				PrintChat((operation == "stop" ? "停止失败：" : "启动失败：") + (control.Error ?? "未知原因"));
			}
			else if (operation == "start")
			{
				PrintChat("已开始探索。");
			}
			else if (operation == "stop")
			{
				PrintChat("已停止探索。");
			}
			return;
		}
		if (TryReadResultError(result, out string error) && !string.IsNullOrWhiteSpace(error))
		{
			PrintChat("操作失败：" + error);
		}
	}

	private static bool TryReadResultError(object result, out string error)
	{
		error = null;
		if (result == null)
		{
			return false;
		}
		try
		{
			object? ok = result.GetType().GetProperty("ok")?.GetValue(result);
			if (ok is bool flag && !flag)
			{
				error = result.GetType().GetProperty("error")?.GetValue(result) as string;
				return true;
			}
		}
		catch
		{
		}
		return false;
	}

	public FsdApplication(IDalamudPluginInterface pluginInterface, IFsdSettingsStore settingsStore, string hostIdentity, string hostVersion, DetailedMapHostOptions detailedMapHostOptions, IEncounterSource encounterSource, Func<float> playerYOffsetProvider, IFloorEvidenceObserver? floorEvidenceObserver = null, IRunTelemetryObserver? runTelemetryObserver = null, FsdStartAuthorizationCallback? tryAuthorizeFsdStart = null, Func<string?>? fsdStartDenialNoticeProvider = null, Action<DeepDungeonStateSnapshot>? stateObserver = null, Action? beginTemporaryZeroOffset = null, Action? endTemporaryZeroOffset = null, string hostReleaseDate = null, FsdNotificationSettings? notificationSettings = null, Action? saveNotificationSettings = null)
	{
		_beginTemporaryZeroOffset = beginTemporaryZeroOffset;
		_endTemporaryZeroOffset = endTemporaryZeroOffset;
		ArgumentNullException.ThrowIfNull(encounterSource, "encounterSource");
		_encounters = encounterSource;
		ArgumentNullException.ThrowIfNull(pluginInterface, "pluginInterface");
		ArgumentNullException.ThrowIfNull(settingsStore, "settingsStore");
		ArgumentNullException.ThrowIfNull(detailedMapHostOptions, "detailedMapHostOptions");
		ArgumentNullException.ThrowIfNull(playerYOffsetProvider, "playerYOffsetProvider");
		if (string.IsNullOrWhiteSpace(hostIdentity))
		{
			throw new ArgumentException("DDH host identity is required.", "hostIdentity");
		}
		if (string.IsNullOrWhiteSpace(hostVersion))
		{
			throw new ArgumentException("DDH host version is required.", "hostVersion");
		}
		FsdExecutionLease fsdExecutionLease = null;
		FsdEngine fsdEngine = null;
		try
		{
			pluginInterface.Create<Service>(Array.Empty<object>());
			_hostIdentity = hostIdentity;
			_hostVersion = hostVersion;
			_detailedMapHostOptions = detailedMapHostOptions;
			_settings = settingsStore.Load() ?? throw new InvalidOperationException("The DDH settings store returned null.");
			_settings.AttachStore(settingsStore);
			FsdSettings settings = _settings;
			if (settings.Rotation == null)
			{
				settings.Rotation = new FsdRotationSettings();
			}
			_settings.Rotation.NormalizeProvider();
			FsdSettingsValidator.ValidateOrThrow(_settings);
			fsdExecutionLease = (_lease = new FsdExecutionLease(hostIdentity + "/" + hostVersion));
			_playerYOffsetProvider = playerYOffsetProvider;
			CombatPositionNavigation.SetYOffsetProvider(playerYOffsetProvider);
			fsdEngine = (_module = new FsdEngine(_settings, _encounters, _lease, hostIdentity, hostVersion, pluginInterface.GetPluginConfigDirectory(), detailedMapHostOptions, floorEvidenceObserver, runTelemetryObserver, tryAuthorizeFsdStart, fsdStartDenialNoticeProvider, () => new SpinBossMovementStrategy(_spin), stateObserver, _beginTemporaryZeroOffset, _endTemporaryZeroOffset, hostReleaseDate, notificationSettings, saveNotificationSettings));
			_module.Initialize();
			Service.Log.Info($"[FSD] Host {hostIdentity}/{hostVersion}; engine {FsdEngineIdentity.InformationalVersion}.");
			Service.Log.Info($"[FSD] builds engineMvid={typeof(FsdApplication).Assembly.ManifestModule.ModuleVersionId}; coreMvid={typeof(NativeTreasureCompletionPlanner).Assembly.ManifestModule.ModuleVersionId}; runtimeMvid={typeof(FsdRotationController).Assembly.ManifestModule.ModuleVersionId}; mechanicMvid={typeof(EncounterHintPlanner).Assembly.ManifestModule.ModuleVersionId}");
		}
		catch (Exception item)
		{
			List<Exception> list = new List<Exception>();
			try
			{
				CombatPositionNavigation.ClearYOffsetProvider(playerYOffsetProvider);
			}
			catch (Exception item2)
			{
				list.Add(item2);
			}
			try
			{
				fsdEngine?.Dispose();
			}
			catch (Exception item3)
			{
				list.Add(item3);
			}
			try
			{
				_spin.Dispose();
			}
			catch (Exception item4)
			{
				list.Add(item4);
			}
			try
			{
				fsdExecutionLease?.Dispose();
			}
			catch (Exception item5)
			{
				list.Add(item5);
			}
			if (list.Count == 0)
			{
				throw;
			}
			list.Insert(0, item);
			throw new AggregateException("DDH facade startup and rollback both failed.", list);
		}
	}

	public static FsdApplication CreateStandalone(IDalamudPluginInterface pluginInterface, IFsdSettingsStore settingsStore, string hostIdentity, string hostVersion, DetailedMapHostOptions detailedMapHostOptions, Func<float> playerYOffsetProvider, IFloorEvidenceObserver? floorEvidenceObserver = null, IRunTelemetryObserver? runTelemetryObserver = null, FsdStartAuthorizationCallback? tryAuthorizeFsdStart = null, Func<string?>? fsdStartDenialNoticeProvider = null, Action<DeepDungeonStateSnapshot>? stateObserver = null, Action? beginTemporaryZeroOffset = null, Action? endTemporaryZeroOffset = null, string hostReleaseDate = null, FsdNotificationSettings? notificationSettings = null, Action? saveNotificationSettings = null)
	{
		EncounterMechanicHost encounterMechanicHost = new EncounterMechanicHost(pluginInterface);
		try
		{
			return new FsdApplication(pluginInterface, settingsStore, hostIdentity, hostVersion, detailedMapHostOptions, encounterMechanicHost, playerYOffsetProvider, floorEvidenceObserver, runTelemetryObserver, tryAuthorizeFsdStart, fsdStartDenialNoticeProvider, stateObserver, beginTemporaryZeroOffset, endTemporaryZeroOffset, hostReleaseDate, notificationSettings, saveNotificationSettings)
			{
				_ownedEncounter = encounterMechanicHost
			};
		}
		catch
		{
			encounterMechanicHost.Dispose();
			throw;
		}
	}

	public FsdControlResult Start(FsdStartRequest? request = null)
	{
		ThrowIfDisposed();
		return _module.StartSelectedFarming(request ?? new FsdStartRequest());
	}

	public FsdControlResult Stop()
	{
		ThrowIfDisposed();
		return _module.StopDeepDungeonFsd();
	}

	public void Update(IFramework framework)
	{
		ThrowIfDisposed();
		ArgumentNullException.ThrowIfNull(framework, "framework");
		try
		{
			_settings.Refresh();
			FsdSettingsValidator.ValidateOrThrow(_settings);
			EncounterMechanicHost ownedEncounter = _ownedEncounter;
			if (ownedEncounter != null)
			{
				if (IsRunActive)
				{
					ownedEncounter.UpdateForRun(framework,_module.ObserveOnly);
				}
				else if (!_module.ManualEncounterActive && (ownedEncounter.IsAvailable || ownedEncounter.LastError != null))
				{
					ownedEncounter.Reset();
				}
			}
			_spin.Update();
			_module.Update(framework);
			if (ownedEncounter != null && !IsRunActive)
				_module.UpdateManualBoss(framework, ownedEncounter, _spin.IsActive);
			_losDebug?.Update();
		}
		catch
		{
			_module.SuspendBossMovement();
			throw;
		}
	}

	public void Update()
	{
		Update(Service.Framework);
	}

	public void SuspendBossMovement()
	{
		ThrowIfDisposed();
		_module.SuspendBossMovement();
	}

	public void Draw()
	{
		ThrowIfDisposed();
		_module.DrawDeepDungeonFormalPanel();
	}

	public FsdApplicationSnapshot Snapshot()
	{
		ThrowIfDisposed();
		return new FsdApplicationSnapshot(_hostIdentity, _hostVersion, FsdEngineIdentity.InformationalVersion, _lease.IsHeld, _module.GetMobPilotSnapshot());
	}

	public void DrawOverlay()
	{
		try
		{
			_module?.DrawSitePoolOverlay();
		}
		catch (Exception value)
		{
			Service.Log.Error($"[FSD] site-pool overlay: {value}");
		}
		_losDebug?.Draw();
		_ownedEncounter?.DrawOverlay();
	}

    public bool CanToggleManual => _module.CanToggleManual;
    public void SetManualBindingDrawer(Action drawer) => _module.DrawManualBinding=drawer;
    public void ToggleManualControl()
    {
        if (!CanToggleManual) return;
        var before=_module.ManualInterventionActive;
        _module.ToggleManualControl();
        if (_module.ManualInterventionActive && before && !_module.ManualResumePending)
            PrintCommandMessage(L10n.Text("已保持手动。待全员存活、角色站稳并结束交互后再按一次继续。",
                "Still under manual control. Wait for everyone to revive and stand still, then press again."));
    }

	public bool DrawLauncher(bool screenshot) => _module.DrawLauncher(screenshot);

	public void DrawRunSummary() => _module.DrawRunSummary();

	public void DrawStartupReport(bool automatic, bool partyDisabled, bool grounded, float offset) =>
		_module.DrawStartupReport(automatic, partyDisabled, grounded, offset);

	public void ClearHiddenRemoteDraft() => _module.ClearHiddenRemoteDraft();

	public void DrawGuide(Action<Action<uint>> drawHeight) => DrawGuide(drawHeight, null);

    public void DrawGuide(Action<Action<uint>> drawHeight, Action? drawPrivacy)
    {
        ThrowIfDisposed();
        _module.DrawGuide(drawHeight, drawPrivacy);
    }

	public void DrawMiniStatus(Action expandToMain)
	{
		ThrowIfDisposed();
		ArgumentNullException.ThrowIfNull(expandToMain, "expandToMain");
		_module.DrawMiniStatus(expandToMain, () => Stop());
	}

	public void DrawDeepDungeonFormalPanel()
	{
		ThrowIfDisposed();
		_module.DrawDeepDungeonFormalPanel();
	}

	public void DrawGeneralAssistantSettings()
	{
		ThrowIfDisposed();
		_module.DrawGeneralAssistantSettings();
	}

	public void DrawCompanionSettings()
	{
		ThrowIfDisposed();
		_module.DrawCompanionSettings();
	}

	public void DrawDeepDungeonDebugPanel()
	{
		ThrowIfDisposed();
		_module.DrawDeepDungeonDebugPanel();
	}

	public object GetMobPilotSnapshot()
	{
		ThrowIfDisposed();
		return _module.GetMobPilotSnapshot();
	}

	public object GetPilgrimsTraverseFsdPreflight(int startFloor)
	{
		ThrowIfDisposed();
		return _module.GetPilgrimsTraverseFsdPreflight(startFloor);
	}

	public object StartPilgrimsTraverseFsd(int startFloor, int targetLoops, bool infinite, string? confirmation, string? leaveModeOverride = null)
	{
		ThrowIfDisposed();
		return _module.StartPilgrimsTraverseFsd(startFloor, targetLoops, infinite, confirmation, leaveModeOverride);
	}

	public FsdControlResult StartFarming(FsdFarmingRequest request)
	{
		ThrowIfDisposed();
		ArgumentNullException.ThrowIfNull(request, "request");
		string error;
		return new FsdControlResult(_module.TryStartFarming(request, out error), error);
	}

	public FsdControlResult StopDeepDungeonFsd()
	{
		return Stop();
	}

	public object StartDeepDungeonLeaveDuty(string? confirmation)
	{
		ThrowIfDisposed();
		return _module.StartDeepDungeonLeaveDuty(confirmation);
	}

	public object CloseDeepDungeonEntryWindowsForBridge()
	{
		ThrowIfDisposed();
		return _module.CloseDeepDungeonEntryWindowsForBridge();
	}

	public object StartPilgrimsTraverseDeleteSaveSlot(int slotNumber, string? confirmation)
	{
		ThrowIfDisposed();
		return _module.StartPilgrimsTraverseDeleteSaveSlot(slotNumber, confirmation);
	}

	public void Dispose()
	{
		if (!_lifecycle.TryDispose())
		{
			return;
		}
		CombatPositionNavigation.ClearYOffsetProvider(_playerYOffsetProvider);
		try
		{
			_module.Dispose();
		}
		finally
		{
			try
			{
				_spin.Dispose();
			}
			finally
			{
				try
				{
					_ownedEncounter?.Dispose();
				}
				finally
				{
					_lease.Dispose();
				}
			}
		}
	}

	private void ThrowIfDisposed()
	{
		_lifecycle.EnsureActive();
	}
}
