#nullable enable
#nullable disable warnings
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.ClientState.Statuses;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Actions;
using DeepDungeon.Fsd.Dalamud.Encounter;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Map;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Dalamud.moveHelper;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

public sealed class FloorPhaseController
{
	private readonly record struct NativeIntuitionState(bool IsActive, int Count, bool IsUsable);

	private RunContext? _ctx;

	private TerminalRoomController? _terminalRooms;
    internal Action<uint, int>? SummitReached { get; set; }

    private int _observedOrthosFloor;
    private bool _gazeActive, _itemsSealed, _petrified, _confused;
    private int? _serenityCount;
    private DateTime _nextGazeSample, _nextStatusSample;

    // Record the actual next-frame rotation as well as the requested one. A turn
    // command by itself is not proof that the client kept facing that direction.
    private unsafe void ObserveOrthosSafety(InstanceContentDeepDungeon* dd)
    {
        int floor = dd->Floor;
        if (dd->DeepDungeonId != 3 || floor is not (>= 81 and <= 89 or >= 91 and <= 98) ||
            Service.LocalPlayer is not { IsDead:false } player)
        {
            _observedOrthosFloor = 0;
            return;
        }
        bool entered = _observedOrthosFloor != floor;
        var now = DateTime.UtcNow;
        var host = _ctx?.Encounters as EncounterMechanicHost;
        var turn = host?.GazeTurn;
        if (entered || turn.HasValue != _gazeActive || (turn.HasValue && now >= _nextGazeSample))
        {
            _nextGazeSample = now.AddMilliseconds(350);
            if (turn.HasValue || (_gazeActive && !entered))
                RecordReplayEvent("orthos-gaze",new
                {
                    floor, active = turn.HasValue, actionId = turn?.Action, directions = turn?.Count,
                    requested = turn?.Heading, observed = player.Rotation, margin = turn?.Margin,
                    facing = host?.GazeFacing, source=host?.GazeSource,
                    fearReceiptUtc=host?.FearReceiptUtc, facingAtReceipt=host?.FacingAtReceipt,
                    confused=player.StatusList.Any(s=>s.StatusId is 11 or 1047 or 1283),
                    remaining = turn?.Remaining, casting = player.IsCasting, target = _ctx?.CombatAssist.SelectedId
                });
            _gazeActive = turn.HasValue;
        }
        if (!entered && now < _nextStatusSample) return;
        _nextStatusSample = now.AddMilliseconds(250);
        bool sealedItems = false, stone = false, confused = false;
        foreach (var status in player.StatusList)
        {
            sealedItems |= status.StatusId == 1094;
            confused |= status.StatusId is 11 or 1047 or 1283;
            stone |= status.StatusId is 1 or 610 or 1511 or 3007 or 4445 or 4891 or 437 or 1417 or 4537 or 5058;
        }
        const int slot = (int)FloorInitPlanner.SerenityPomanderSlotIndex;
        var items = dd->Items;
        int? serenityCount = slot < items.Length ? items[slot].Count : null;
        if (entered || _itemsSealed != sealedItems || _petrified != stone || _confused != confused || _serenityCount != serenityCount)
        {
            _serenityCount = serenityCount;
            _observedOrthosFloor = floor;
            _itemsSealed = sealedItems;
            _petrified = stone;
            _confused = confused;
            RecordReplayEvent("orthos-floor-safety",new { floor, itemsSealed=sealedItems, petrified=stone, confused,
                hp=player.CurrentHp, offset=CombatPositionNavigation.CurrentYOffset,
                banId=dd->DeepDungeonBanId, serenityCount,
                serenityUsable=slot < items.Length ? (bool?)items[slot].IsUsable : null });
        }
    }

	private readonly IFloorEvidenceObserver? _floorEvidenceObserver;

	private readonly IRunTelemetryObserver? _runTelemetryObserver;

	private readonly Func<IBossMovementStrategy>? _spinBossMovementFactory;

	private readonly string _hostVersion;

	private readonly NativeDeepDungeonLogMessageSource _logMessageSource;

	private NavigationHelper? _navHelper;

	private ChatWatchers? _chatWatchers;

	private DeepDungeonRunRecorder? _runRecorder;

	private FloorEvidenceJournal? _floorEvidenceJournal;

	private readonly PomanderManager _pomanderManager = new PomanderManager();

	private readonly EnemyChaseHelper _chaseHelper = new EnemyChaseHelper();

	private FloorPhase _phase;

	private FloorExplorationController? _floorRuntime;

	private readonly PassageDestinationResolver _passageDestination = new PassageDestinationResolver();

	private long _nextFloorGeneration;

	private string _status = "Idle";

	private bool _wasTransitioning;

	private byte _lastGraphPendingFloor = byte.MaxValue;

	private uint _lastGraphPendingDungeonId;

	private byte _lastEoMapFailureFloor = byte.MaxValue;

	private uint _lastEoMapFailureDungeonId;

	private uint _lastEoMapFailureTerritory;

	private byte _lastEoMapFailureLayout;

	private string _lastEoMapFailureKey = string.Empty;

	private string _lastEoMapFailureError = string.Empty;

	private NativeIntuitionState? _lastNativeIntuitionState;

	private bool _nativeIntuitionActive;

	private bool _nativeIntuitionSampleAvailable;

	private bool? _lastNativeIntuitionReadAvailable;

	private DateTime _nextNativeIntuitionPollAt = DateTime.MinValue;

	private DateTime _lastObjectEvidenceTelemetryAt = DateTime.MinValue;

	private DateTime _lastObjectEvidenceUnavailableAt = DateTime.MinValue;

	private static readonly TimeSpan NativeIntuitionPollInterval = TimeSpan.FromMilliseconds(250L);

	private (uint Dungeon, byte Floor) _intuitionScope;

	private bool _observingInheritance;

	private bool? _earlyIntuitionResult;

	private long _intuitionScopeStartedAt;

	private bool _intuitionScopeDuringTransition;

	private bool _waitingForRevival, _raisingWhenDead;

	public FloorPhase CurrentPhase => _phase;

	internal Vector3? CameraChestPosition => _floorRuntime?.CameraChestPosition;

	internal FloorActivityProjection? GetActivityProjection()
	{
		return _floorRuntime?.GetActivityProjection(_phase);
	}

	internal PendingFloorItemUse? PendingMovementItem => _floorRuntime is { IsDisposed: false } active ? active.ItemUse.Pending : null;

    internal bool ForceMovementInteractionProtected => _floorRuntime != null && !_floorRuntime.IsDisposed && _floorRuntime.ForceMovementInteractionProtected;

	internal SprintFloorPriority SprintPriority(DateTime now) =>
		_floorRuntime is { IsDisposed: false } active ? active.SprintPriority(now) : default;

	internal bool UsesEncounterCoordination
	{
		get
		{
			FloorExplorationController floorRuntime = _floorRuntime;
			if (floorRuntime != null && !floorRuntime.IsDisposed)
			{
				FloorBossController boss = floorRuntime.Boss;
				if (boss != null && !boss.UsesSpinStrategy)
				{
					return floorRuntime.UsesEncounterCoordination;
				}
			}
			return false;
		}
	}

	internal bool BossRequestsNorthCamera
	{
		get
		{
			FloorExplorationController? floorRuntime = _floorRuntime;
			if (floorRuntime == null)
			{
				return false;
			}
			return floorRuntime.Boss?.RequestsNorthCamera == true;
		}
	}

    internal bool BlockingBossReengage(uint dungeon,int floor) =>
        _floorRuntime is { IsDisposed:false,Kind:FloorRuntimeKind.Boss,Boss.Reentry.Holding:true } current &&
        current.DungeonId==dungeon && current.Floor==floor;

	internal bool UsesOrbitOn(uint dungeon, int floor) =>
        _floorRuntime is { IsDisposed: false, Kind: FloorRuntimeKind.Boss, Boss.UsesSpinStrategy: true } active
        && active.DungeonId == dungeon && active.Floor == floor;

    internal object? BossMovementSnapshot
	{
		get
		{
			FloorExplorationController floorRuntime = _floorRuntime;
			if (floorRuntime == null || floorRuntime.Kind != FloorRuntimeKind.Boss || floorRuntime.IsDisposed)
			{
				return null;
			}
			return new
			{
				strategy = floorRuntime.Boss.MovementStrategyName,
				running = floorRuntime.Boss.MovementStarted,
				northCamera = floorRuntime.Boss.RequestsNorthCamera,
				combatReady = floorRuntime.Boss.AllowsCombatAssist
			};
		}
	}

	public string Status => _status;

	public string? RunRecorderPath => _runRecorder?.FilePath;

	public ObjectiveArbiterDecision CurrentObjectiveDecision => _floorRuntime?.Objectives.ObjectiveDecision ?? default(ObjectiveArbiterDecision);

	public bool AllowsCombatChannel
	{
		get
		{
			FloorExplorationController floorRuntime = _floorRuntime;
			if (floorRuntime != null && !floorRuntime.IsDisposed)
			{
				if (!Service.Condition[ConditionFlag.InCombat])
				{
					if (floorRuntime.ActiveHoardBlocker) return true;
                    if (_floorRuntime.Objectives.HasObjectiveDecision)
					{
						return _floorRuntime.Objectives.ObjectiveDecision.Channels.Combat != CommandChannelPermission.Blocked;
					}
					return false;
				}
				return true;
			}
			return false;
		}
	}

	public bool AllowsMovementChannel
	{
		get
		{
			FloorExplorationController? floorRuntime = _floorRuntime;
			if (floorRuntime != null && floorRuntime.Objectives.HasObjectiveDecision)
			{
				return _floorRuntime.Objectives.ObjectiveDecision.Channels.Movement != CommandChannelPermission.Blocked;
			}
			return false;
		}
	}

	public bool AllowsTransitionChannel
	{
		get
		{
			FloorExplorationController? floorRuntime = _floorRuntime;
			if (floorRuntime != null && floorRuntime.Objectives.HasObjectiveDecision)
			{
				return _floorRuntime.Objectives.ObjectiveDecision.Channels.Transition == CommandChannelPermission.PrimaryObjective;
			}
			return false;
		}
	}

	public bool AllowsChestSidecarInteraction
	{
		get
		{
			FloorExplorationController? floorRuntime = _floorRuntime;
			if (floorRuntime != null && floorRuntime.Objectives.HasObjectiveDecision)
			{
				return _floorRuntime.Objectives.ObjectiveDecision.Channels.Interaction != CommandChannelPermission.Blocked;
			}
			return false;
		}
	}

	public Vector3? CachedHoardIndicatorPos => _ctx?.Knowledge.Floor?.ExactHoardPosition;

	public IReadOnlyList<Vector3> ObservedSightTrapPositions => _floorRuntime?.ObservedSightTrapPositions ?? Array.Empty<Vector3>();

	private unsafe void RecordBossCombatSnapshot(byte floor, IPlayerCharacter player)
	{
		ActionManager* ptr = ActionManager.Instance();
		bool flag = DeepDungeonHelper.TryGetRecoveryPotionForCurrentDungeon(out uint itemId, out string _);
		RecordReplayEvent("boss-combat-snapshot", new
		{
			floor = floor,
            swords = floor == 99 && _ctx?.Encounters is EncounterMechanicHost host ? host.SwordDiagnostic : null,
			player = new
			{
				hp = player.CurrentHp,
				maxHp = player.MaxHp,
				job = player.ClassJob.RowId,
				position = new
				{
					player.Position.X,
					player.Position.Y,
					player.Position.Z
				},
				Rotation = player.Rotation,
				IsDead = player.IsDead,
				IsCasting = player.IsCasting,
				CastActionId = player.CastActionId,
				statuses = player.StatusList.Select((IStatus s) => new { s.StatusId, s.Param, s.RemainingTime }).ToArray()
			},
			inCombat = Service.Condition[ConditionFlag.InCombat],
			animationLock = ((ptr != null) ? new float?(ptr->AnimationLock) : ((float?)null)),
			itemDispatchReady = PomanderManager.CanDispatchItemRequest(),
			targetId = (Service.TargetManager.Target?.GameObjectId ?? 0),
			targetProvider = _ctx?.CombatAssist.TargetSource,
			selectedTargetId = _ctx?.CombatAssist.SelectedId,
			pendingItem = _floorRuntime.ItemUse.Pending?.Key,
			strengthStock = _pomanderManager.GetCount(2u),
			steelStock = _pomanderManager.GetCount(3u),
			hasteStock = _pomanderManager.GetCount(11u),
			strengthUsable = _pomanderManager.IsUsable(2u),
			steelUsable = _pomanderManager.IsUsable(3u),
			recoveryPotion = (flag ? new uint?(itemId) : ((uint?)null)),
			recoveryPotionReady = (flag && FsdItemExecutor.IsItemReady(itemId)),
			enemies = (from e in Service.GameObjects.OfType<IBattleNpc>()
				select new
				{
					id = e.GameObjectId,
					BaseId = e.BaseId,
					SubKind = e.SubKind,
					hp = e.CurrentHp,
					maxHp = e.MaxHp,
					IsTargetable = e.IsTargetable,
					IsDead = e.IsDead,
					IsCasting = e.IsCasting,
					CastActionId = e.CastActionId,
					castRemaining = e.TotalCastTime - e.CurrentCastTime,
					statuses = e.StatusList.Select((IStatus s) => new { s.StatusId, s.Param, s.RemainingTime }).ToArray(),
					position = new
					{
						e.Position.X,
						e.Position.Y,
						e.Position.Z
					}
				}).ToArray(),
			roots = ((floor == 20) ? (from e in Service.GameObjects
				where e.BaseId == 2014795
				select new
				{
					id = e.GameObjectId,
					BaseId = e.BaseId,
					Rotation = e.Rotation,
					position = new
					{
						e.Position.X,
						e.Position.Y,
						e.Position.Z
					}
				}).ToArray() : null)
		});
	}

	internal int RescueRoom => _floorRuntime?.RescueRoom ?? -1;
    internal bool IsRescueUnsafe => _floorRuntime?.IsRescueUnsafe==true;
    internal void InterruptForManual()
    {
        CancelActiveMovement();
        _floorRuntime?.InterruptForManual();
        _chaseHelper.Reset();
        _ctx?.EntryView.Clear();
        _nextNativeIntuitionPollAt=default;
    }

    public void SuspendBossMovement()
	{
		_floorRuntime?.Boss?.SuspendMovement();
	}

	internal void SuspendForMissingDutyObservation()
	{
		_observingInheritance = false;
		_nativeIntuitionSampleAvailable = false;
		_nextNativeIntuitionPollAt = DateTime.MinValue;
		_floorRuntime?.Survey.CancelInheritedObservation();
		CancelActiveMovement();
	}

	public FloorPhaseController(NativeDeepDungeonLogMessageSource logMessageSource, IFloorEvidenceObserver? floorEvidenceObserver = null, IRunTelemetryObserver? runTelemetryObserver = null, Func<IBossMovementStrategy>? spinBossMovementFactory = null, string? hostVersion = null)
	{
		_logMessageSource = logMessageSource ?? throw new ArgumentNullException("logMessageSource");
		_floorEvidenceObserver = floorEvidenceObserver;
		_runTelemetryObserver = runTelemetryObserver;
		_spinBossMovementFactory = spinBossMovementFactory;
		_hostVersion = hostVersion ?? typeof(FloorPhaseController).Assembly.GetName().Version?.ToString() ?? "unknown";
	}

	public void Initialize(RunContext context)
	{
		Dispose();
		ResetDeathObservation();
		_ctx = context;
		_intuitionScope = default;
		_earlyIntuitionResult = null;
		_intuitionScopeDuringTransition = false;
		_observingInheritance = false;
		context.RecordDiagnostic = RecordReplayEvent;
		_chaseHelper.CanSelectNewTarget = context.CanSelectNewCombatTarget;
		_navHelper = new NavigationHelper(_ctx.Navigator);
		_terminalRooms = new TerminalRoomController(context, _navHelper, (string status) =>
		{
			_status = status;
		}, RecordReplayEvent, DestroyFloorRuntime, _logMessageSource);
		DisposeChatWatchers();
		_chatWatchers = new ChatWatchers(_logMessageSource);
		_chatWatchers.StateChanged += OnChatWatchersStateChanged;
        if(TwTrace.Enabled)_chatWatchers.GoldNotification+=ObserveGold;
		CloseRunRecording("controller-reinitialized");
		_chaseHelper.Reset();
		_phase = FloorPhase.FloorSetup;
		_wasTransitioning = false;
		_lastGraphPendingFloor = byte.MaxValue;
		_lastGraphPendingDungeonId = 0u;
		_lastNativeIntuitionState = null;
		_nativeIntuitionActive = false;
		_nativeIntuitionSampleAvailable = false;
		_lastNativeIntuitionReadAvailable = null;
		_nextNativeIntuitionPollAt = DateTime.MinValue;
		_lastObjectEvidenceTelemetryAt = DateTime.MinValue;
		_lastObjectEvidenceUnavailableAt = DateTime.MinValue;
		_floorRuntime?.ResetPermissionBlocks();
		_floorRuntime?.ResetEngagedTargetProgress();
		_runRecorder = new DeepDungeonRunRecorder(BuildRecorderSessionName(), _hostVersion);
		try
		{
			_floorEvidenceJournal = new FloorEvidenceJournal(_floorEvidenceObserver);
			Service.Log.Info("[FloorEvidenceJournal] Local raw journal -> " + _floorEvidenceJournal.FilePath);
		}
		catch (Exception value)
		{
			_floorEvidenceJournal = null;
			Service.Log.Error($"[FloorEvidenceJournal] Initialization failed; floor evidence will not be recorded: {value}");
		}
		_status = "Initialized";
		RunContext? ctx = _ctx;
		TwTrace.Attach(_runRecorder);
        RecordReplayEvent("controller-initialized", new
		{
			mode = ((ctx != null && ctx.Duty.IsInDuty) ? "in-duty" : "unknown"),
			hostVersion = _hostVersion,
			recorderFile = Path.GetFileName(_runRecorder.FilePath)
		});
		Service.Log.Info("[FloorPhase] Controller initialized");
		Service.Log.Info("[FloorPhase] DD run recorder -> " + _runRecorder.FilePath);
	}

	internal void BeginFrameworkUpdate()
	{
		_ctx?.ChestInteraction?.BeginFrameworkUpdate();
        TwTrace.Drain(_runRecorder);
	}

    public void Update(IFramework framework)
    {
        var source=_floorRuntime;
        source?.BeginHoardFrame();
        try { UpdateFloor(framework); }
        finally { source?.EndHoardFrame(); }
    }

    private unsafe void UpdateFloor(IFramework _)
    {
		_floorRuntime?.ItemUse.BeginUpdate();
		if (_ctx == null || _terminalRooms == null)
		{
			return;
		}
		if (!_ctx.Duty.IsInDuty)
		{
			ResetDeathObservation();
			_terminalRooms.Suspend();
			DestroyFloorRuntime(0, "outside-duty");
			_intuitionScope = default;
			_nativeIntuitionSampleAvailable = false;
			return;
		}
		EventFramework* ptr = EventFramework.Instance();
		if (ptr == null)
		{
			SuspendForMissingDutyObservation();
			_floorRuntime?.Objectives.ClearObjectiveDecision();
			return;
		}
		InstanceContentDeepDungeon* instanceContentDeepDungeon = ptr->GetInstanceContentDeepDungeon();
		if (instanceContentDeepDungeon == null)
		{
			SuspendForMissingDutyObservation();
			_floorRuntime?.Objectives.ClearObjectiveDecision();
			return;
		}
		try
		{
			bool flag = _ctx.Duty.IsTransitioning || instanceContentDeepDungeon->Floor == 0;
			ObserveDutyTransitionState(instanceContentDeepDungeon->Floor, flag);
			if (TryMarkPlayerDeathFatal(instanceContentDeepDungeon))
			{
				if (_ctx.FarmingPlan == null)
				{
					DestroyFloorRuntime(instanceContentDeepDungeon->Floor, "player-death");
				}
				return;
			}
			if (flag)
			{
				if (!_intuitionScopeDuringTransition)
				{
					_observingInheritance = false;
				}
				_terminalRooms.Suspend();
				DestroyFloorRuntime(instanceContentDeepDungeon->Floor, "transitioning");
				_status = "Waiting for map to load...";
				_navHelper?.Cancel();
				return;
			}
			ObserveIntuitionScope(instanceContentDeepDungeon);
			_intuitionScopeDuringTransition = false;
			if (!IsLoadedFloorReady(instanceContentDeepDungeon))
			{
				_terminalRooms.Suspend();
				DestroyFloorRuntime(instanceContentDeepDungeon->Floor, "floor-not-ready");
				_status = "Waiting for floor state...";
				_navHelper?.Cancel();
				return;
			}
            _ctx.LanternSession?.Loaded(instanceContentDeepDungeon->DeepDungeonId, instanceContentDeepDungeon->Floor,
			Environment.TickCount64, RecordReplayEvent);
            ObserveOrthosSafety(instanceContentDeepDungeon);
			bool flag2 = !_ctx.Duty.IsBossFloor;
			if (DeepDungeonFloorClassifier.Classify(instanceContentDeepDungeon->DeepDungeonId, instanceContentDeepDungeon->Floor) == DeepDungeonFloorKind.Result)
			{
				_terminalRooms.UpdateResultRoom(SummitReached);
			}
			else
			{
				if (_terminalRooms.TryUpdatePt99ResultTransfer(instanceContentDeepDungeon) || _terminalRooms.TryUpdateEo99ResultTransfer(instanceContentDeepDungeon))
				{
					return;
				}
				_terminalRooms.Suspend();
				bool nativeIntuitionActive = false;
				if (flag2 && !TryGetNativeIntuitionState(out nativeIntuitionActive))
				{
					_observingInheritance = false;
				}
				if (_floorRuntime != null && (_floorRuntime.Floor != instanceContentDeepDungeon->Floor || _floorRuntime.DungeonId != instanceContentDeepDungeon->DeepDungeonId))
				{
					DestroyFloorRuntime(instanceContentDeepDungeon->Floor, "floor-changed");
				}
				if (_floorRuntime == null && !TryBuildFloorRuntime(instanceContentDeepDungeon))
				{
					return;
				}
				FloorExplorationController floorRuntime = _floorRuntime;
				if (floorRuntime == null || floorRuntime.IsDisposed)
				{
					return;
				}
				floorRuntime.RunTelemetry?.SampleStable(DateTime.UtcNow);
				floorRuntime.ResolvePendingFloorItemUse(instanceContentDeepDungeon);
                floorRuntime.Items.SampleItems(instanceContentDeepDungeon);
                // Run before chest interaction and normal target selection, including floor setup.
                if ((_phase == FloorPhase.FloorActive || _phase == FloorPhase.FloorSetup) &&
                    floorRuntime.TryEvadeZaghnal(instanceContentDeepDungeon))
            {
                if (_ctx.Revival.Applies(_ctx.Duty.DungeonId,_ctx.Duty.Floor))
                    _ctx.Revival.DuringEscape(CombatTargetingHelpers.CombatActive() && EnemyChaseHelper.CountAggroedHostiles()>0);
                _ctx.Rescue.Yield();
                return;
            }
				if (floorRuntime.Kind == FloorRuntimeKind.Normal && !RefreshFloorObjectEvidence(instanceContentDeepDungeon, floorRuntime))
				{
					return;
				}
				if (!_observingInheritance)
				{
					floorRuntime.Survey.CancelInheritedObservation();
				}
				floorRuntime.Survey.ResolveInheritedIntuition();
				if (floorRuntime.Survey.InheritedIntuitionDecision.HasValue)
				{
					_observingInheritance = false;
				}
				floorRuntime.ObserveFloorRuntimeNativeIntuitionEdge();
				if (floorRuntime.UsesSiteCoordination)
				{
					floorRuntime.IngestKnowledge(instanceContentDeepDungeon);
				}
                if (floorRuntime.Kind==FloorRuntimeKind.Normal)
                    _ctx.Revival.BindParty(_ctx.FarmingPlan,floorRuntime.DungeonId,floorRuntime.Floor,Service.LocalPlayer);
                if (floorRuntime.UsesSiteCoordination && _phase == FloorPhase.FloorActive)
				{
                    if (floorRuntime.RecoverAfterRevival(instanceContentDeepDungeon)) return;
                    if (floorRuntime.TryPartyReturn(instanceContentDeepDungeon)) return;
                    floorRuntime.PrepareNormalDecision(instanceContentDeepDungeon);
				}
				if (_ctx.StatusIsError || floorRuntime.TryFinishHarvest(instanceContentDeepDungeon))
				{
					return;
				}
				if (floorRuntime.TryUseHohMagicite(instanceContentDeepDungeon))
				{
					CancelActiveMovement();
					return;
				}
				// EO leveling only summons on boss floors; do not scan for a forbidden trash summon.
				floorRuntime.RefreshObjectiveDecision(instanceContentDeepDungeon);
				if (DeepDungeon.Fsd.Dalamud.Coord.FixedPartyRuntimeBridge.BlocksFloorExploration
					&& (_phase == FloorPhase.FloorSetup || _phase == FloorPhase.FloorActive))
				{
					// Fixed-party raise has taken over movement. Pause only the
					// normal exploration/transition driver and cancel leftover
					// movement; floor state, result listeners and combat mode stay alive.
					CancelActiveMovement();
				}
				else switch (_phase)
				{
				case FloorPhase.FloorSetup:
					floorRuntime.UpdateFloorSetup(instanceContentDeepDungeon);
					break;
				case FloorPhase.FloorActive:
					floorRuntime.UpdateFloorActive(instanceContentDeepDungeon);
					break;
				case FloorPhase.BossFloor:
				{
					floorRuntime.Boss.Update(instanceContentDeepDungeon);
					string movementFailure = floorRuntime.Boss.MovementFailure;
					if (movementFailure != null && _ctx != null)
					{
						_ctx.StatusLine = movementFailure;
						_ctx.StatusIsError = true;
					}
					break;
				}
				}
				floorRuntime.RefreshObjectiveDecision(instanceContentDeepDungeon);
			}
		}
		catch (Exception ex)
		{
			_ctx?.Rescue.Yield();
            SuspendBossMovement();
            _floorRuntime?.Objectives.ClearObjectiveDecision();
			Service.Log.Error("[FloorPhase] Update error: " + ex.Message + "\n" + ex.StackTrace);
		}
	}

	public void Dispose()
	{
		ResetDeathObservation();
		DestroyFloorRuntime(0, "controller-disposed");
		_terminalRooms?.EndObservation();
		_terminalRooms?.Suspend();
		_terminalRooms = null;
		CancelActiveMovement();
		_chaseHelper.Reset();
		DisposeChatWatchers();
		if (_runRecorder != null)
		{
			RecordReplayEvent("controller-disposed", new
			{
				phase = _phase.ToString(),
				status = _status
			});
			TwTrace.Drain(_runRecorder,true);
            _runRecorder.Dispose();
			_runRecorder = null;
		}
		_floorEvidenceJournal?.Dispose();
		_floorEvidenceJournal = null;
	}

	public void CloseRunRecording(string reason, object? details = null)
	{
		if (_runRecorder == null)
		{
			return;
		}
		DeepDungeonRunRecorder runRecorder = _runRecorder;
		RecordReplayEvent("run-recorder-closing", new
		{
			reason = reason,
			phase = _phase.ToString(),
			status = _status,
			floor = (_floorRuntime?.Floor ?? 0),
			details = details
		});
		_ctx?.Grips.CaptureInterruption(runRecorder, reason);
		TwTrace.Drain(runRecorder,true);
        runRecorder.Dispose();
		_runRecorder = null;
		try
		{
			IRunTelemetryObserver? runTelemetryObserver = _runTelemetryObserver;
			if (runTelemetryObserver != null)
			{
				DateTime startedAtUtc = runRecorder.StartedAtUtc;
				DateTime utcNow = DateTime.UtcNow;
				string filePath = runRecorder.FilePath;
				string? scenarioKey = _ctx?.DetailedMap.ScenarioKey;
				RunContext? ctx = _ctx;
				runTelemetryObserver.ObserveRunRecordingClosed(new RunRecordingClosedTelemetry(startedAtUtc, utcNow, filePath, reason, scenarioKey, ctx != null && ctx.DetailedMap.Policy == DetailedMapRuntimePolicy.DetailedMap, ControlledSurvey: false));
			}
		}
		catch (Exception value)
		{
			Service.Log.Error($"[RunTelemetry] Host run-recording observer failed: {value}");
		}
	}

	public void CancelActiveMovement()
	{
		_terminalRooms?.Suspend();
		SuspendBossMovement();
		_floorRuntime?.CancelCoordMovement();
		NavigationHelper? navHelper = _navHelper;
		if (navHelper != null && navHelper.HasActiveTarget)
		{
			_navHelper?.Cancel();
		}
	}

	internal static bool CanHelpTreasureClear(FarmingPlan? plan, bool passageOpen, bool bossFloor) =>
		plan is { IsTeam: true, Mode: FarmingMode.Hoard, TeamMember: false } && !passageOpen && !bossFloor;

	public bool TickCombatChannel(out string status)
	{
		status = string.Empty;
		RunContext ctx = _ctx;
		FloorExplorationController floorRuntime = _floorRuntime;
        if (ctx is { } party && party.Duty.IsBossFloor && party.PartyBoss.Holding &&
            party.PartyBoss.Applies(party.Duty.DungeonId,party.Duty.Floor))
        {
            party.CombatAssist.Suspend();
            status="party-boss-weakness";
            return false;
        }
        if (ctx is { } guarded && guarded.Revival.Applies(guarded.Duty.DungeonId,guarded.Duty.Floor)
            && guarded.Revival.PauseOutput)
        {
            guarded.CombatAssist.Suspend();
            status="post-raise-recovery";
            return false;
        }
        if (ctx?.Encounters is EncounterMechanicHost { GazeTurn: not null })
        {
            // Preserve the engaged target and the ground AoE path. Do not issue a fresh attack.
            status = "dungeon-gaze";
            return false;
        }
        if (ctx is { PartyRecovery:true })
        {
            // Ignore preventive/party-support requests while defending. Recheck
            // the live hate list; a party-wide combat flag is not a pull permit.
            if (ctx.Revival.Defending && !ctx.Duty.IsTransitioning && !ctx.Duty.IsBossFloor &&
                !ctx.Manual.Active && !ctx.StatusIsError && CombatTargetingHelpers.CombatActive())
            {
                ctx.CombatAssist.Tick(ctx,false,ctx.Duty.PassageOpen,out status,evadeOnly:true);
                return true;
            }
            ctx.CombatAssist.Suspend();
            status="party-recovery";
            return false;
        }
        if (floorRuntime?.EvadingZaghnal == true)
        {
            // Keep the blast escape in charge of movement. No preventive pulls,
            // group support, target pursuit or height recovery during this window.
            if (ctx != null && _phase == FloorPhase.FloorActive && !floorRuntime.IsDisposed &&
                floorRuntime.Kind == FloorRuntimeKind.Normal && !Coord.FixedPartyRuntimeBridge.BlocksFloorExploration &&
                ctx.FarmingPlan?.ReusesSave != true && !ctx.Duty.IsTransitioning &&
                !ctx.Duty.IsBossFloor && CombatTargetingHelpers.CombatActive())
            {
                ctx.CombatAssist.Tick(ctx, false, ctx.Duty.PassageOpen, out status, evadeOnly: true);
                return true;
            }
            ctx?.CombatAssist.Suspend();
            status = floorRuntime.EscapeSource;
            return false;
        }
		if (floorRuntime != null && floorRuntime.Kind == FloorRuntimeKind.Boss && !floorRuntime.Boss.AllowsCombatAssist)
		{
			ctx?.CombatAssist.Suspend();
			status = _status;
			return false;
		}
		if (ctx != null)
		{
			FarmingPlan? farmingPlan = ctx.FarmingPlan;
            if (ctx.Rescue.Active && !_ctx.Duty.IsBossFloor && !CombatTargetingHelpers.CombatActive())
            {
                if (floorRuntime!=null && ctx.Rescue.Operating && ctx.Rescue.Mine &&
                    ctx.Rescue.Target!=0 && ctx.Rescue.Target==ctx.ClearingTargetId &&
                    !Coord.FixedPartyRuntimeBridge.BlocksFloorExploration)
                {
                    // Only this selected enemy can be pulled, even when the passage is open.
                    ctx.CombatAssist.Tick(ctx,false,false,out status,floor:floorRuntime);
                    return true;
                }
                ctx.CombatAssist.Suspend();
                status=ctx.StatusLine;
                return false;
            }
            if (floorRuntime is { IsolatingHoardMob:true } && !CombatTargetingHelpers.CombatActive())
            {
                // A passage becoming available never authorizes a second target.
                if (floorRuntime.ActiveHoardBlocker && !ctx.Manual.Active && !ctx.Revival.Active &&
                    !ctx.Duty.IsTransitioning && !ctx.StatusIsError && !floorRuntime.IsRescueUnsafe)
                {
                    ctx.CombatAssist.Tick(ctx,false,false,out status,floor:floorRuntime);
                    return true;
                }
                ctx.CombatAssist.Suspend();
                status="hoard-stand-check";
                return false;
            }
            bool helpClear = ctx.ProtectHoardRoute && CanHelpTreasureClear(farmingPlan, ctx.Duty.PassageOpen, ctx.Duty.IsBossFloor)
				&& _phase == FloorPhase.FloorActive && floorRuntime is { Kind: FloorRuntimeKind.Normal, IsDisposed: false }
				&& !floorRuntime.ForceMovementInteractionProtected && !floorRuntime.CameraChestPosition.HasValue;
			// The combat channel closes when the gate opens, so release our own
			// opportunistic target here, even if CombatAssist.Tick will not run.
			if (ctx.CombatAssist.TargetingHoardBlocker && floorRuntime?.ActiveHoardBlocker != true &&
                !CombatTargetingHelpers.CombatActive()) ctx.CombatAssist.Suspend();
            if (!helpClear && ctx.CombatAssist.TargetSource == "treasure-support" && !Service.Condition[ConditionFlag.InCombat])
				ctx.CombatAssist.Suspend();
			if (((object)farmingPlan == null || !farmingPlan.ReusesSave) && AllowsCombatChannel)
			{
				ctx.CombatAssist.Tick(ctx, ctx.Duty.IsBossFloor, ctx.Duty.PassageOpen, out status, helpClear,
                    _phase == FloorPhase.FloorActive ? floorRuntime?.PreventiveTarget() : null,
                    floorRuntime is { Kind:FloorRuntimeKind.Normal, IsDisposed:false } ? floorRuntime : null);
				return true;
			}
		}
		return false;
	}

	internal FloorWorkDebugSnapshot? GetDebugSnapshot()
	{
		return _floorRuntime?.GetDebugSnapshot();
	}

	private unsafe bool RefreshFloorObjectEvidence(InstanceContentDeepDungeon* dd, FloorExplorationController runtime)
	{
		FloorObjectEvidenceRefreshResult floorObjectEvidenceRefreshResult = runtime.ObjectEvidence.RefreshIfDue(runtime.DungeonId);
		if (floorObjectEvidenceRefreshResult.Attempted)
		{
			runtime.ObserveCurrentRoom(dd);
			runtime.Survey.ObserveFloorEvidence(dd);
			runtime.PublishAuthoritativeRunFloorStateIfChanged(dd);
		}
		FloorObjectEvidenceSnapshot current = runtime.ObjectEvidence.Current;
		DateTime utcNow = DateTime.UtcNow;
		if (floorObjectEvidenceRefreshResult.Attempted && (floorObjectEvidenceRefreshResult.MaterialChanged || utcNow - _lastObjectEvidenceTelemetryAt >= TimeSpan.FromSeconds(1L)))
		{
			_lastObjectEvidenceTelemetryAt = utcNow;
			RecordReplayEvent("floor-object-evidence-refreshed", new
			{
				floor = runtime.Floor,
				floorGeneration = runtime.Generation,
				available = (current?.Available ?? false),
				version = (current?.Version ?? 0),
				refreshSequence = (current?.RefreshSequence ?? 0),
				refreshCount = runtime.ObjectEvidence.RefreshCount,
				fullScanCount = runtime.ObjectEvidence.FullScanCount,
				invalidationCount = runtime.ObjectEvidence.InvalidationCount,
				wasInvalidated = floorObjectEvidenceRefreshResult.WasInvalidated,
				materialChanged = floorObjectEvidenceRefreshResult.MaterialChanged,
				scanCompleted = floorObjectEvidenceRefreshResult.ScanCompleted,
				scannedObjectCount = (current?.ScannedObjectCount ?? 0),
				chestCount = (current?.Chests.Count ?? 0),
				hoardIndicatorCount = (current?.HoardIndicators.Count ?? 0),
				sightTrapIndicatorCount = (current?.SightTrapIndicators.Count ?? 0),
				passageActorCount = (current?.PassageActors.Count ?? 0),
				passageActors = ((!floorObjectEvidenceRefreshResult.MaterialChanged) ? null : current?.PassageActors.Select((FloorObjectEvidence actor) => new
				{
					EntityId = actor.EntityId,
					GameObjectId = actor.GameObjectId,
					BaseId = actor.BaseId,
					IsTargetable = actor.IsTargetable,
					ObjectKind = actor.ObjectKind,
					SharedTimelineState = actor.SharedTimelineState,
                    arg = actor.LanternArg,
					position = new
					{
						x = actor.Position.X,
						y = actor.Position.Y,
						z = actor.Position.Z
					}
				}).ToArray())
			});
		}
		if ((object)current != null && current.Available)
		{
			return true;
		}
		runtime.Objectives.ClearObjectiveDecision();
		_status = "Waiting for floor object evidence...";
		if (utcNow - _lastObjectEvidenceUnavailableAt >= TimeSpan.FromSeconds(2L))
		{
			_lastObjectEvidenceUnavailableAt = utcNow;
			RecordReplayEvent("floor-object-evidence-unavailable", new
			{
				floor = runtime.Floor,
				floorGeneration = runtime.Generation,
				version = (current?.Version ?? 0),
				refreshCount = runtime.ObjectEvidence.RefreshCount,
				fullScanCount = runtime.ObjectEvidence.FullScanCount
			});
		}
		return false;
	}

	private unsafe void LogEurekaOrthosFloorMapFailure(InstanceContentDeepDungeon* dd, FloorMapKey? key, bool isError)
	{
		uint territory = Service.ClientState.TerritoryType;
		string keyText = key?.ToString() ?? "null";
		string error = FloorMap.Error ?? string.Empty;
		if (_lastEoMapFailureFloor == dd->Floor && _lastEoMapFailureDungeonId == dd->DeepDungeonId && _lastEoMapFailureTerritory == territory && _lastEoMapFailureLayout == dd->LayoutInitializationType && _lastEoMapFailureKey == keyText && _lastEoMapFailureError == error)
		{
			return;
		}
		_lastEoMapFailureFloor = dd->Floor;
		_lastEoMapFailureDungeonId = dd->DeepDungeonId;
		_lastEoMapFailureTerritory = territory;
		_lastEoMapFailureLayout = dd->LayoutInitializationType;
		_lastEoMapFailureKey = keyText;
		_lastEoMapFailureError = error;
		string message = $"[EO] floor-map unavailable dungeon={dd->DeepDungeonId} floor={dd->Floor} territory={territory} layoutInitializationType={dd->LayoutInitializationType} floorMapKey={keyText} floorMapError={error}";
		if (isError)
		{
			Service.Log.Error(message);
		}
		else
		{
			Service.Log.Warning(message);
		}
	}

	private unsafe bool TryBuildFloorRuntime(InstanceContentDeepDungeon* dd)
	{
		DateTime utcNow = DateTime.UtcNow;
		bool flag = DeepDungeonHelper.IsBossFloor(dd->DeepDungeonId, dd->Floor);
		NormalFloorGraphSnapshot graph = null;
		FloorRuntimeKind floorRuntimeKind = (flag ? FloorRuntimeKind.Boss : FloorRuntimeKind.Normal);
		FloorMapKey? floorMapKey = FloorMapKey.For(dd);
		if (floorMapKey.HasValue)
		{
			FloorMapKey valueOrDefault = floorMapKey.GetValueOrDefault();
			if (FloorMap.Get(valueOrDefault, dd->Floor) == null)
			{
				if (EurekaOrthosPolicy.IsEurekaOrthos(dd->DeepDungeonId))
				{
					LogEurekaOrthosFloorMapFailure(dd, valueOrDefault, isError: true);
				}
				_status = FloorMap.Error;
				if (FloorMap.Failed && _ctx != null)
				{
					_ctx.StatusLine = _status;
					_ctx.StatusIsError = true;
				}
				_navHelper?.Cancel();
				return false;
			}
		}
		if (!flag && !floorMapKey.HasValue && EurekaOrthosPolicy.IsEurekaOrthos(dd->DeepDungeonId))
		{
			LogEurekaOrthosFloorMapFailure(dd, null, isError: false);
			_status = "正统优雷卡底图缺少版型映射。";
			if (_ctx != null)
			{
				_ctx.StatusLine = _status;
				_ctx.StatusIsError = true;
			}
			_navHelper?.Cancel();
			return false;
		}
		if (!flag && !TryBuildNormalFloorGraph(dd, out graph))
		{
			_status = "Waiting for room graph...";
			_navHelper?.Cancel();
			if (_lastGraphPendingFloor != dd->Floor || _lastGraphPendingDungeonId != dd->DeepDungeonId)
			{
				_lastGraphPendingFloor = dd->Floor;
				_lastGraphPendingDungeonId = dd->DeepDungeonId;
				RecordReplayEvent("normal-floor-graph-pending", new
				{
					floor = dd->Floor,
					dungeonId = dd->DeepDungeonId,
					status = _status
				});
			}
			return false;
		}
		long num = ++_nextFloorGeneration;
		_floorRuntime = new FloorExplorationController(num, dd->DeepDungeonId, dd->Floor, floorRuntimeKind, utcNow, graph, flag ? ((bool?)null) : new bool?(_nativeIntuitionActive), (_runTelemetryObserver == null) ? null : new RunFloorTelemetryTrace(utcNow, Service.LocalPlayer?.ClassJob.RowId ?? 0, dd->DeepDungeonId, (dd->Floor - 1) / 10 * 10 + 1, dd->Floor, num, controlledSurvey: false, !flag), new FloorItemExecutor(_ctx, _pomanderManager, _chatWatchers, () => _phase, (string checkpoint, bool force) =>
		{
			RecordNativeIntuitionState(checkpoint, force);
		}, RecordReplayEvent), _ctx, _chaseHelper, _pomanderManager, _chatWatchers, _runTelemetryObserver, _passageDestination, () => _phase, (FloorPhase phase) =>
		{
			_phase = phase;
		}, () => _status, (string status) =>
		{
			_status = status;
		}, () => _nativeIntuitionActive, CancelActiveMovement, RecordReplayEvent, (string checkpoint, bool force) =>
		{
			RecordNativeIntuitionState(checkpoint, force);
		}, SnapshotRunOptions, RecordNativeIntuitionState);
		_floorRuntime.AttachBoss(new FloorBossController(dd->Floor, _ctx, _navHelper, _pomanderManager, _floorRuntime.Items, (string operation, FloorObjectiveKind objective) => _floorRuntime.RequireMovementPermission(operation, objective), (string status) =>
		{
			_status = status;
		}, RecordReplayEvent, RecordBossCombatSnapshot, _floorRuntime, _spinBossMovementFactory, () => _floorRuntime.CoordEscapeActive));
		_floorRuntime.AttachSurvey(new FloorSurveyController(_floorRuntime.Generation, _floorRuntime.DungeonId, _floorRuntime.Floor, !flag, _floorRuntime.ReadyAtUtc, graph, _floorRuntime.ObjectEvidence, _floorRuntime.Items, _ctx, _pomanderManager, _chatWatchers, () => _phase, () => _nativeIntuitionActive, (string status) =>
		{
			_status = status;
		}, RecordReplayEvent, _floorRuntime.RequestPlanRefresh));
		_floorRuntime.Survey.InitializeNaturalInventory();
		if (floorRuntimeKind == FloorRuntimeKind.Normal)
		{
			try
			{
				FloorRoomBinding[] roomBindings = FloorEvidenceSession.BuildRoomBindings(dd, graph.ReachableRooms);
				_floorRuntime.Survey.OpenEvidenceSession(new FloorEvidenceSession(FsdEngineIdentity.InformationalVersion, dd->DeepDungeonId, dd->Floor, Service.ClientState.TerritoryType, dd->ActiveLayoutIndex, FloorEvidenceAcquisitionMode.NaturalGameplay, roomBindings));
			}
			catch (Exception value)
			{
				Service.Log.Error($"[FloorEvidenceJournal] Failed to open floor session for dungeon={dd->DeepDungeonId}, floor={dd->Floor}: {value}");
			}
		}
		_lastObjectEvidenceTelemetryAt = DateTime.MinValue;
		_lastObjectEvidenceUnavailableAt = DateTime.MinValue;
		_phase = (flag ? FloorPhase.BossFloor : FloorPhase.FloorSetup);
		_chaseHelper.Reset();
		_floorRuntime?.ResetPermissionBlocks();
		if (_ctx != null)
		{
			_ctx.ClearingTargetId = null;
		}
		_lastGraphPendingFloor = byte.MaxValue;
		_lastGraphPendingDungeonId = 0u;
		_floorRuntime.ResetEngagedTargetProgress();
		_chatWatchers?.BeginReadyFloor();
		if (!flag && _observingInheritance)
		{
			_floorRuntime.Survey.BeginInheritedIntuition(_intuitionScopeStartedAt, _earlyIntuitionResult == true);
		}
		bool? earlyIntuitionResult = _earlyIntuitionResult;
		if (earlyIntuitionResult.HasValue)
		{
			bool valueOrDefault2 = earlyIntuitionResult == true;
			_ctx.Knowledge.Floor?.ObserveIntuitionResult(valueOrDefault2);
		}
		_status = (flag ? "Boss floor" : $"Floor {_floorRuntime.Floor} - initializing");
		RecordNativeIntuitionState("stable-floor-session-created", force: true, flag || _nativeIntuitionSampleAvailable, _nativeIntuitionActive);
		Service.Log.Info($"[FloorPhase] Floor changed to {_floorRuntime.Floor} (generation {_floorRuntime.Generation})");
        if (_ctx.FarmingPlan is { } strategyPlan && _ctx.Configuration?.Strategies is { } book)
        {
            int modeKey = StrategyBook.ModeKey(strategyPlan.Mode,strategyPlan.FixedParty.Enabled,strategyPlan.SummitRush);
            RecordReplayEvent("floor-item-strategy", new
            {
                floor=dd->Floor, dungeon=dd->DeepDungeonId, strategyPlan.EmergencyTakeover, modeKey,
                smart=book.Smart, savedPresets=book.Saved.Count, configuredRules=book.Rules.Count,
                scopedRules=book.ScopedRuleCount(dd->DeepDungeonId,modeKey,dd->Floor),
                partyAllowed=FixedPartyItemPolicy.AllowsAutomaticFloorItems(strategyPlan.FixedParty)
            });
        }
		RecordReplayEvent("floor-changed", new
		{
			floor = _floorRuntime.Floor,
			floorGeneration = _floorRuntime.Generation,
			sessionKind = floorRuntimeKind.ToString(),
			dungeon = dd->DeepDungeonId,
			territory = Service.ClientState.TerritoryType,
			layout = FloorMapKey.For(dd)?.Layout,
			activeLayoutIndex = dd->ActiveLayoutIndex,
			layoutInitializationType = dd->LayoutInitializationType,
			hoardCount = dd->HoardCount,
			phase = _phase.ToString(),
			status = _status
		});
		if (EurekaOrthosPolicy.IsEurekaOrthos(dd->DeepDungeonId))
		{
			FloorMapKey? eoFloorMapKey = FloorMapKey.For(dd);
			string readiness = "-";
			if (flag && _ctx != null)
			{
				try
				{
					readiness = _ctx.Encounters.Read(0uL).Readiness.Kind.ToString();
				}
				catch (Exception value)
				{
					readiness = "ReadFailed:" + value.GetType().Name;
				}
			}
			string activeModule = (_ctx?.Encounters as EncounterMechanicHost)?.ActiveModuleName ?? "-";
			Service.Log.Info($"[EO] floor-state dungeon={dd->DeepDungeonId} floor={_floorRuntime.Floor} phase={_phase} floorMapKey={eoFloorMapKey?.ToString() ?? "null"} layoutInitializationType={dd->LayoutInitializationType} encounterReadiness={readiness} activeModule={activeModule}");
		}
		if (flag)
		{
			RecordReplayEvent("boss-floor-session-built", new
			{
				floor = _floorRuntime.Floor,
				floorGeneration = _floorRuntime.Generation,
				dungeonId = dd->DeepDungeonId,
				phase = _phase.ToString(),
				status = _status
			});
		}
		else if (graph != null)
		{
			DeepDungeonFloorsetTracker.TryGetCurrentFloorsetState(_floorRuntime.Floor, out var state);
			int[] array = new int[25];
			Span<InstanceContentDeepDungeon.RoomFlags> mapData = dd->MapData;
			for (int num2 = 0; num2 < mapData.Length && num2 < array.Length; num2++)
			{
				array[num2] = (int)mapData[num2];
			}
			RecordReplayEvent("normal-floor-graph-built", new
			{
				floor = _floorRuntime.Floor,
				floorGeneration = _floorRuntime.Generation,
				dungeonId = dd->DeepDungeonId,
				playerPos = Service.LocalPlayer is { } player ? new { player.Position.X, player.Position.Y, player.Position.Z } : null,
				currentYOffset = CombatPositionNavigation.CurrentYOffset,
				playerRoomLookupValid = RoomGraph.GetLocalPlayerRoomIndex(dd) >= 0,
				navmeshReady = VNav.NavmeshReady(),
				homeRoomIndex = graph.HomeRoomIndex,
				initialPlayerRoomIndex = graph.InitialPlayerRoomIndex,
				reachableRoomCount = graph.ReachableRooms.Count,
				roomFlags = array,
				floorsetHoardCount = state.TotalHoardCount,
				floorsetSegmentMask = state.SatisfiedSegmentMask,
				floorsetHoardOpportunity = FloorsetHoardDistributionPolicy.DecideForDungeon(dd->DeepDungeonId, in state, _floorRuntime.Floor).ToString()
			});
		}
		return true;
	}

	private unsafe bool TryBuildNormalFloorGraph(InstanceContentDeepDungeon* dd, out NormalFloorGraphSnapshot? graph)
	{
		graph = null;
		int localPlayerRoomIndex = RoomGraph.GetLocalPlayerRoomIndex(dd);
		int homeRoomIndex = RoomGraph.GetHomeRoomIndex(dd);
		if (localPlayerRoomIndex < 0 || localPlayerRoomIndex >= 25)
		{
			return false;
		}
		if (homeRoomIndex < 0 || homeRoomIndex >= 25)
		{
			return false;
		}
		List<int> list = RoomGraph.BuildReachableRoomOrder(dd, localPlayerRoomIndex);
		if (list.Count == 0 || !list.Contains(localPlayerRoomIndex))
		{
			return false;
		}
		graph = new NormalFloorGraphSnapshot(homeRoomIndex, localPlayerRoomIndex, list.ToArray(), RoomGraph.BuildDistanceCache(dd, list));
		return true;
	}

	private void DestroyFloorRuntime(byte observedFloor, string reason)
	{
		FloorExplorationController floorRuntime = _floorRuntime;
		if (floorRuntime == null)
		{
			return;
		}
		byte floor = floorRuntime.Floor;
		if (reason is "player-death" or "outside-duty" or "controller-disposed") _ctx?.LanternSession?.Forget();
		string sessionKind = floorRuntime.Kind.ToString();
		long generation = floorRuntime.Generation;
		if (floorRuntime.Survey.EvidenceSession != null)
		{
			try
			{
				_floorEvidenceJournal?.Enqueue(floorRuntime.Survey.EvidenceSession.Finalize(reason));
			}
			catch (Exception value)
			{
				Service.Log.Error($"[FloorEvidenceJournal] Failed to finalize floor {floorRuntime.Floor} generation {floorRuntime.Generation}: {value}");
			}
		}
		CancelActiveMovement();
		ObserveFloorTerminalTelemetry(floorRuntime, reason);
		ObserveFloorTelemetryBoundary(floorRuntime, reason);
		PendingFloorItemUse pending = floorRuntime.ItemUse.Pending;
		if (pending != null)
		{
			floorRuntime.Items.CancelPendingIntuitionAttempt(pending);
		}
		floorRuntime.Dispose();
		_floorRuntime = null;
		_phase = FloorPhase.FloorSetup;
		_chaseHelper.Reset();
		_floorRuntime?.ResetPermissionBlocks();
		if (_ctx != null)
		{
			_ctx.ClearingTargetId = null;
		}
		_lastGraphPendingFloor = byte.MaxValue;
		_lastGraphPendingDungeonId = 0u;
		RecordReplayEvent("floor-session-destroyed", new
		{
			previousFloor = floor,
			floorGeneration = generation,
			observedFloor = observedFloor,
			reason = reason,
			sessionKind = sessionKind,
			phase = _phase.ToString(),
			status = _status
		});
	}

	private unsafe bool IsLoadedFloorReady(InstanceContentDeepDungeon* dd)
	{
		if (dd == null || dd->Floor == 0 || Service.LocalPlayer == null)
		{
			return false;
		}
		RunContext? ctx = _ctx;
		if (ctx != null && !ctx.Duty.IsPlayerPositionStable())
		{
			return false;
		}
		return true;
	}

	private string BuildRecorderSessionName()
	{
		RunContext? ctx = _ctx;
		return ((ctx != null && ctx.Duty.IsInDuty) ? "DeepDungeon" : "DeepDungeonIdle") + "-ddrun";
	}

	private unsafe void ObserveIntuitionScope(InstanceContentDeepDungeon* dd)
	{
		(byte, byte) tuple = (dd->DeepDungeonId, dd->Floor);
		var (num, b) = _intuitionScope;
		var (b2, b3) = tuple;
		if (num != b2 || b != b3)
		{
			bool flag = _intuitionScope.Dungeon == tuple.Item1 && _intuitionScope.Floor + 1 == tuple.Item2 && _nativeIntuitionSampleAvailable && _nativeIntuitionActive;
			(byte, byte) tuple4 = tuple;
			_intuitionScope = (Dungeon: tuple4.Item1, Floor: tuple4.Item2);
			_earlyIntuitionResult = null;
			_intuitionScopeStartedAt = Environment.TickCount64;
			_nativeIntuitionSampleAvailable = _pomanderManager.TryIsActive(13u, out _nativeIntuitionActive);
			_observingInheritance = flag && _nativeIntuitionSampleAvailable && _nativeIntuitionActive;
			_nextNativeIntuitionPollAt = DateTime.MinValue;
		}
	}

	private unsafe bool ObserveScopedIntuitionMessage(ChatWatchers.StateChangedInfo info)
	{
		EventFramework* ptr = EventFramework.Instance();
		InstanceContentDeepDungeon* ptr2 = ((ptr == null) ? null : ptr->GetInstanceContentDeepDungeon());
		if (_ctx == null || ptr2 == null || ptr2->Floor == 0 || ptr2->DeepDungeonId == 0)
		{
			return false;
		}
		(byte, byte) tuple = (ptr2->DeepDungeonId, ptr2->Floor);
		bool flag = _ctx.Duty.IsTransitioning || DutyState.IsClientTransitioning;
		uint num;
		byte b3;
		byte b2;
		byte b;
		if (flag)
		{
			FloorExplorationController floorRuntime = _floorRuntime;
			if (floorRuntime == null || floorRuntime.DungeonId != tuple.Item1 || floorRuntime.Floor != tuple.Item2)
			{
				(num, b) = _intuitionScope;
				(b2, b3) = tuple;
				if (num != b2 || b != b3 || _intuitionScopeDuringTransition)
				{
					goto IL_00cb;
				}
			}
			return false;
		}
		goto IL_00cb;
		IL_00cb:
		(num, b3) = _intuitionScope;
		(b2, b) = tuple;
		if (num != b2 || b3 != b)
		{
			_intuitionScopeDuringTransition = flag;
		}
		ObserveIntuitionScope(ptr2);
		bool flag2 = info.Reason == "LogMessage7272";
		if (info.EvidenceTargetFloor != 0 && info.EvidenceTargetFloor != ptr2->Floor)
		{
			if (flag2)
			{
				_observingInheritance = false;
			}
			return false;
		}
		FloorExplorationController floorRuntime2 = _floorRuntime;
		FloorExplorationController floorExplorationController = ((floorRuntime2 != null && !floorRuntime2.IsDisposed && floorRuntime2.Floor == ptr2->Floor && floorRuntime2.DungeonId == ptr2->DeepDungeonId) ? floorRuntime2 : null);
		bool flag3 = _observingInheritance && !info.EvidenceAccepted;
		if (flag3)
		{
			if (floorExplorationController != null)
			{
				floorExplorationController.Survey.ObserveInheritedMessage(flag2);
			}
			else if (!flag2)
			{
				_observingInheritance = false;
			}
		}
		bool flag4 = flag2 || !flag3;
		if (flag4)
		{
			_earlyIntuitionResult = flag2 || _earlyIntuitionResult == true;
			if (floorExplorationController != null)
			{
				FloorKnowledge? floor = _ctx.Knowledge.Floor;
				if (floor != null && floor.ObserveIntuitionResult(flag2))
				{
					floorExplorationController.ObjectEvidence.Invalidate();
					RequestPlanRefresh(info.Reason);
				}
			}
		}
		floorExplorationController?.Survey.EvidenceSession?.ObserveSemanticMessage(flag2 ? 7272u : 7273u, info.EvidenceAccepted);
		if (floorExplorationController != null)
		{
			ChatWatchers? chatWatchers = _chatWatchers;
			if (chatWatchers != null && chatWatchers.CompleteExpectedIntuitionResult(info.EvidenceAttemptId))
			{
				floorExplorationController.PendingIntuition.TryMarkResolved(info.EvidenceAttemptId);
				PendingFloorItemUse pending = floorExplorationController.ItemUse.Pending;
				if (pending != null && pending.IntuitionAttemptId == info.EvidenceAttemptId)
				{
					pending.ObserveAuthoritativeConfirmation();
				}
			}
		}
		RecordReplayEvent("intuition-message-scope", new
		{
			floor = ptr2->Floor,
			dungeonId = ptr2->DeepDungeonId,
			Reason = info.Reason,
			floorEvidence = flag4,
			inherited = flag3,
			bufferedBeforeRuntime = (floorExplorationController == null)
		});
		return true;
	}

	private void ObserveGold(NativeDeepDungeonLogMessage message)
    {
        if (_floorRuntime is { IsDisposed:false } live) live.ObserveGold(message);
        else TwTrace.Emit("tw-chest-result",new {stage="rejected",why="no-active-floor",message.Sequence},"gold-reject","no-floor");
    }

    private void OnChatWatchersStateChanged(ChatWatchers.StateChangedInfo info)
	{
		string reason = info.Reason;
		if ((reason == "LogMessage7272" || reason == "LogMessage7273") && !ObserveScopedIntuitionMessage(info))
		{
			RecordReplayEvent("intuition-message-outside-stable-floor", info);
			return;
		}
		reason = info.Reason;
		if (reason == "LogMessage7256" || reason == "LogMessage11251Mazeroot")
		{
			_floorRuntime?.ObjectEvidence.Invalidate();
		}
		RecordReplayEvent("chat-watchers-state", info);
		if (info.Reason == "LogMessage7274Observed")
		{
			_floorRuntime?.ObserveHoardDiscoveredLog();
			_floorRuntime?.Survey.EvidenceSession?.ObserveSemanticMessage(7274u, accepted: false);
		}
		switch (info.Reason)
		{
		case "GoldChestOvercapObserved":
			_floorRuntime?.HandleGoldChestOvercapObserved(info.GoldChestOvercapSlotIndex);
			break;
		case "SilverChestOvercapObserved":
			_floorRuntime?.HandleSilverChestOvercapObserved(info.SilverChestOvercapRowId, info.SilverNoticeDungeon);
			break;
		case "MagiciteUseObserved":
		{
			byte? usedMagiciteTypeId = info.UsedMagiciteTypeId;
			if (usedMagiciteTypeId.HasValue)
			{
				byte valueOrDefault = usedMagiciteTypeId.GetValueOrDefault();
				_floorRuntime?.ObserveMagiciteUse(valueOrDefault);
			}
			break;
		}
		case "FalsePassageObserved":
			_floorRuntime?.ObserveFalsePassage();
			break;
		}
		reason = info.Reason;
		if (reason == "LogMessage7272" || reason == "LogMessage7273")
		{
			RecordNativeIntuitionState("chat-" + info.Reason, force: true);
		}
	}

	private bool TryGetNativeIntuitionState(out bool nativeIntuitionActive)
	{
		DateTime utcNow = DateTime.UtcNow;
		if (_lastNativeIntuitionReadAvailable.HasValue && utcNow < _nextNativeIntuitionPollAt)
		{
			nativeIntuitionActive = _nativeIntuitionActive;
			return _nativeIntuitionSampleAvailable;
		}
		_nextNativeIntuitionPollAt = utcNow.Add(NativeIntuitionPollInterval);
		_nativeIntuitionSampleAvailable = _pomanderManager.TryIsActive(13u, out nativeIntuitionActive);
		if (_nativeIntuitionSampleAvailable)
		{
			_nativeIntuitionActive = nativeIntuitionActive;
		}
		RecordNativeIntuitionState("material-change", force: false, _nativeIntuitionSampleAvailable, nativeIntuitionActive);
		return _nativeIntuitionSampleAvailable;
	}

	private void RecordNativeIntuitionState(string checkpoint, bool force)
	{
		bool nativeStateAvailable = _pomanderManager.TryIsActive(13u, out var isActive);
		RecordNativeIntuitionState(checkpoint, force, nativeStateAvailable, isActive);
	}

	private void RecordNativeIntuitionState(string checkpoint, bool force, bool nativeStateAvailable, bool nativeIntuitionActive)
	{
		if (!nativeStateAvailable)
		{
			bool flag = _lastNativeIntuitionReadAvailable != false;
			if (force || flag)
			{
				_lastNativeIntuitionReadAvailable = false;
				RecordReplayEvent("intuition-native-state-unavailable", new
				{
					checkpoint = checkpoint,
					availabilityChanged = flag,
					floor = (_floorRuntime?.Floor ?? 0),
					floorGeneration = (_floorRuntime?.Generation ?? 0),
					dungeonId = (_floorRuntime?.DungeonId ?? _ctx?.Duty.DungeonId ?? 0),
					phase = _phase.ToString(),
					status = _status
				});
			}
			return;
		}
		bool flag2 = _lastNativeIntuitionReadAvailable != true;
		_lastNativeIntuitionReadAvailable = true;
		NativeIntuitionState nativeIntuitionState = new NativeIntuitionState(nativeIntuitionActive, _pomanderManager.GetCount(13u), _pomanderManager.IsUsable(13u));
		bool flag3 = flag2 || !_lastNativeIntuitionState.HasValue || _lastNativeIntuitionState.Value != nativeIntuitionState;
		if (force || flag3)
		{
			_lastNativeIntuitionState = nativeIntuitionState;
			RecordReplayEvent("intuition-native-state", new
			{
				checkpoint = checkpoint,
				materialChanged = flag3,
				floor = (_floorRuntime?.Floor ?? 0),
				floorGeneration = (_floorRuntime?.Generation ?? 0),
				dungeonId = (_floorRuntime?.DungeonId ?? _ctx?.Duty.DungeonId ?? 0),
				phase = _phase.ToString(),
				nativeIsActive = nativeIntuitionState.IsActive,
				nativeCount = nativeIntuitionState.Count,
				nativeIsUsable = nativeIntuitionState.IsUsable,
				chatSaysHoard = (_ctx?.Knowledge.Floor?.ChatSaysHoard == true),
				chatSaysNoHoard = (_ctx?.Knowledge.Floor?.ChatSaysNoHoard == true),
				usedIntuitionThisFloor = (_chatWatchers?.UsedIntuitionThisFloor ?? false),
				status = _status
			});
		}
	}

	private void ObserveDutyTransitionState(byte currentFloor, bool isTransitioning)
	{
		if (isTransitioning != _wasTransitioning)
		{
			_wasTransitioning = isTransitioning;
			if (isTransitioning)
			{
				RecordNativeIntuitionState("floor-transition-started", force: true);
			}
			RecordReplayEvent(isTransitioning ? "floor-transition-started" : "floor-transition-ended", new
			{
				floor = currentFloor,
				phase = _phase.ToString(),
				status = _status
			});
		}
	}

	internal SessionStatsTracker SessionStats { get; } = new SessionStatsTracker();

	internal static uint ResolveReplayDungeonId(uint? floorRuntimeDungeonId, uint? dutyDungeonId, uint? planDungeonId)
	{
		if (floorRuntimeDungeonId.HasValue && floorRuntimeDungeonId.Value != 0u)
		{
			return floorRuntimeDungeonId.Value;
		}
		if (dutyDungeonId.HasValue && dutyDungeonId.Value != 0u)
		{
			return dutyDungeonId.Value;
		}
		if (planDungeonId.HasValue && planDungeonId.Value != 0u)
		{
			return planDungeonId.Value;
		}
		return 0u;
	}

	internal void RecordReplayEvent(string eventType, object data)
	{
		uint replayDungeonId = ResolveReplayDungeonId(_floorRuntime?.DungeonId, _ctx?.Duty?.DungeonId, _ctx?.FarmingPlan?.DungeonId);
		if (EurekaOrthosPolicy.SuppressesLegacyHoardEvent(replayDungeonId, eventType, _ctx?.FarmingPlan?.Mode))
		{
			return;
		}
		if (eventType == "hoard-acquired")
		{
			SessionStats.RecordHoardAcquired();
		}
		else if (eventType == "hoard-abandoned")
		{
			SessionStats.RecordHoardAbandoned();
		}
		DeepDungeonRunRecorder? runRecorder = _runRecorder;
		if (runRecorder != null)
		{
			runRecorder.Record(eventType, data);
			HandleIncidentEvent(runRecorder, eventType, data);
		}
	}

	private void HandleIncidentEvent(DeepDungeonRunRecorder runRecorder, string eventType, object data)
	{
		string? incidentKind = null;
		string? summary = null;
		bool stopped = false;
		switch (eventType)
		{
		case "combat-attack-no-progress-exhausted":
			incidentKind = "combat-attack-no-progress-exhausted";
			summary = "目标长时间无伤害进度";
			break;
		case "hoard-abandoned":
			incidentKind = "hoard-abandoned";
			summary = "隐藏宝藏多次不可达";
			break;
		case "floor-no-progress":
		{
			string? action = ReadStringProperty(data, "action");
			if (action == "Recalculate")
			{
				incidentKind = "floor-no-progress-recalculate";
				summary = "短暂无有效目标，已重新规划路线";
			}
			else if (action == "Stop")
			{
				incidentKind = "floor-no-progress-stop";
				summary = "长时间无有效目标";
				stopped = true;
			}
			break;
		}
		}
		if (incidentKind == null || summary == null)
		{
			return;
		}
		int floor = ReadIntProperty(data, "floor") ?? _floorRuntime?.Floor ?? _ctx?.Duty.Floor ?? 0;
		if (!runRecorder.TryCaptureIncidentSnapshot(incidentKind, floor, summary, data))
		{
			return;
		}
		SessionStats.RecordIncident();
		PrintIncidentNotice(floor, summary, stopped);
	}

	private static string? ReadStringProperty(object? value, string propertyName)
	{
		if (value == null)
		{
			return null;
		}
		try
		{
			return value.GetType().GetProperty(propertyName)?.GetValue(value) as string;
		}
		catch
		{
			return null;
		}
	}

	private static int? ReadIntProperty(object? value, string propertyName)
	{
		if (value == null)
		{
			return null;
		}
		try
		{
			object? propertyValue = value.GetType().GetProperty(propertyName)?.GetValue(value);
			return propertyValue == null ? (int?)null : Convert.ToInt32(propertyValue);
		}
		catch
		{
			return null;
		}
	}

	private static void PrintIncidentNotice(int floor, string summary, bool stopped)
	{
		string text = (stopped
			? $"[深宫引路人] 第{floor}层检测到长时间无有效目标，已自动停止。现场精简日志已保存至 DeepDungeonRuns\\Incidents（也可点击插件内「导出日志」一键打包），方便的话欢迎发给作者排查。"
			: $"[深宫引路人] 第{floor}层检测到{summary}，已自动处理并继续运行。现场精简日志已保存至 DeepDungeonRuns\\Incidents（也可点击插件内「导出日志」一键打包），方便的话欢迎发给作者排查。");
		try
		{
			Service.Chat?.Print(text);
		}
		catch
		{
		}
	}

	private void DisposeChatWatchers()
	{
		if (_chatWatchers != null)
		{
			_chatWatchers.StateChanged -= OnChatWatchersStateChanged;
            if(TwTrace.Enabled)_chatWatchers.GoldNotification-=ObserveGold;
			try
			{
				_chatWatchers.Dispose();
			}
			catch
			{
			}
			_chatWatchers = null;
		}
	}

	private unsafe bool TryMarkPlayerDeathFatal(InstanceContentDeepDungeon* dd)
	{
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null)
		{
			return false;
		}
		if (!localPlayer.IsDead)
		{
			bool wasWaitingForRevival = _waitingForRevival;
			ResetDeathObservation();
			if (wasWaitingForRevival)
			{
				_ctx?.Metrics?.Revived(_raisingWhenDead);
                if (_floorRuntime != null && _floorRuntime.Floor == dd->Floor && _floorRuntime.DungeonId == dd->DeepDungeonId)
                    _floorRuntime.Items.ObserveRevival(_raisingWhenDead);
				RecordReplayEvent("player-revived", new
				{
					floor = dd->Floor,
					hp = localPlayer.CurrentHp
				});
			}
			return false;
		}
		if (_ctx?.FarmingPlan != null)
		{
			bool raisingActive = dd->Items[14].IsActive;
			bool resultWindowOpen = DeepDungeonUi.IsAddonOpen("DeepDungeonResult");
			if (!_waitingForRevival)
			{
				_waitingForRevival = true;
                if (_ctx.Duty.IsBossFloor && _floorRuntime is { IsDisposed:false,Kind:FloorRuntimeKind.Boss } boss &&
                    boss.DungeonId==dd->DeepDungeonId && boss.Floor==dd->Floor)
                    boss.Boss?.OnPlayerDeath();
                if (!_ctx.FarmingPlan.ReusesSave && !_ctx.Duty.IsBossFloor)
                {
                    _ctx.Revival.Death(dd->DeepDungeonId,dd->Floor);
                    if (_ctx.Revival.Applies(dd->DeepDungeonId,dd->Floor))
                        _floorRuntime?.PauseFloorForRevival();
                    _ctx.ForgetPreparation();
                    _ctx.CombatAssist.Suspend();
                    _chaseHelper.Reset();
                }
				_raisingWhenDead = raisingActive || (_floorRuntime != null &&
                    _floorRuntime.Floor==dd->Floor && _floorRuntime.DungeonId==dd->DeepDungeonId &&
                    _floorRuntime.Items.JustHadRaising(Environment.TickCount64));
				_ctx.Metrics?.Death();
				RecordReplayEvent("player-dead-waiting-duty-outcome", new
				{
					floor = dd->Floor,
					hp = localPlayer.CurrentHp,
					raisingActive = raisingActive
				});
			}
			if (FarmingDeathPolicy.ShouldMarkFailure(_ctx.FarmingPlan, resultWindowOpen))
			{
				if (!_ctx.DutyFailureObserved)
				{
					_ctx.MarkDutyFailed();
					_ctx.StatusLine = _ctx.FarmingPlan.IsSavedClimb ? L10n.Text("接手登顶失败，退本后保留原档。", "Climb failed. Leaving and keeping the save.")
						: _ctx.FarmingPlan.IsTeam ? "组队攻略失败，退本并保留存档。" : (_ctx.FarmingPlan.HoldOnFailure ? "角色死亡；已保留副本与存档，等待现场观察。" : (_ctx.FarmingPlan.Mode == FarmingMode.SpeedLeveling ? $"角色死亡；退本后清理本任务存档并从第 {_ctx.FarmingPlan.StartFloor} 层重开。" : "角色死亡；退本后清理本任务存档并从第一层重开。"));
				}
				_status = (_ctx.FarmingPlan.HoldOnFailure ? "Player death observed; retaining duty and save for review" : "Player death observed; leaving duty for save recovery");
			}
			else
			{
				_status = "Waiting for revival or duty outcome";
			}
			SuspendBossMovement();
			_floorRuntime?.CancelCoordMovement();
			_navHelper?.Cancel();
			return true;
		}
		_status = "Deep Dungeon run failed - player died";
		if (_ctx != null && !_ctx.StatusIsError)
		{
			_ctx.StatusLine = "Deep Dungeon run failed: player died; manual leave required.";
			_ctx.StatusIsError = true;
			RecordReplayEvent("floor-fatal-player-dead", new
			{
				floor = dd->Floor,
				dungeonId = dd->DeepDungeonId,
				phase = _phase.ToString(),
				status = _status
			});
		}
		CancelActiveMovement();
		_chaseHelper.Reset();
		return true;
	}

	private void ResetDeathObservation()
	{
		_waitingForRevival = false;
	}

	private RunOptions SnapshotRunOptions()
	{
		RunOptions runOptions = _ctx?.RunOptions?.Current ?? new RunOptions();
		return new RunOptions
		{
			OpenGold = runOptions.OpenGold,
			OpenSilver = runOptions.OpenSilver,
			OpenBronze = runOptions.OpenBronze,
			BandedEnabled = runOptions.BandedEnabled,
			HarvestChestsRequired = runOptions.HarvestChestsRequired,
			DiscoveryOnly = runOptions.DiscoveryOnly,
			LeaveMode = runOptions.LeaveMode,
			LeaveAfterMinutes = runOptions.LeaveAfterMinutes,
			RequireValidatedAbandonPrompt = runOptions.RequireValidatedAbandonPrompt
		};
	}

	private void RequestPlanRefresh(string reason)
	{
		_floorRuntime?.RequestPlanRefresh(reason);
	}

	private void ObserveFloorTelemetryBoundary(FloorExplorationController runtime, string reason)
	{
		if (_runTelemetryObserver == null)
		{
			return;
		}
		try
		{
			_runTelemetryObserver.ObserveFloorBoundary(new RunFloorBoundaryTelemetry(DateTime.UtcNow, Service.LocalPlayer?.ClassJob.RowId ?? 0, runtime.DungeonId, (runtime.Floor - 1) / 10 * 10 + 1, runtime.Floor, runtime.Generation, ControlledSurvey: false, reason));
		}
		catch (Exception value)
		{
			Service.Log.Error($"[RunTelemetry] Host floor observer failed: {value}");
		}
	}

	private void ObserveFloorTerminalTelemetry(FloorExplorationController runtime, string reason)
	{
		if (_runTelemetryObserver == null || runtime.RunTelemetry == null)
		{
			return;
		}
		if (reason == "transitioning" && runtime.PassageAttemptActive)
		{
			runtime.RunTelemetry.ObservePassageCommit(DateTime.UtcNow);
		}
		RunFloorTerminalOutcome runFloorTerminalOutcome;
		if (!(reason == "transitioning"))
		{
			if (!(reason == "player-death"))
			{
				goto IL_0069;
			}
			runFloorTerminalOutcome = RunFloorTerminalOutcome.PlayerDeath;
		}
		else
		{
			if (!runtime.RunTelemetry.PassageCommitObserved)
			{
				goto IL_0069;
			}
			runFloorTerminalOutcome = RunFloorTerminalOutcome.PassageCompleted;
		}
		goto IL_006b;
		IL_0069:
		runFloorTerminalOutcome = RunFloorTerminalOutcome.Aborted;
		goto IL_006b;
		IL_006b:
		RunFloorTerminalOutcome outcome = runFloorTerminalOutcome;
		RunFloorTerminalTelemetry observation = runtime.RunTelemetry.Finish(DateTime.UtcNow, runtime.HoardAcquired, outcome, reason);
		try
		{
			_runTelemetryObserver.ObserveFloorTerminal(in observation);
		}
		catch (Exception value)
		{
			Service.Log.Error($"[RunTelemetry] Host floor terminal observer failed: {value}");
		}
	}
}
