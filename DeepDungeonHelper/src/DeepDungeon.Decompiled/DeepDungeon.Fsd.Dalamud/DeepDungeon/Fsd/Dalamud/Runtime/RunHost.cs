#nullable enable
#nullable disable warnings
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Runtime.CompilerServices;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.DutyState;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;
using DeepDungeon.Fsd.Runtime;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

public sealed class RunHost : IDisposable
{
	private readonly FsdSettings _configuration;
    private readonly NativeDeepDungeonLogMessageSource _activitySource;
    internal Func<string,string>? ActivityNotice;
    private bool _activityFault;

	private readonly IEncounterSource _encounters;

	private RunContext? _context;

	private MultiLoopDriver? _multiLoopDriver;

	private bool _isFsdMode;

	private IScenario? _attachedScenario;

	private Func<IScenario>? _scenarioFactory;

	private DetailedMapRunSnapshot? _detailedMapRunSnapshot;

	private readonly DutyState _dutyState;

	private readonly FloorPhaseController _floorController;

	private readonly ExitPolicyController _exit;

	private readonly Action? _beginTemporaryZeroOffset;

	private readonly Action? _endTemporaryZeroOffset;

	private readonly string? _hostVersion;

	private readonly Action<FsdRunStopEvent> _stopEventCallback;

	private bool _inDutyControllersActive;

	private string _lastStatus = string.Empty;

	private bool _lastStatusIsError;

	internal bool LastRunCompleted { get; private set; }

	private long _nextDutyAttemptGeneration;

	private readonly object _dutyAttemptEventLock = new object();

	private long _activeDutyAttemptGeneration;

	private RunContext? _activeDutyAttemptContext;

	private Action<IDutyStateEventArgs>? _dutyCompletedHandler;

	private Action<IDutyStateEventArgs>? _dutyWipedHandler;

	private string? _dutyObservationBlock;

	public DutyState DutyState => _dutyState;

	public RunContext? Context => _context;

	public IRunOptionsProvider? RunOptionsProvider => _context?.RunOptions;

	public bool FsdActive => _isFsdMode;

	public bool AssistModeActive => _isFsdMode;

	internal bool IsLeavingDuty => _exit.IsLeaveActive;

	public bool ScenarioAttached => _attachedScenario != null;

	public FloorPhaseController FloorController => _floorController;

	internal SprintFloorPriority SprintPriority(DateTime now) => _floorController.SprintPriority(now);

	public string CurrentScenarioName => _attachedScenario?.Name ?? string.Empty;

	internal FarmingScenario? ActiveFarming => _attachedScenario as FarmingScenario;

	public int CompletedLoops => _multiLoopDriver?.CompletedLoops ?? 0;

	public int TargetLoops => _multiLoopDriver?.TargetLoops ?? 0;

	public bool Infinite => _multiLoopDriver?.InfiniteLoop ?? false;

	public string CycleUnit => ActiveFarming?.Directed==true ? "定向挖宝轮数" : _context?.FarmingPlan?.CycleUnit ?? "采集轮数";

	public int FarmingFailures => (_attachedScenario as FarmingScenario)?.Session.Failures ?? 0;

	public int HoardDiscoveries => (_attachedScenario as FarmingScenario)?.Session.Discoveries ?? 0;

	public string PreparedSaveDescription => _context?.PreparedSaveDescription ?? string.Empty;

	internal bool DutyObservationUnavailable => _dutyObservationBlock != null;

	public string CurrentStatus => _dutyObservationBlock ?? _context?.StatusLine ?? string.Empty;

	public bool CurrentStatusIsError => _context?.StatusIsError ?? false;

	public string LastStatus => _lastStatus;

	public bool LastStatusIsError => _lastStatusIsError;

	public RunHost(FsdSettings configuration, IEncounterSource encounterSource, DutyState dutyState, NativeDeepDungeonLogMessageSource logMessageSource, IFloorEvidenceObserver? floorEvidenceObserver = null, IRunTelemetryObserver? runTelemetryObserver = null, Func<IBossMovementStrategy>? spinBossMovementFactory = null, Action? beginTemporaryZeroOffset = null, Action? endTemporaryZeroOffset = null, string? hostVersion = null, Action<FsdRunStopEvent> stopEventCallback = null)
	{
		_configuration = configuration;
		_stopEventCallback = stopEventCallback;
		_encounters = encounterSource ?? throw new ArgumentNullException("encounterSource");
		_dutyState = dutyState;
		_beginTemporaryZeroOffset = beginTemporaryZeroOffset;
		_endTemporaryZeroOffset = endTemporaryZeroOffset;
		_hostVersion = hostVersion;
		ArgumentNullException.ThrowIfNull(logMessageSource, "logMessageSource");
        _activitySource=logMessageSource;
		_floorController = new FloorPhaseController(logMessageSource, floorEvidenceObserver, runTelemetryObserver, spinBossMovementFactory, hostVersion);
		_exit = new ExitPolicyController();
	}

	internal Action<HarvestRecord>? OnHarvestEnded;
	private DateTime _startedUtc;
	private ExpeditionMetrics _metrics = new();
	private int _resumedLoops, _firstFloor, _highestFloor;

	internal HarvestRecord? HarvestSnapshot(string result, string reason = "")
	{
		var stats = _floorController.SessionStats.CurrentRun;
		if (stats == null || _context?.FarmingPlan is not { } plan || _firstFloor == 0) return null;
		int first = (_firstFloor - 1) / 10 * 10 + 1;
		int last = (_highestFloor - 1) / 10 * 10 + 10;
		return new(_startedUtc, _hostVersion ?? "未知", plan.DungeonId, plan.DisplayName, first, last,
			HarvestRecord.FinishedLoops(CompletedLoops, _resumedLoops, reason), stats.EffectiveTime.Ticks,
			stats.HoardsAcquired, stats.HoardsSkipped, stats.Incidents, result) { Climb = _metrics.Snapshot(stats.EffectiveTime.Ticks, result == "已完成") };
	}

	internal void StartFsd(Func<IScenario> scenarioFactory, int targetLoops, bool infinite, DetailedMapRunSnapshot detailedMapRunSnapshot, int completedLoops = 0)
	{
		if (_isFsdMode)
		{
			Service.Log.Warning("[RunHost] Cannot start FSD: another mode is already active");
			return;
		}
		try
		{
			StopFsd("requested", null, "StartFsd");
			LastRunCompleted = false;
			_startedUtc = DateTime.UtcNow;
			_resumedLoops = completedLoops;
			_firstFloor = _highestFloor = 0;
			_metrics = new();
			_floorController.SessionStats.BeginRun();
			_isFsdMode = true;
			_scenarioFactory = scenarioFactory;
			_detailedMapRunSnapshot = detailedMapRunSnapshot ?? throw new ArgumentNullException("detailedMapRunSnapshot");
			MultiLoopDriver multiLoopDriver = new MultiLoopDriver(targetLoops, infinite, completedLoops);
			NormalizeLegacyEndMode();
			_multiLoopDriver = multiLoopDriver;
			_lastStatus = string.Empty;
			_lastStatusIsError = false;
			DeepDungeonFloorsetTracker.Reset();
			_context = new RunContext(_encounters, _configuration, _dutyState, _detailedMapRunSnapshot, _beginTemporaryZeroOffset, _endTemporaryZeroOffset);
			BindDutyAttemptEvents(_context);
			_floorController.Initialize(_context);
			_exit.Initialize(_context);
			_inDutyControllersActive = false;
			_attachedScenario = _scenarioFactory();
			_attachedScenario.Initialize(_context);
			IPluginLog log = Service.Log;
			DefaultInterpolatedStringHandler defaultInterpolatedStringHandler = new DefaultInterpolatedStringHandler(32, 2);
			defaultInterpolatedStringHandler.AppendLiteral("[RunHost] DDH started: ");
			defaultInterpolatedStringHandler.AppendFormatted(_attachedScenario.Name);
			defaultInterpolatedStringHandler.AppendLiteral(" (loops=");
			defaultInterpolatedStringHandler.AppendFormatted(_multiLoopDriver.InfiniteLoop ? "∞" : ((object)_multiLoopDriver.TargetLoops));
			defaultInterpolatedStringHandler.AppendLiteral(")");
			log.Info(defaultInterpolatedStringHandler.ToStringAndClear());
		}
		catch (Exception ex)
		{
			Service.Log.Error($"[RunHost] Failed to start FSD: {ex}");
			StopFsd("start-exception", new
			{
				error = ex.ToString()
			}, "StartFsd");
		}
	}

	public void StopFsd(string reason = "requested", object? details = null, [CallerMemberName] string caller = "")
	{
		lock (_dutyAttemptEventLock)
		{
			if (!_isFsdMode)
			{
				LastRunCompleted = false;
				_floorController?.SessionStats.Observe(DateTime.UtcNow, false);
				return;
			}
			LastRunCompleted = IsCompletedStop(reason, _multiLoopDriver);
			_isFsdMode = false;
		}
		FsdRunStopEvent stopEvent = CreateStopEvent(reason, caller);
		if (stopEvent.Kind != RunNotificationKind.None)
		{
			try
			{
				_stopEventCallback?.Invoke(stopEvent);
			}
			catch (Exception ex)
			{
				Service.Log.Warning("[RunHost] Stop notification callback failed: " + ex.Message);
			}
		}
		_floorController?.SessionStats.Observe(DateTime.UtcNow, false);
		try
		{
			string result = LastRunCompleted ? "已完成" : _statusIsError() || _lastStatusIsError ? "异常停止" : "已停止";
			if (HarvestSnapshot(result, reason) is { } record) OnHarvestEnded?.Invoke(record);
		}
		catch (Exception ex) { Service.Log.Warning(ex, "[DDH] 探索记录生成失败"); }
		try
		{
			_floorController.CloseRunRecording("fsd-stopped", new
			{
				stopReason = reason,
				caller = caller,
				details = details,
				status = _context?.StatusLine,
				statusIsError = _context?.StatusIsError,
				dutyCompletionObserved = _context?.DutyCompletionObserved,
				playerAvailable = (Service.LocalPlayer != null),
				playerDead = Service.LocalPlayer?.IsDead,
				playerHp = Service.LocalPlayer?.CurrentHp,
				inCombat = Service.Condition[ConditionFlag.InCombat],
				betweenAreas = Service.Condition[ConditionFlag.BetweenAreas],
				betweenAreas51 = Service.Condition[ConditionFlag.BetweenAreas51],
				scenario = (_attachedScenario?.Name ?? string.Empty),
				completedLoops = (_multiLoopDriver?.CompletedLoops ?? 0),
				targetLoops = (_multiLoopDriver?.TargetLoops ?? 0),
				infinite = (_multiLoopDriver?.InfiniteLoop ?? false)
			});
		}
		catch (Exception value)
		{
			try
			{
				Service.Log.Error($"[RunHost] Failed to close run recording while stopping FSD: {value}");
			}
			catch
			{
			}
		}
		try
		{
			_floorController.Dispose();
		}
		catch
		{
		}
		try
		{
			_exit.Dispose();
		}
		catch
		{
		}
		_inDutyControllersActive = false;
		try
		{
			_attachedScenario?.Dispose();
		}
		catch
		{
		}
		_attachedScenario = null;
		_scenarioFactory = null;
		_detailedMapRunSnapshot = null;
		ReleaseDutyAttemptEvents();
		try
		{
			_context?.Dispose();
		}
		catch
		{
		}
		_context = null;
		_multiLoopDriver = null;
		_dutyObservationBlock = null;
		if (!_dutyState.IsInDuty)
		{
			DeepDungeonUi.CloseDeepDungeonEntryWindows();
		}
		Service.Log.Info("[RunHost] DDH stopped");
	}

	internal static bool IsCompletedStop(string reason, MultiLoopDriver? driver)
	{
		if (reason=="target-hoard-complete") return driver!=null && !driver.LastStopWasError;
		return (reason == "terminal-reward-confirmed" || reason == "fsd-final-loop-complete")
			&& driver != null
			&& !driver.InfiniteLoop
			&& !driver.LastStopWasError;
	}

	private FsdRunStopEvent CreateStopEvent(string reason, string caller)
	{
		RunNotificationKind kind = RunNotificationPolicy.ClassifyStop(
			reason,
			caller,
			_statusIsError(),
			_lastStatusIsError,
			_multiLoopDriver?.InfiniteLoop ?? false,
			_multiLoopDriver?.LastStopWasError ?? false);
		return new FsdRunStopEvent(kind, kind == RunNotificationKind.None ? string.Empty : reason);
	}

	private bool _statusIsError()
	{
		return _context?.StatusIsError ?? false;
	}

	public void Update(IFramework framework)
	{
		if (!_isFsdMode)
		{
			_floorController?.SessionStats.Observe(DateTime.UtcNow, false);
			return;
		}
		if (_context?.Manual.Active==true) return;
        _floorController?.SessionStats.Observe(DateTime.UtcNow, IsSessionStatsActive());
		RunContext context = _context;
		if (context != null)
		{
			if (context.Activity is { } activity && ActiveFarming is { } farming && context==_activeDutyAttemptContext)
            {
                bool hold=false;
                try { hold=activity.Before(farming,_activeDutyAttemptGeneration,IsLeavingDuty); }
                catch (Exception ex) { ReportActivityError(activity,ex); }
                if (activity.Expelled)
                {
                    context.StatusLine=_lastStatus=activity.StopMessage;
                    context.StatusIsError=_lastStatusIsError=true;
                    StopFsd("inactivity-expelled",new { preserveSave=true },"Update");
                    return;
                }
                if (hold)
                {
                    StopInDutyMovementAfterDutyExit();
                    return;
                }
            }
            DutyState duty = context.Duty;
            if (TwTrace.Enabled && duty is { IsInDuty:false, IsTransitioning:false, StateReadFailed:false } &&
                context.FarmingPlan is { DungeonId:4 } && !PilgrimsTraverseAvailability.IsAvailable)
            {
                context.StatusLine=_lastStatus=L10n.Text("无法确认朝圣交错路数据。已停止续跑并保留存档。",
                    "Pilgrim’s Traverse data unavailable. Stopped before re-entry. Save preserved.");
                context.StatusIsError=_lastStatusIsError=true;
                TwTrace.Emit("tw-duty-transition",new {step="content-unavailable",area=4});
                StopFsd("pt-unavailable",null,"Update");
                return;
            }
			if (duty != null && duty.StateReadFailed)
			{
				string lastStateReadError = context.Duty.LastStateReadError;
				if (context.Duty.StateReadIncompatible)
				{
					context.StatusLine = (_lastStatus = lastStateReadError);
					context.StatusIsError = (_lastStatusIsError = true);
					StopFsd("duty-observation-incompatible", new
					{
						error = lastStateReadError,
						territory = Service.ClientState.TerritoryType
					}, "Update");
					return;
				}
				if (_dutyObservationBlock == null)
				{
					_floorController.SuspendForMissingDutyObservation();
					context.Navigator.CancelAll();
					context.CombatAssist.Suspend();
				}
				SetDutyObservationBlock(lastStateReadError);
				return;
			}
		}
		if (_dutyObservationBlock != null)
		{
			_context?.RecordDiagnostic?.Invoke("duty-observation-restored", new
			{
				floor = _context.Duty.Floor
			});
			_dutyObservationBlock = null;
		}
		if (_isFsdMode)
		{
			UpdateFsdMode(framework);
            if (_isFsdMode && _context==_activeDutyAttemptContext &&
                _context?.Activity is { } late && ActiveFarming is { } current)
            {
                try { late.After(current,_activeDutyAttemptGeneration,IsLeavingDuty,_floorController); }
                catch (Exception ex) { ReportActivityError(late,ex); }
            }
		}
	}

	private void ReportActivityError(DutyActivity activity,Exception error)
    {
        if (_activityFault) return;
        _activityFault=true;
        activity.Record("unavailable",new { reason=error.GetType().Name });
    }

	private bool IsSessionStatsActive()
	{
		return _isFsdMode
			&& _attachedScenario != null
			&& _context != null
			&& _dutyObservationBlock == null
			&& !_context.StatusIsError
			&& !_lastStatusIsError;
	}

	private void UpdateFsdMode(IFramework framework)
	{
		if (_attachedScenario == null || _context == null || _multiLoopDriver == null)
		{
			StopFsd("requested", null, "UpdateFsdMode");
			return;
		}
		try
		{
			MarkPlayerDeathFatalIfObserved();
			StopInDutyMovementAfterDutyExit();
			_context.Grips.Capture(_context);
            _context.SummitLoopRequested = _multiLoopDriver.InfiniteLoop || _multiLoopDriver.TargetLoops>1;
            _attachedScenario.Update(framework);
			if (_attachedScenario is FarmingScenario { Directed:true,Session.PlanConfirmed:true } route)
            {
                var target=route.Session.Plan.Target!;
                _multiLoopDriver.SetTargets(Math.Max(1,target.Rounds),target.Rounds==0);
            }
			_lastStatus = _context.StatusLine ?? string.Empty;
			_lastStatusIsError = _context.StatusIsError;
			if (_context.Duty.IsInDuty && _context.EntryReadyForDuty && !_context.StatusIsError)
			{
				int floor = _context.Duty.Floor;
				if (floor > 0 && !_context.Duty.IsTransitioning && !_context.Duty.StateReadFailed && _context.Duty.DungeonId == _context.FarmingPlan?.DungeonId)
				{
					if (_firstFloor == 0) _firstFloor = floor;
					_highestFloor = Math.Max(_highestFloor, floor);
                    _metrics.Observe(_context.FarmingPlan, floor, Service.LocalPlayer?.ClassJob.RowId ?? 0,
                        _floorController.SessionStats.CurrentRun?.EffectiveTime.Ticks ?? 0, _context.Duty.PassageOpen);
                    if (_context.FarmingPlan.Mode != FarmingMode.Hoard)
                    {
                        try { _metrics.ObserveEnemies(); } catch { /* object table may change during zoning */ }
                    }
				}
				UpdateControllers(framework);
			}
			else
			{
				_floorController.SuspendBossMovement();
			}
			if (_context.TerminalStayRequested)
			{
				_lastStatus = _context.StatusLine ?? string.Empty;
				_lastStatusIsError = false;
				_multiLoopDriver.IncrementLoop();
				StopFsd("terminal-reward-confirmed", new
				{
					floor = _context.Duty.Floor,
					dungeonId = _context.Duty.DungeonId
				}, "UpdateFsdMode");
			}
			else
			{
				if (!_attachedScenario.IsComplete)
				{
					return;
				}
				if (_context.StatusIsError)
				{
					_floorController.CloseRunRecording("fsd-scenario-error", new
					{
						scenario = _attachedScenario.Name,
						status = (_context.StatusLine ?? string.Empty)
					});
					StopFsd("requested", null, "UpdateFsdMode");
				}
				else if ((_attachedScenario.RequiresDutyCompletionEvent && !_context.DutyCompletionObserved) || (_context.DutyFailureObserved && !_attachedScenario.RecoversDutyFailure))
				{
					string text = "Deep Dungeon run ended without a valid completion event; loop will not be counted.";
					_context.StatusLine = text;
					_context.StatusIsError = true;
					_lastStatus = text;
					_lastStatusIsError = true;
					_floorController.CloseRunRecording("fsd-scenario-error", new
					{
						scenario = _attachedScenario.Name,
						status = text
					});
					StopFsd("requested", null, "UpdateFsdMode");
				}
				else if (_attachedScenario is FarmingScenario { MetQuantity:true } target)
                {
                    if (target.CountsAsCycle) _multiLoopDriver.IncrementLoop();
                    _context.StatusLine=_lastStatus=target.Name+L10n.Text(" · 已达标，停止探索。"," · Target reached. Run complete.");
                    StopFsd("target-hoard-complete",new { received=target.Session.SacksReceived,
                        requested=target.Session.Plan.Target!.Quantity, saved=!target.CountsAsCycle },"UpdateFsdMode");
                }
                else if (_attachedScenario.CountsAsCycle && _multiLoopDriver.ShouldStopAfterCurrentRun())
				{
					string lastStopReason = _multiLoopDriver.LastStopReason;
					Service.Log.Info("[MultiLoop] Stopping FSD: " + lastStopReason);
					if (!string.IsNullOrWhiteSpace(lastStopReason))
					{
						_lastStatus = lastStopReason;
						_lastStatusIsError = _multiLoopDriver.LastStopWasError;
						_context.StatusLine = lastStopReason;
						_context.StatusIsError = _multiLoopDriver.LastStopWasError;
					}
					_floorController.CloseRunRecording("fsd-final-loop-complete", new
					{
						scenario = _attachedScenario.Name,
						completedLoops = _multiLoopDriver.CompletedLoops + 1,
						targetLoops = _multiLoopDriver.TargetLoops,
						infinite = _multiLoopDriver.InfiniteLoop,
						stopReason = lastStopReason,
						stopWasError = _multiLoopDriver.LastStopWasError
					});
					StopFsd("fsd-final-loop-complete", null, "UpdateFsdMode");
				}
				else if (_attachedScenario.ShouldLoop)
				{
					if (_attachedScenario.CountsAsCycle)
					{
						_multiLoopDriver.IncrementLoop();
                        if (_attachedScenario is FarmingScenario { Session.Plan.ClimbSeries:true } series)
                        {
                            var fresh=series.Session.NextClimb(_multiLoopDriver.CompletedLoops,
                                _context.TerminalRewardVerified, CreatedSaveProof.Current());
                            if (fresh==null)
                            {
                                _lastStatus=_context.StatusLine=L10n.Text("无法核对新一轮登顶条件，已停止并保留存档。",
                                    "Cannot verify the next climb. Stopped with saves kept.");
                                _lastStatusIsError=_context.StatusIsError=true;
                                StopFsd("climb-next-rejected",null,"UpdateFsdMode");
                                return;
                            }
                            _context.RecordDiagnostic?.Invoke("climb-fresh-round",new {
                                fresh.Plan.ClimbsDone, fresh.Plan.StartFloor, borrowed=series.Session.Plan.IsSavedClimb });
                            _scenarioFactory=()=>new FarmingScenario(fresh);
                        }
					}
					IPluginLog log = Service.Log;
					DefaultInterpolatedStringHandler defaultInterpolatedStringHandler = new DefaultInterpolatedStringHandler(38, 2);
					defaultInterpolatedStringHandler.AppendLiteral("[RunHost] Loop complete. Progress: (");
					defaultInterpolatedStringHandler.AppendFormatted(_multiLoopDriver.CompletedLoops);
					defaultInterpolatedStringHandler.AppendLiteral("/");
					defaultInterpolatedStringHandler.AppendFormatted(_multiLoopDriver.InfiniteLoop ? "∞" : ((object)_multiLoopDriver.TargetLoops));
					defaultInterpolatedStringHandler.AppendLiteral(")");
					log.Info(defaultInterpolatedStringHandler.ToStringAndClear());
					FloorPhaseController floorController = _floorController;
					string reason;
					if (_attachedScenario.CountsAsCycle)
					{
						reason = "fsd-loop-complete";
					}
					else
					{
						reason = (_attachedScenario.RecoversDutyFailure ? "fsd-restart-after-failure" : "fsd-floorset-continued");
					}
					if (_attachedScenario.CountsAsCycle || _attachedScenario.RecoversDutyFailure)
                        _metrics.EndAttempt(_attachedScenario.CountsAsCycle, _floorController.SessionStats.CurrentRun?.EffectiveTime.Ticks ?? 0);
                    if (_attachedScenario is FarmingScenario farming &&
                        farming.Session.TryPauseHoard(_attachedScenario.CountsAsCycle, _attachedScenario.RecoversDutyFailure,
                            _multiLoopDriver.CompletedLoops, _multiLoopDriver.TargetLoops, _multiLoopDriver.InfiniteLoop))
                    {
                        _lastStatus = L10n.Text("挖宝已暂停，继续后开始下一组。", "Hoard run paused before the next set.");
                        StopFsd("hoard-set-paused", null, "UpdateFsdMode");
                        return;
                    }
                    floorController.CloseRunRecording(reason, new
					{
						scenario = _attachedScenario.Name,
						completedLoops = _multiLoopDriver.CompletedLoops,
						targetLoops = _multiLoopDriver.TargetLoops,
						infinite = _multiLoopDriver.InfiniteLoop
					});
					try
					{
						_attachedScenario.Dispose();
					}
					catch
					{
					}
					try
					{
						_floorController.Dispose();
					}
					catch
					{
					}
					try
					{
						_exit.Dispose();
					}
					catch
					{
					}
					_inDutyControllersActive = false;
					ReleaseDutyAttemptEvents();
					try
					{
						_context?.Dispose();
					}
					catch
					{
					}
					DeepDungeonFloorsetTracker.Reset();
					_context = new RunContext(_encounters, _configuration, _dutyState, _detailedMapRunSnapshot ?? throw new InvalidOperationException("Detailed-map run snapshot was released before loop recreation."), _beginTemporaryZeroOffset, _endTemporaryZeroOffset);
					BindDutyAttemptEvents(_context);
					_floorController.Initialize(_context);
					_exit.Initialize(_context);
					_inDutyControllersActive = false;
					_attachedScenario = _scenarioFactory();
					_attachedScenario.Initialize(_context);
				}
				else
				{
					StopFsd("requested", null, "UpdateFsdMode");
				}
			}
		}
		catch (Exception ex)
		{
			Service.Log.Error($"[RunHost] DDH update error: {ex}");
			StopFsd("update-exception", new
			{
				error = ex.ToString()
			}, "UpdateFsdMode");
		}
	}

	private void UpdateControllers(IFramework framework)
	{
		if (_context == null || !_context.Duty.IsInDuty)
		{
			return;
		}
		bool assistModeActive = AssistModeActive;
		_inDutyControllersActive = true;
		bool isLeaveActive = _exit.IsLeaveActive;
		if (assistModeActive)
		{
			try
			{
				_exit.Evaluate();
			}
			catch (Exception value)
			{
				try
				{
					Service.Log.Error($"[RunHost] Exit policy error: {value}");
				}
				catch
				{
				}
			}
		}
		if (_exit.IsLeaveActive)
		{
			if (!isLeaveActive)
			{
				try
				{
					_floorController.CancelActiveMovement();
				}
				catch
				{
				}
				try
				{
					_context.Navigator.CancelAll();
				}
				catch
				{
				}
			}
			try
			{
				_exit.Update(framework);
				return;
			}
			catch (Exception value2)
			{
				try
				{
					Service.Log.Error($"[RunHost] Leave flow error: {value2}");
					return;
				}
				catch
				{
					return;
				}
			}
		}
		if (assistModeActive)
		{
			try
			{
				_floorController.Update(framework);
			}
			catch (Exception value3)
			{
				try
				{
					Service.Log.Error($"[RunHost] Floor controller error: {value3}");
					return;
				}
				catch
				{
					return;
				}
			}
		}
		if (assistModeActive)
		{
			_floorController.TickCombatChannel(out string _);
		}
	}

	private void SetDutyObservationBlock(string error)
	{
		string text = (string.IsNullOrWhiteSpace(error) ? "unknown error" : error);
		string text2 = "等待有效的副本观测：" + text;
		if (!(_dutyObservationBlock == text2))
		{
			_dutyObservationBlock = text2;
			_context?.RecordDiagnostic?.Invoke("duty-observation-unavailable", new
			{
				reason = text
			});
		}
	}

	private void MarkPlayerDeathFatalIfObserved()
	{
		if (_context == null || !_context.Duty.IsInDuty || _context.StatusIsError)
		{
			return;
		}
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null || !localPlayer.IsDead || _context.FarmingPlan != null)
		{
			return;
		}
		_context.MarkDutyFailed();
		if (_context.TryHoldFailedAttempt("角色死亡"))
		{
			_floorController.CancelActiveMovement();
			return;
		}
		FarmingPlan? farmingPlan = _context.FarmingPlan;
		if ((object)farmingPlan != null && (farmingPlan.Mode == FarmingMode.DeepProgression || farmingPlan.Mode == FarmingMode.SpeedLeveling))
		{
			_context.RunOptions.Update((RunOptions o) =>
			{
				o.LeaveMode = LeaveMode.Immediate;
			});
			_context.StatusLine = (farmingPlan.Mode == FarmingMode.SpeedLeveling || farmingPlan.SummitRush ? $"攻略死亡；退本后清理本任务存档并从第 {farmingPlan.StartFloor} 层重开。" : "攻略死亡；退本后清理本任务存档并从第一层重开。");
			_floorController.CancelActiveMovement();
			return;
		}
		string text = "Deep Dungeon run failed: player died; manual leave required.";
		_context.StatusLine = text;
		_context.StatusIsError = true;
		_lastStatus = text;
		_lastStatusIsError = true;
		_floorController.CloseRunRecording("player-death-fatal", new
		{
			floor = _context.Duty.Floor,
			dungeonId = _context.Duty.DungeonId,
			phase = _floorController.CurrentPhase.ToString(),
			status = _floorController.Status
		});
		try
		{
			_floorController.Dispose();
		}
		catch
		{
		}
		try
		{
			_exit.Dispose();
		}
		catch
		{
		}
		try
		{
			_context.Navigator.CancelAll();
		}
		catch
		{
		}
		_inDutyControllersActive = false;
		Service.Log.Warning("[RunHost] Deep Dungeon run marked fatal because the local player died.");
	}

	private void StopInDutyMovementAfterDutyExit()
	{
		RunContext context = _context;
		if (context != null && !context.Duty.IsInDuty && _inDutyControllersActive)
		{
			try
			{
				_floorController.CancelActiveMovement();
			}
			catch
			{
			}
			try
			{
				context.Navigator.CancelAll();
			}
			catch
			{
			}
			_inDutyControllersActive = false;
		}
	}

	public void SetFarmingTargets(bool hoard, bool gold, bool silver, bool bronze)
	{
		if (_attachedScenario is FarmingScenario { Session: var session } && session.TrySetTargets(new FarmingTargets(hoard, gold, silver, bronze)))
		{
			_context?.RunOptions.Update((RunOptions o) =>
			{
				o.BandedEnabled = hoard;
				o.OpenGold = gold;
				o.OpenSilver = silver;
				o.OpenBronze = bronze;
			});
		}
	}

	public void SetCycleTargets(int cycles, bool infinite)
	{
		if (ActiveFarming?.Session.Plan is { IsSavedClimb:true } or { ClimbSeries:true } or
            { IsTeam:true, Mode:FarmingMode.DeepProgression } || ActiveFarming?.Directed==true) return;
		_multiLoopDriver?.SetTargets(cycles, infinite);
	}

	public (bool running, string scenario, int completed, int target, bool infinite, bool inDuty, uint dungeonId, byte floor, bool passageOpen) GetStatusSnapshot()
	{
		if (!_isFsdMode || _context == null)
		{
			return (running: false, scenario: string.Empty, completed: 0, target: 0, infinite: false, inDuty: false, dungeonId: 0u, floor: 0, passageOpen: false);
		}
		DutyState duty = _context.Duty;
		return (running: true, scenario: CurrentScenarioName, completed: CompletedLoops, target: TargetLoops, infinite: Infinite, inDuty: duty.IsInDuty, dungeonId: duty.DungeonId, floor: duty.Floor, passageOpen: duty.PassageOpen);
	}

	private void NormalizeLegacyEndMode()
	{
		try
		{
			if (_configuration.NecromancerFsdEndMode != 0)
			{
				_configuration.NecromancerFsdEndMode = 0;
				_configuration.Save();
			}
		}
		catch
		{
		}
	}

	public void Dispose()
	{
		StopFsd("requested", null, "Dispose");
		ReleaseDutyAttemptEvents();
		try
		{
			_floorController.Dispose();
		}
		catch
		{
		}
		try
		{
			_exit.Dispose();
		}
		catch
		{
		}
	}

	private void BindDutyAttemptEvents(RunContext context)
	{
		context.Metrics = _metrics;
		ReleaseDutyAttemptEvents();
		lock (_dutyAttemptEventLock)
		{
			long generation = ++_nextDutyAttemptGeneration;
			Action<IDutyStateEventArgs> dutyCompletedDelegate = (IDutyStateEventArgs args) =>
			{
				OnDutyCompleted(context, generation, args);
			};
			Action<IDutyStateEventArgs> dutyWipedDelegate = (IDutyStateEventArgs args) =>
			{
				OnDutyWiped(context, generation, args);
			};
			context.Activity=new DutyActivity(context,generation,_activitySource,ActivityNotice);
            _activityFault=false;
            _activeDutyAttemptGeneration = generation;
			_activeDutyAttemptContext = context;
			_dutyCompletedHandler = dutyCompletedDelegate;
			_dutyWipedHandler = dutyWipedDelegate;
			try
			{
				DutyEvents.Completed += dutyCompletedDelegate;
				DutyEvents.Wiped += dutyWipedDelegate;
			}
			catch
			{
				try
				{
					DutyEvents.Completed -= dutyCompletedDelegate;
				}
				catch
				{
				}
				try
				{
					DutyEvents.Wiped -= dutyWipedDelegate;
				}
				catch
				{
				}
				_activeDutyAttemptGeneration = 0L;
				_activeDutyAttemptContext = null;
				_dutyCompletedHandler = null;
				_dutyWipedHandler = null;
				throw;
			}
		}
	}

	private void ReleaseDutyAttemptEvents()
	{
		lock (_dutyAttemptEventLock)
		{
			_activeDutyAttemptContext?.Activity?.Dispose();
            Action<IDutyStateEventArgs> dutyCompletedHandler = _dutyCompletedHandler;
			Action<IDutyStateEventArgs> dutyWipedHandler = _dutyWipedHandler;
			if (dutyCompletedHandler == null && dutyWipedHandler == null)
			{
				return;
			}
			_activeDutyAttemptGeneration = 0L;
			_activeDutyAttemptContext = null;
			_dutyCompletedHandler = null;
			_dutyWipedHandler = null;
			try
			{
				if (dutyCompletedHandler != null)
				{
					DutyEvents.Completed -= dutyCompletedHandler;
				}
			}
			catch (Exception value)
			{
				try
				{
					Service.Log.Error($"[RunHost] Failed to unsubscribe DutyCompleted for the duty attempt: {value}");
				}
				catch
				{
				}
			}
			try
			{
				if (dutyWipedHandler != null)
				{
					DutyEvents.Wiped -= dutyWipedHandler;
				}
			}
			catch (Exception value2)
			{
				try
				{
					Service.Log.Error($"[RunHost] Failed to unsubscribe DutyWiped for the duty attempt: {value2}");
				}
				catch
				{
				}
			}
		}
	}

	private void OnDutyCompleted(RunContext attemptContext, long attemptGeneration, IDutyStateEventArgs args)
	{
		lock (_dutyAttemptEventLock)
		{
			try
			{
				if (!CanAcceptDutyAttemptEvent(attemptContext, attemptGeneration, args, out string rejectionReason))
				{
					RecordRejectedDutyAttemptEvent("DutyCompleted", attemptGeneration, args, rejectionReason);
					return;
				}
				IPlayerCharacter localPlayer = Service.LocalPlayer;
				if (localPlayer != null && localPlayer.IsDead && attemptContext.FarmingPlan == null)
				{
					MarkDutyWipeFatal(attemptContext, "Deep Dungeon run failed: duty completion event arrived while the player was dead.");
					return;
				}
				attemptContext.MarkDutyCompleted();
				_floorController.RecordReplayEvent("duty-completed", new
				{
					attemptGeneration = attemptGeneration,
					floor = attemptContext.Duty.Floor,
					playerAvailable = (localPlayer != null),
					playerHp = localPlayer?.CurrentHp,
					inCombat = Service.Condition[ConditionFlag.InCombat]
				});
			}
			catch (Exception value)
			{
				try
				{
					Service.Log.Error($"[RunHost] DutyCompleted handler failed: {value}");
				}
				catch
				{
				}
			}
		}
	}

	private void OnDutyWiped(RunContext attemptContext, long attemptGeneration, IDutyStateEventArgs args)
	{
		lock (_dutyAttemptEventLock)
		{
			try
			{
				if (!CanAcceptDutyAttemptEvent(attemptContext, attemptGeneration, args, out string rejectionReason))
				{
					RecordRejectedDutyAttemptEvent("DutyWiped", attemptGeneration, args, rejectionReason);
				}
				else
				{
					MarkDutyWipeFatal(attemptContext, "Deep Dungeon run failed: duty wipe observed; manual leave required.");
				}
			}
			catch (Exception value)
			{
				try
				{
					Service.Log.Error($"[RunHost] DutyWiped handler failed: {value}");
				}
				catch
				{
				}
			}
		}
	}

	private bool CanAcceptDutyAttemptEvent(RunContext attemptContext, long attemptGeneration, IDutyStateEventArgs args, out string rejectionReason)
	{
		if (!_isFsdMode)
		{
			rejectionReason = "host-inactive";
			return false;
		}
		if (attemptGeneration == 0L || attemptGeneration != _activeDutyAttemptGeneration)
		{
			rejectionReason = "stale-generation";
			return false;
		}
		if (attemptContext != _activeDutyAttemptContext || attemptContext != _context)
		{
			rejectionReason = "stale-context";
			return false;
		}
		if (!attemptContext.Duty.IsInDuty || attemptContext.Duty.DungeonId == 0)
		{
			rejectionReason = "attempt-not-in-duty";
			return false;
		}
		uint rowId = args.TerritoryType.RowId;
		if (rowId == 0 || rowId != Service.ClientState.TerritoryType)
		{
			rejectionReason = "event-territory-not-current";
			return false;
		}
		if (!DungeonCatalog.TryGetByTerritoryId(rowId, out DungeonData dungeon) || dungeon.DungeonId != attemptContext.Duty.DungeonId)
		{
			rejectionReason = "event-duty-mismatch";
			return false;
		}
		rejectionReason = string.Empty;
		return true;
	}

	private static void RecordRejectedDutyAttemptEvent(string eventName, long attemptGeneration, IDutyStateEventArgs args, string rejectionReason)
	{
		try
		{
			Service.Log.Warning($"[RunHost] Rejected {eventName} for duty attempt {attemptGeneration}: {rejectionReason}; territory={args.TerritoryType.RowId}, contentFinder={args.ContentFinderCondition.RowId}, eventHandler={args.EventHandlerId}");
		}
		catch
		{
		}
	}

	private void MarkDutyWipeFatal(RunContext context, string status)
	{
		try
		{
			if (context.StatusIsError)
			{
				return;
			}
			context.MarkDutyFailed();
			if (context.TryHoldFailedAttempt("攻略失败"))
			{
				_floorController.CancelActiveMovement();
				return;
			}
			FarmingPlan? farmingPlan = context.FarmingPlan;
			if ((object)farmingPlan != null && (farmingPlan.Mode == FarmingMode.DeepProgression || farmingPlan.Mode == FarmingMode.SpeedLeveling))
			{
				context.RunOptions.Update((RunOptions o) =>
				{
					o.LeaveMode = LeaveMode.Immediate;
				});
				context.StatusLine = farmingPlan.IsSavedClimb ? L10n.Text("接手登顶失败，退本后保留原档。", "Climb failed. Leaving and keeping the save.")
					: farmingPlan.IsTeam ? "组队攻略失败，退本并保留存档。" : (farmingPlan.Mode == FarmingMode.SpeedLeveling || farmingPlan.SummitRush ? $"攻略失败；退本后从第 {farmingPlan.StartFloor} 层重开。" : "攻略失败；退本后从第一层重开。");
				_floorController.CancelActiveMovement();
				return;
			}
			context.StatusLine = status;
			context.StatusIsError = true;
			_lastStatus = status;
			_lastStatusIsError = true;
			try
			{
				_floorController.CloseRunRecording("duty-wipe-fatal", new
				{
					floor = context.Duty.Floor,
					dungeonId = context.Duty.DungeonId,
					phase = _floorController.CurrentPhase.ToString(),
					status = _floorController.Status
				});
			}
			catch (Exception value)
			{
				try
				{
					Service.Log.Error($"[RunHost] Failed to close run recording after DutyWiped: {value}");
				}
				catch
				{
				}
			}
			try
			{
				_floorController.Dispose();
			}
			catch
			{
			}
			try
			{
				_exit.Dispose();
			}
			catch
			{
			}
			try
			{
				context.Navigator.CancelAll();
			}
			catch
			{
			}
			_inDutyControllersActive = false;
			Service.Log.Warning("[RunHost] Deep Dungeon run marked fatal because DutyWiped was observed.");
		}
		catch (Exception value2)
		{
			try
			{
				Service.Log.Error($"[RunHost] Failed to apply fatal DutyWiped state: {value2}");
			}
			catch
			{
			}
		}
	}
}
