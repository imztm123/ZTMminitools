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
using System.Security.Cryptography;
using System.Text.Json;
using BossMod;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Actions;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Debug.BgCollision;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Items;
using DeepDungeon.Fsd.Dalamud.Map;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;
using DeepDungeon.Fsd.Dalamud.Utilities;
using DeepDungeon.Fsd.Dalamud.moveHelper;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using Lumina.Data.Files;
using Lumina.Data.Parsing.Uld;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using MasterPlayer.MechanicRuntime;
using OmenTools.OmenService;
using OmenTools.OmenService.Abstractions;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine : IDisposable
{
    partial void ApplyBossRoomSpeedPolicy(ref bool suppress);
    partial void ObserveRoomMovement(bool orbitCombat,bool suppress);
    partial void ObserveAssistFrame(bool priority);
    partial void DrawAssistEvidence(bool selected);
	private sealed record ProgressionCheckpoint(ulong Character, FarmingPlan Plan, SaveSlotSnapshot Slot, int CompletedCycles, int Failures, string SettingsFingerprint, string? InvalidSourceReason = null);

	private enum DeepDungeonLandmarkKind
	{
		Home,
		Return,
		Passage
	}

	private readonly record struct RoomPresentationScope(uint TerritoryId, byte Floor, int LayoutIndex);

	private sealed class DeepDungeonLandmarkSprite
	{
		public required ISharedImmediateTexture Texture { get; init; }

		public required Vector2 UvTopLeftPixels { get; init; }

		public required Vector2 UvSizePixels { get; init; }

		public required string Source { get; init; }
	}

	private sealed record PomanderVisual(uint PomanderId, string Name, uint IconId, bool IsValid);

	private sealed record MagiciteVisual(int SlotIndex, uint RowId, string Name, uint IconId, bool IsResolved, string ResolutionError)
	{
		public static MagiciteVisual Unresolved(int slotIndex, uint rowId, string resolutionError)
		{
			return new MagiciteVisual(slotIndex, rowId, string.Empty, 0u, IsResolved: false, resolutionError);
		}
	}

	private const string PilgrimsTraverseFsdConfirmation = "start-pt-ddh";

	private const string PilgrimsTraverseDeleteSaveConfirmation = "delete-pt-save-slot";

	private const string DeepDungeonLeaveDutyConfirmation = "leave-deep-dungeon";

	private const uint PilgrimsTraverseNpcDataId = 1054942u;

	private const float PilgrimsTraverseEntryAutoMoveMaxDistance = 30f;

	private DateTime _nextCompanionCheck;

	private DateTime _nextPotionStockCheck;

	private long _activitySessionGeneration;

	private FsdActivitySnapshot _currentActivitySnapshot = new FsdActivitySnapshot(0L, false, false, null, null, false, FsdActivityKind.Standby, null, null, null, null, null);

	private bool _lastRunCompleted;

	private bool _vnavReady;

	private string _rotationPreflightError = string.Empty;

	private bool _palantirInstalled;

	private bool _palantirLoaded;

	private bool _companionCheckFailed;

	private bool _wrathInstalled;

	private bool _wrathLoaded;

	private bool _rsrInstalled;

	private bool _rsrLoaded;

	private bool _promeInstalled;

	private bool _promeLoaded;

	private bool _inh3Installed;

	private bool _inh3Loaded;

	private bool _aeAssist4Installed;

	private bool _aeAssist4Loaded;

	private string _aeAssist4Version = string.Empty;

	internal static readonly FsdRotationProvider[] RotationProviderOptions = new FsdRotationProvider[6]
	{
		FsdRotationProvider.RotationSolverReborn,
		FsdRotationProvider.WrathCombo,
		FsdRotationProvider.PromeRotation,
		FsdRotationProvider.InsertNameHere3,
		FsdRotationProvider.AEAssist4,
		FsdRotationProvider.Custom
	};

	private static string[] RotationProviderLabels => L10n.Labels(RotationProviderLabelsZh, RotationProviderLabelsEn);
	private static readonly string[] RotationProviderLabelsZh = new string[6] { "Rotation Solver Reborn", "Wrath Combo", "Prome Rotation", "InsertNameHere3", "AEAssist4", "自订" };
	private static readonly string[] RotationProviderLabelsEn = new string[6] { "Rotation Solver Reborn", "Wrath Combo", "Prome Rotation", "InsertNameHere3", "AEAssist4", "Custom" };

	private readonly string[] _recoveryPotionNames = new string[DungeonCatalog.All.Length];

	private readonly int?[] _recoveryPotionCounts = new int?[DungeonCatalog.All.Length];

	private readonly FsdSettings _configuration;
    private readonly Runtime.Lobby.LobbyAssistant _lobbyAssistant=new();
    private readonly BackgroundRendering _backgroundRendering = new();

	private readonly FsdExecutionLease _executionLease;

	private readonly string _hostIdentity;

	private readonly string _hostVersion;

	private readonly string _hostReleaseDate;

	private readonly DetailedMapHostOptions _detailedMapHostOptions;

	private readonly DetailedMapCatalogManager _detailedMapCatalogManager;

	private readonly IFloorEvidenceObserver? _floorEvidenceObserver;

	private readonly IRunTelemetryObserver? _runTelemetryObserver;

	private readonly FsdStartAuthorizationCallback? _tryAuthorizeFsdStart;

	private readonly Func<string?>? _fsdStartDenialNoticeProvider;

	private readonly IEncounterSource _encounters;

	private readonly Func<IBossMovementStrategy>? _spinBossMovementFactory;

	private readonly Action<DeepDungeonStateSnapshot>? _stateObserver;

	private readonly NativeDeepDungeonLogMessageSource _logMessageSource;

	internal NativeDeepDungeonLogMessageSource LogMessageSource => _logMessageSource;

	internal IEncounterSource EncounterSource => _encounters;

	private readonly FsdRotationController _rotationControl;

	private readonly FsdCameraController _camera = new FsdCameraController();

	private RunHost? _ddHost;

	private readonly System.Action? _beginTemporaryZeroOffset;

	private readonly System.Action? _endTemporaryZeroOffset;

	private int _fsfScenarioIndex = 1;

	private bool _fsfLoopInfinite;

	private int _fsfLoopCount = 1;

	private string? _runLogExportNotice;

	private bool _runLogExportFailed;

	private bool _currentInDeepDungeon;

	private DeepDungeonStateSnapshot _currentDeepDungeonState = new DeepDungeonStateSnapshot(IsValid: true, IsInDeepDungeonTerritory: false, IsInDuty: false, 0u, 0, DeepDungeonFloorKind.Unknown, IsTransitioning: false, 0L);

	private readonly BgCollisionDebugOverlay _bgCollisionDebug = new BgCollisionDebugOverlay();

	private bool _showBgCollisionOverlay;

	private readonly Dictionary<uint, PomanderVisual[]> _pomanderVisualCache = new Dictionary<uint, PomanderVisual[]>();

	private readonly Dictionary<uint, MagiciteVisual[]> _magiciteVisualCache = new Dictionary<uint, MagiciteVisual[]>();

	private readonly Dictionary<uint, ISharedImmediateTexture?> _iconTextureCache = new Dictionary<uint, ISharedImmediateTexture>();

	private DutyState? _dutyState;

	private RecoveryPotionHelper? _recoveryPotion;

	private readonly AutoFoodHelper _food = new();

	private GenericRecoveryPotionHelper? _genericRecoveryPotion;

	private readonly Runtime.Floor.FixedPartyDutyController _fixedPartyDuty = new();
	private long _lastHostUpdateTicks;
	private long _lastSlowFrameLogTicks;
	private int _lastOffsetSyncFloor = int.MinValue;

	private AutoSprintController? _autoSprint;

	private InstantTeleportController? _instantTeleport;

	private DeepDungeonScopeService? _scopeService;
	internal bool HeightOffsetAllowed => _scopeService?.HeightOffsetAllowed == true;

	private AntiKnockbackController? _antiKnockback;

	private MovementSpeedController? _movementSpeed;

	private ForceMovementController? _forceMovement;

	private bool _recoveryDispatchedThisFrame;
	private readonly RecoveryPriorityGuard _dedicatedGuard = new();
	private readonly RecoveryPriorityGuard _genericGuard = new();

	private string _autoSprintSkipInput = string.Empty;

	private string _autoSprintSkipMessage = string.Empty;

	private bool _autoSprintSkipMessageIsError;

	private RunContext? _bridgeDeleteSaveContext;

	private GenericDeleteSaveFlow? _bridgeDeleteSaveFlow;

	private DateTime _bridgeDeleteSaveTimeoutAt = DateTime.MinValue;

	private int _bridgeDeleteSaveSlotIndex = -1;

	private string _bridgeDeleteSaveStatus = string.Empty;

	private bool _bridgeDeleteSaveStatusIsError;

	private static readonly TimeSpan BridgeDeleteSaveTimeout = TimeSpan.FromSeconds(45L);

	private RunContext? _bridgeLeaveDutyContext;

	private LeaveDutyFlow? _bridgeLeaveDutyFlow;

	private DungeonExitController? _bridgeLeaveDutyRestExitFlow;

	private DateTime _bridgeLeaveDutyTimeoutAt = DateTime.MinValue;

	private string _bridgeLeaveDutyStatus = string.Empty;

	private bool _bridgeLeaveDutyStatusIsError;

	private static readonly TimeSpan BridgeLeaveDutyTimeout = TimeSpan.FromSeconds(75L);

	private bool _pendingPassageFollowup;

	private uint _pendingPassageDungeonId;

	private byte _pendingPassageFloor;

	private int _pendingPassageRoomIndex = -1;

	private DateTime _pendingPassageRetryAt = DateTime.MinValue;

	private DateTime _pendingPassageTimeout = DateTime.MinValue;

	private string? _farmingError;

	private static string[] FarmingModeLabels => L10n.Labels(FarmingModeLabelsZh, FarmingModeLabelsEn);
	private static readonly string[] FarmingModeLabelsZh = new string[5] { "挖宝藏", "强化／陶片", "宝藏发现成就", "死灵术士", "速刷练级" };
	private static readonly string[] FarmingModeLabelsEn = new string[5] { "Hoard hunt", "Potsherds", "Hoard achievement", "Necromancer", "Leveling" };

	private static string[] HoardFloorsetLabels => L10n.Labels(HoardFloorsetLabelsZh, HoardFloorsetLabelsEn);
	private static readonly string[] HoardFloorsetLabelsZh = new string[3] { "21–30 层", "31–40 层", "71–80 层" };
	private static readonly string[] HoardFloorsetLabelsEn = new string[3] { "Floors 21–30", "Floors 31–40", "Floors 71–80" };

	private static string PtUnavailable => PilgrimsTraverseAvailability.State==PilgrimsTraverseAvailability.Availability.Unknown
        ? L10n.Text("等待朝圣交错路数据载入。可先选择其他迷宫。","Waiting for Pilgrim’s Traverse data. Other areas are available.")
        : L10n.Text("当前客户端缺少朝圣交错路数据，请选择其他迷宫。","Pilgrim’s Traverse is unavailable in this client. Select another dungeon.");
	private static string[] FarmingDungeonLabels => DungeonLabelsFor(PilgrimsTraverseAvailability.IsAvailable);
	private static string[] DungeonLabelsFor(bool includePt) => includePt
		? L10n.Labels(FarmingDungeonLabelsZh, FarmingDungeonLabelsEn)
		: L10n.Labels(FarmingDungeonLabelsWithoutPtZh, FarmingDungeonLabelsWithoutPtEn);

	private static uint[] FarmingDungeonIds => PilgrimsTraverseAvailability.IsAvailable
		? new uint[4] { 4u, 1u, 2u, 3u }
		: new uint[3] { 1u, 2u, 3u };

	private static readonly string[] FarmingDungeonLabelsWithoutPtZh = new string[3] { "死者宫殿", "天之御柱", "正统优雷卡" };

	private static readonly string[] FarmingDungeonLabelsWithoutPtEn = new string[3] { "Palace of the Dead", "Heaven-on-High", "Eureka Orthos" };
	private static readonly string[] FarmingDungeonLabelsZh = new string[4] { "朝圣交错路", "死者宫殿", "天之御柱", "正统优雷卡" };
	private static readonly string[] FarmingDungeonLabelsEn = new string[4] { "Pilgrim's Traverse", "Palace of the Dead", "Heaven-on-High", "Eureka Orthos" };

	private static string HostDeniedFsdStartError => L10n.Text("启动请求被宿主拒绝。", "Host denied the start request.");

	private const uint ColHead = 4278247679u;

	private const uint ColOpen = 4287430576u;

	private const uint ColDone = 4283783776u;

	private const uint ColRetry = 4282425599u;

	private const uint ColDead = 4283453680u;

	private const uint ColArrow = 4278247679u;

	private FloorMap? _overlayTemplate;

	private FloorMapKey? _overlayMapKey;

	private NavBitmap? _overlayMap;

	private int _overlayMapFloor;

	private DateTime _nextOverlayMapRefresh;

	private readonly string _checkpointPath;

	private ProgressionCheckpoint? _checkpoint;

	private (string Message, bool CanReplace)? _checkpointIssue;

	private readonly PalantirProvider _roomPresentationPalantirProvider = new PalantirProvider();

	private RoomPresentationScope? _roomPresentationScope;

	private int _selectedRoomIndex = -1;

	private bool _deepDungeonLandmarkSpritesInitialized;

	private bool _deepDungeonLandmarkSpriteFailureLogged;

	private DeepDungeonLandmarkSprite? _deepDungeonHomeSprite;

	private DeepDungeonLandmarkSprite? _deepDungeonReturnSprite;

	private DeepDungeonLandmarkSprite? _deepDungeonPassageSprite;

	private string _deepDungeonLandmarkSpriteError = string.Empty;

	private static ICallGateSubscriber<bool>? _wrathRotationState;

	private static ICallGateSubscriber<bool>? _rsrRotationState;

	private static ICallGateSubscriber<bool>? _promeRotationState;

	private static ICallGateSubscriber<bool>? _promeRotationStop;

	private static ICallGateSubscriber<bool>? _promeRotationStart;

	private static ICallGateSubscriber<string, object>? _rsrRotationMode;

	private static readonly DateTime[] RotationErrorRetryAt = new DateTime[Enum.GetValues<FsdRotationProvider>().Length + 1];

	private static string[] FloorMapSources => L10n.Labels(FloorMapSourcesZh, FloorMapSourcesEn);
	private static readonly string[] FloorMapSourcesZh = new string[2] { "即时构建", "内建地图" };
	private static readonly string[] FloorMapSourcesEn = new string[2] { "Live", "Built-in" };

	private NavBitmap? _displayedMap;

	private int _displayedMapFloor;

	private readonly List<(Vector2 Start, Vector2 End)> _floorMapStrips = new List<(Vector2, Vector2)>();

	private static readonly int[] PilgrimsDebugStartFloors = new int[5] { 1, 21, 31, 51, 71 };

	private string? _debugStartNotice;

	internal DutyState? DutyState => _dutyState;

	internal bool IsRunActive => _ddHost?.FsdActive ?? false;

	internal string? ActiveDetailedMapReleaseId => _detailedMapCatalogManager.ActiveRunReleaseId;

	public DeepDungeonStateSnapshot CurrentDeepDungeonState => _currentDeepDungeonState;

	private bool IsFixedFloorsetHoard
	{
		get
		{
			if (_configuration.Farming.DungeonId == 4)
			{
				int fsfScenarioIndex = _fsfScenarioIndex;
				if ((fsfScenarioIndex == 0 || fsfScenarioIndex == 1) && _configuration.Farming.Mode == FarmingMode.Hoard && !_configuration.Farming.DirectedHoard)
				{
					return _configuration.Farming.GetPreferences(_configuration).BandedEnabled == true;
				}
			}
			return false;
		}
	}

	private (ulong Character, FsdFarmingRequest Request, int Completed, FarmingSession? Held)? _pausedHoard;
    private FarmingSession? _resumingTarget;
    private int _resumingHoardLoops;
    private bool HoardPausePending => _ddHost?.ActiveFarming?.Session.PauseHoard != null;

    private bool ProgressionPauseLocked
	{
		get
		{
			if (!(_checkpoint != null))
			{
				return _pausedHoard != null || HoardPausePending || _ddHost?.ActiveFarming?.Session.PersistPause != null;
			}
			return true;
		}
	}

	private void ClearStalePauseFeedback()
	{
		if (!ProgressionPauseLocked)
		{
			_checkpointIssue = null;
			_farmingError = null;
		}
	}

	private bool CanRequestProgressionPause
	{
		get
		{
			FarmingScenario activeFarming = _ddHost?.ActiveFarming;
			if (activeFarming != null && !EurekaOrthosPolicy.AllowsProgressionPause(activeFarming.Session.Plan.DungeonId))
			{
				return false;
			}
			if (!EurekaOrthosPolicy.AllowsProgressionPause(_configuration.Farming.DungeonId))
			{
				return false;
			}
			if (!ProgressionPauseLocked)
			{
				RunHost? ddHost = _ddHost;
				if (ddHost == null)
				{
					return false;
				}
				return ddHost.ActiveFarming?.CanRequestPause == true;
			}
			return false;
		}
	}

	public object StartPilgrimsTraverseFsd(int startFloor, int targetLoops, bool infinite, string? confirmation, string? leaveModeOverride = null)
	{
		if (!PilgrimsTraverseAvailability.IsAvailable)
		{
			return new
			{
				ok = false,
				error = PtUnavailable,
				snapshot = GetMobPilotSnapshot()
			};
		}
		if (!string.Equals(confirmation, "start-pt-ddh", StringComparison.Ordinal))
		{
			return new
			{
				ok = false,
				error = "Starting real Deep Dungeon requires confirm=start-pt-ddh.",
				snapshot = GetMobPilotSnapshot()
			};
		}
		if (startFloor != 21 && startFloor != 31 && startFloor != 71)
		{
			return new
			{
				ok = false,
				error = "Only Pilgrim's Traverse 21, 31, or 71 starts are supported."
			};
		}
		if (!TryValidateStartupPreflight(out string error))
		{
			return new
			{
				ok = false,
				error = error,
				snapshot = GetMobPilotSnapshot()
			};
		}
		if (!TryAuthorizeOutsideDutyOperation(OutsideDutyOperation.StartOrEnter, out error))
		{
			return new
			{
				ok = false,
				error = error,
				snapshot = GetMobPilotSnapshot()
			};
		}
		if (_currentInDeepDungeon)
		{
			return new
			{
				ok = false,
				error = "Player is already in a Deep Dungeon territory.",
				snapshot = GetMobPilotSnapshot()
			};
		}
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		IGameObject gameObject = FindObjectByBaseId(1054942u);
		if (localPlayer == null)
		{
			return new
			{
				ok = false,
				error = "Local player is unavailable.",
				snapshot = GetMobPilotSnapshot()
			};
		}
		if (localPlayer.IsDead)
		{
			return new
			{
				ok = false,
				error = "Local player is dead.",
				snapshot = GetMobPilotSnapshot()
			};
		}
		if (Service.Condition[ConditionFlag.InCombat])
		{
			return new
			{
				ok = false,
				error = "Local player is in combat.",
				snapshot = GetMobPilotSnapshot()
			};
		}
		if (VNav.Path.IsRunning() || VNav.Path.NumWaypoints() > 0)
		{
			return new
			{
				ok = false,
				error = "VNav pathing is still active.",
				snapshot = GetMobPilotSnapshot()
			};
		}
		if (gameObject == null)
		{
			return new
			{
				ok = false,
				error = "Pilgrim's Traverse entry NPC is not loaded.",
				snapshot = GetMobPilotSnapshot()
			};
		}
		float num = Vector3.Distance(localPlayer.Position, gameObject.Position);
		if (num > 30f)
		{
			return new
			{
				ok = false,
				error = $"Pilgrim's Traverse entry NPC is too far for automatic entry movement ({num:F1}m).",
				snapshot = GetMobPilotSnapshot()
			};
		}
		int num2 = Math.Max(1, targetLoops);
		FsdFarmingRequest request = new FsdFarmingRequest(FarmingMode.Hoard, SaveUse.Create, startFloor, num2, infinite, new FarmingTargets(_configuration.NecromancerAutoBandedFarmEnabled, _configuration.NecromancerAutoOpenGoldChest, _configuration.NecromancerAutoOpenSilverChest, _configuration.NecromancerAutoOpenBronzeChest));
		if (!TryStartFarming(request, out string error2))
		{
			return new
			{
				ok = false,
				error = error2,
				snapshot = GetMobPilotSnapshot()
			};
		}
		_bridgeDeleteSaveStatus = string.Empty;
		_bridgeDeleteSaveStatusIsError = false;
		_fsfScenarioIndex = ((startFloor == 21) ? 0 : ((startFloor == 31) ? 1 : 2));
		_configuration.NecromancerFsdScenarioIndex = _fsfScenarioIndex;
		_configuration.Farming.Mode = FarmingMode.Hoard;
		_configuration.Save();
		RunHost ddHost = _ddHost;
		if (!ApplyLeaveModeOverride(ddHost, leaveModeOverride, out string error3, out string appliedLeaveMode))
		{
			ddHost.StopFsd("requested", null, "StartPilgrimsTraverseFsd");
			_lastRunCompleted = false;
			return new
			{
				ok = false,
				error = error3,
				snapshot = GetMobPilotSnapshot()
			};
		}
		return new
		{
			ok = true,
			hostIdentity = _hostIdentity,
			hostVersion = _hostVersion,
			fsdEngineVersion = FsdEngineIdentity.InformationalVersion,
			startFloor = startFloor,
			targetLoops = num2,
			infinite = infinite,
			leaveMode = appliedLeaveMode,
			snapshot = GetMobPilotSnapshot()
		};
	}

	public FsdControlResult StopDeepDungeonFsd()
	{
		if (_ddHost == null || !_ddHost.FsdActive)
		{
			return new FsdControlResult(Ok: false, L10n.Text("当前没有运行中的探索。", "No active run."), null, GetMobPilotSnapshot());
		}
		VNav.Path.Stop();
		_ddHost.StopFsd("requested", null, "StopDeepDungeonFsd");
		_lastRunCompleted = false;
		if (_ddHost.FsdActive)
		{
			return new FsdControlResult(Ok: false, L10n.Text("停止请求未生效，探索仍在运行。", "Stop failed. Run still active."), null, GetMobPilotSnapshot());
		}
		return new FsdControlResult(Ok: true, null, null, GetMobPilotSnapshot());
	}

	public object GetPilgrimsTraverseFsdPreflight(int startFloor)
	{
		if (!PilgrimsTraverseAvailability.IsAvailable)
		{
			return new
			{
				ok = false,
				ready = false,
				startFloor = startFloor,
				blockers = new string[1] { PtUnavailable },
				warnings = Array.Empty<string>(),
				snapshot = GetMobPilotSnapshot()
			};
		}
		List<string> list = new List<string>();
		List<string> list2 = new List<string>();
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		IGameObject gameObject = FindObjectByBaseId(1054942u);
		bool deepDungeonSaveData = DeepDungeonUi.IsAddonOpen("DeepDungeonSaveData");
		bool deepDungeonMenu = DeepDungeonUi.IsAddonOpen("DeepDungeonMenu");
		bool selectYesno = DeepDungeonUi.IsAddonOpen("SelectYesno");
		bool selectString = DeepDungeonUi.IsAddonOpen("SelectString");
		bool talk = DeepDungeonUi.IsAddonOpen("Talk") || DeepDungeonUi.IsAddonOpen("EventTalk");
		bool contentsFinderConfirm = DeepDungeonUi.IsAddonOpen("ContentsFinderConfirm");
		object saveSlots = BuildBridgeSaveSlotSnapshot(out var _, out var _);
		bool flag = VNav.Path.IsRunning();
		int num = VNav.Path.NumWaypoints();
		bool flag2 = Service.Condition[ConditionFlag.InCombat];
		bool flag3 = _dutyState != null;
		float? distance = null;
		if (startFloor != 21 && startFloor != 31 && startFloor != 71)
		{
			list.Add("Only Pilgrim's Traverse 21, 31, or 71 starts are supported.");
		}
		if (!flag3)
		{
			list2.Add("Deep Dungeon duty state is not initialized yet; start-pt will initialize it before starting.");
		}
		if (_currentInDeepDungeon)
		{
			list.Add("Player is already in a Deep Dungeon territory.");
		}
		OutsideDutyOperationDecision outsideDutyOperationDecision = GetOutsideDutyOperationDecision(OutsideDutyOperation.StartOrEnter);
		if (!outsideDutyOperationDecision.Allowed)
		{
			list.Add(BuildOutsideDutyOperationConflictError(OutsideDutyOperation.StartOrEnter, outsideDutyOperationDecision.Conflict));
		}
		if (localPlayer == null)
		{
			list.Add("Local player is unavailable.");
		}
		else
		{
			if (localPlayer.IsDead)
			{
				list.Add("Local player is dead.");
			}
			if (flag2)
			{
				list.Add("Local player is in combat.");
			}
		}
		if (flag || num > 0)
		{
			list.Add("VNav pathing is still active.");
		}
		if (gameObject == null)
		{
			list.Add("Pilgrim's Traverse entry NPC is not loaded.");
		}
		else if (localPlayer != null)
		{
			distance = Vector3.Distance(localPlayer.Position, gameObject.Position);
			if (distance.Value > 30f)
			{
				list.Add($"Pilgrim's Traverse entry NPC is too far for automatic entry movement ({distance.Value:F1}m).");
			}
			else if (distance.Value > NpcInteractionGuard.MaxInteractDistance)
			{
				list2.Add($"Pilgrim's Traverse entry NPC is outside direct interaction range ({distance.Value:F1}m); entry flow will move to it.");
			}
		}
		if (localPlayer != null && gameObject == null && !_currentInDeepDungeon)
		{
			list2.Add("If the player is not at the Pilgrim's Traverse entry area, transport near Vanthau before starting exploration.");
		}
		object mobPilotSnapshot = GetMobPilotSnapshot();
		return new
		{
			ok = true,
			ready = (list.Count == 0),
			startFloor = startFloor,
			blockers = list.ToArray(),
			warnings = list2.ToArray(),
			player = ((localPlayer == null) ? null : new
			{
				name = localPlayer.Name.ToString(),
				IsDead = localPlayer.IsDead,
				inCombat = flag2,
				position = SnapshotVector(localPlayer.Position)
			}),
			ptNpc = new
			{
				baseId = 1054942u,
				found = (gameObject != null),
				distance = distance,
				maxInteractDistance = NpcInteractionGuard.MaxInteractDistance,
				autoMoveMaxDistance = 30f,
				position = SnapshotVector(gameObject?.Position)
			},
			ui = new { deepDungeonSaveData, deepDungeonMenu, selectYesno, selectString, talk, contentsFinderConfirm },
			saveSlots = saveSlots,
			vnav = new
			{
				running = flag,
				waypoints = num
			},
			dutyState = new
			{
				available = flag3,
				willInitializeOnStart = !flag3
			},
			snapshot = mobPilotSnapshot
		};
	}

	public object CloseDeepDungeonEntryWindowsForBridge()
	{
		RunHost? ddHost = _ddHost;
		if (ddHost != null && ddHost.AssistModeActive)
		{
			return new
			{
				ok = false,
				error = "Refusing to close Deep Dungeon UI while automation is active.",
				snapshot = GetMobPilotSnapshot()
			};
		}
		if (_bridgeLeaveDutyContext != null)
		{
			return new
			{
				ok = false,
				error = "Refusing to close Deep Dungeon UI while a leave-duty session is active.",
				snapshot = GetMobPilotSnapshot()
			};
		}
		if (_bridgeDeleteSaveContext != null || _bridgeDeleteSaveFlow != null)
		{
			return new
			{
				ok = false,
				error = "Refusing to close Deep Dungeon UI while a save-delete session is active.",
				snapshot = GetMobPilotSnapshot()
			};
		}
		if (!DeepDungeonUi.CloseDeepDungeonEntryWindows())
		{
			return new
			{
				ok = false,
				error = "Refusing to force-close an entry selection or confirmation; cancel the dialog in-game first.",
				snapshot = GetMobPilotSnapshot()
			};
		}
		_bridgeDeleteSaveStatus = string.Empty;
		_bridgeDeleteSaveStatusIsError = false;
		return new
		{
			ok = true,
			snapshot = GetMobPilotSnapshot()
		};
	}

	public object StartPilgrimsTraverseDeleteSaveSlot(int slotNumber, string? confirmation)
	{
		if (!PilgrimsTraverseAvailability.IsAvailable)
		{
			return new
			{
				ok = false,
				error = PtUnavailable,
				snapshot = GetMobPilotSnapshot()
			};
		}
		if (SaveEventCompat.Strict)
            return new { ok=false, error="TW: only a verified save created by the running task can be cleaned up." };
        if (!string.Equals(confirmation, "delete-pt-save-slot", StringComparison.Ordinal))
		{
			return new
			{
				ok = false,
				error = "Deleting a real Pilgrim's Traverse save requires confirm=delete-pt-save-slot.",
				snapshot = GetMobPilotSnapshot()
			};
		}
		if (slotNumber != 1 && slotNumber != 2)
		{
			return new
			{
				ok = false,
				error = "slotNumber must be 1 or 2.",
				snapshot = GetMobPilotSnapshot()
			};
		}
		if (!TryAuthorizeOutsideDutyOperation(OutsideDutyOperation.DeleteSave, out string error))
		{
			return new
			{
				ok = false,
				error = error,
				snapshot = GetMobPilotSnapshot()
			};
		}
		if (_currentInDeepDungeon)
		{
			return new
			{
				ok = false,
				error = "Refusing to delete a PT save while inside Deep Dungeon.",
				snapshot = GetMobPilotSnapshot()
			};
		}
		EnsureGeneralAssists();
		if (_dutyState == null)
		{
			return new
			{
				ok = false,
				error = "Deep Dungeon duty state is unavailable.",
				snapshot = GetMobPilotSnapshot()
			};
		}
		int num = slotNumber - 1;
		_bridgeDeleteSaveContext = new RunContext(_encounters, _configuration, _dutyState, new DetailedMapRunSnapshot(DetailedMapRuntimePolicy.PalantirOnly, null, null));
		_bridgeDeleteSaveFlow = new GenericDeleteSaveFlow(DungeonCatalog.PilgrimsTraverse, num);
		_bridgeDeleteSaveFlow.Prepare(_bridgeDeleteSaveContext);
		_bridgeDeleteSaveTimeoutAt = DateTime.Now.Add(BridgeDeleteSaveTimeout);
		_bridgeDeleteSaveSlotIndex = num;
		_bridgeDeleteSaveStatus = $"PT save delete started for slot {slotNumber}.";
		_bridgeDeleteSaveStatusIsError = false;
		Service.Log.Warning($"[FsdEngine] Explicit PT save delete bridge session started for slot {slotNumber}.");
		return new
		{
			ok = true,
			slotNumber = slotNumber,
			snapshot = GetMobPilotSnapshot()
		};
	}

	public object StartDeepDungeonLeaveDuty(string? confirmation)
	{
		if (!string.Equals(confirmation, "leave-deep-dungeon", StringComparison.Ordinal))
		{
			return new
			{
				ok = false,
				error = "Leaving a real Deep Dungeon duty requires confirm=leave-deep-dungeon.",
				snapshot = GetMobPilotSnapshot()
			};
		}
		if (!TryAuthorizeOutsideDutyOperation(OutsideDutyOperation.LeaveDuty, out string error))
		{
			return new
			{
				ok = false,
				error = error,
				snapshot = GetMobPilotSnapshot()
			};
		}
		if (!_currentInDeepDungeon)
		{
			return new
			{
				ok = false,
				error = "Player is not in a Deep Dungeon territory.",
				snapshot = GetMobPilotSnapshot()
			};
		}
		EnsureGeneralAssists();
		if (_dutyState == null)
		{
			return new
			{
				ok = false,
				error = "Deep Dungeon duty state is unavailable.",
				snapshot = GetMobPilotSnapshot()
			};
		}
		_bridgeLeaveDutyContext = new RunContext(_encounters, _configuration, _dutyState, new DetailedMapRunSnapshot(DetailedMapRuntimePolicy.PalantirOnly, null, null));
		if (_bridgeLeaveDutyContext.Duty.IsInDuty)
		{
			_bridgeLeaveDutyFlow = new LeaveDutyFlow(requireValidatedAbandonPrompt: true);
			_bridgeLeaveDutyFlow.Prepare(_bridgeLeaveDutyContext);
		}
		else
		{
			_bridgeLeaveDutyFlow = null;
		}
		_bridgeLeaveDutyRestExitFlow = null;
		_bridgeLeaveDutyTimeoutAt = DateTime.Now.Add(BridgeLeaveDutyTimeout);
		_bridgeLeaveDutyStatus = (_bridgeLeaveDutyContext.Duty.IsInDuty ? "Leave: explicit leave-duty started." : "Leave: explicit PT rest exit started.");
		_bridgeLeaveDutyStatusIsError = false;
		Service.Log.Warning("[FsdEngine] Explicit Deep Dungeon leave-duty bridge session started.");
		return new
		{
			ok = true,
			snapshot = GetMobPilotSnapshot()
		};
	}

	internal static uint ResolveActivityDungeonId(uint farmingId, uint checkpointId, uint dutyId, uint configId)
	{
		if (farmingId > 0u)
		{
			return farmingId;
		}
		if (checkpointId > 0u)
		{
			return checkpointId;
		}
		if (dutyId > 0u)
		{
			return dutyId;
		}
		return configId;
	}

	internal static string? ResolveActivityDungeonName(uint dungeonId)
	{
		return dungeonId switch
		{
			1u => L10n.Text("死者宫殿", "Palace of the Dead"),
			2u => L10n.Text("天之御柱", "Heaven-on-High"),
			EurekaOrthosPolicy.DungeonId => L10n.Text("正统优雷卡", "Eureka Orthos"),
			4u => L10n.Text("朝圣交错路", "Pilgrim's Traverse"),
			_ => null
		};
	}

	internal static string ResolveHostReleaseDate(string value)
	{
		return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
	}

	internal FsdActivitySnapshot CurrentActivitySnapshot => _currentActivitySnapshot;

	internal string GetCommandStatusSummary()
	{
		PublishActivitySnapshot();
		return FsdCommandStatusFormatter.Format(in _currentActivitySnapshot);
	}

	private void PublishActivitySnapshot()
	{
		RunHost? host = _ddHost;
		bool active = host?.FsdActive == true;
		bool transitioning = active && _dutyState?.IsTransitioning == true;
		bool observing = active && (_dutyState?.StateReadFailed == true || (host?.DutyObservationUnavailable ?? false));
		bool leaving = _bridgeLeaveDutyContext != null || _bridgeLeaveDutyFlow != null || (host?.IsLeavingDuty == true);
		bool deleting = _bridgeDeleteSaveContext != null || _bridgeDeleteSaveFlow != null;
		FarmingScenario? farming = host?.ActiveFarming;
		bool leavingOutside = farming?.IsLeavingDuty == true;
		bool deletingOutside = farming?.IsDeletingSave == true;
		bool readingSave = farming?.IsVerifyingEntry == true;
		bool creatingSave = farming?.IsCreatingSave == true;
		bool entering = farming?.IsEntering == true && !readingSave && !creatingSave;
		bool approaching = active && !_currentInDeepDungeon && !entering && !readingSave && !creatingSave && !leavingOutside && !deletingOutside;
		string? error = null;
		if (!active)
		{
			error = _farmingError;
			if (string.IsNullOrWhiteSpace(error) && (_bridgeLeaveDutyStatusIsError || _bridgeDeleteSaveStatusIsError))
			{
				error = _bridgeLeaveDutyStatusIsError ? _bridgeLeaveDutyStatus : _bridgeDeleteSaveStatus;
			}
			if (string.IsNullOrWhiteSpace(error) && (host?.CurrentStatusIsError == true || host?.LastStatusIsError == true))
			{
				error = host.CurrentStatusIsError ? host.CurrentStatus : host.LastStatus;
			}
		}
		bool errorStopped = (!active && !string.IsNullOrWhiteSpace(error)) || (active && host?.CurrentStatusIsError == true);
		string? errorReason = errorStopped ? (active ? host?.CurrentStatus : error) : null;
		bool paused = ManualInterventionActive || FsdActivityProjector.PausedForSnapshot(active, ProgressionPauseLocked);
		uint dungeonId = ResolveActivityDungeonId(
			farming?.Session.Plan.DungeonId ?? 0u,
			_checkpoint?.Plan.DungeonId ?? 0u,
			_dutyState?.DungeonId ?? 0u,
			_configuration.Farming.DungeonId);
		string? dungeonName = ResolveActivityDungeonName(dungeonId);
		int? floor = null;
		bool hasValidFloor = false;
		if (_currentInDeepDungeon && !transitioning && _dutyState is { IsInDuty: true, Floor: > 0 })
		{
			floor = _dutyState.Floor;
			hasValidFloor = true;
		}
		if (host != null)
		{
			_lastRunCompleted = host.LastRunCompleted;
		}
		bool completed = !active && !paused && !errorStopped && _lastRunCompleted;
		FloorActivityProjection? floorProjection = active && _currentInDeepDungeon && _dutyState?.IsInDuty == true
			? host?.FloorController.GetActivityProjection()
			: null;
		FsdActivityInputs inputs = new FsdActivityInputs(
			_activitySessionGeneration,
			active,
			active && host?.FsdActive == true,
			paused,
			errorStopped,
			errorReason,
			leaving || leavingOutside,
			deleting || deletingOutside,
			transitioning,
			observing,
			Service.LocalPlayer?.IsDead == true,
			dungeonName,
			floor,
			hasValidFloor,
			completed,
			approaching,
			readingSave,
			creatingSave,
			entering,
			deletingOutside,
			leavingOutside,
			floorProjection);
		_currentActivitySnapshot = FsdActivityProjector.Project(inputs);
	}

	public unsafe object GetMobPilotSnapshot()
	{
		RunHost ddHost = _ddHost;
		bool flag = ddHost?.AssistModeActive ?? false;
		RunHost runHost = (flag ? ddHost : null);
		(bool, string, int, int, bool, bool, uint, byte, bool)? tuple = runHost?.GetStatusSnapshot();
		FloorWorkDebugSnapshot debug = runHost?.FloorController.GetDebugSnapshot();
		EventFramework* ptr = EventFramework.Instance();
		InstanceContentDeepDungeon* ptr2 = ((ptr != null) ? ptr->GetInstanceContentDeepDungeon() : null);
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		IGameObject target = Service.TargetManager.Target;
		int playerRoom = ((ptr2 != null) ? RoomGraph.GetLocalPlayerRoomIndex(ptr2) : (-1));
		string text = runHost?.CurrentStatus ?? string.Empty;
		bool flag2 = runHost?.CurrentStatusIsError ?? false;
		string text2 = debug?.Status ?? string.Empty;
		string text3;
		if ((flag2 || (runHost != null && runHost.DutyObservationUnavailable)) && !string.IsNullOrWhiteSpace(text))
		{
			text3 = text;
		}
		else
		{
			text3 = ((!string.IsNullOrWhiteSpace(text2)) ? text2 : text);
		}
		bool flag3 = _bridgeLeaveDutyContext != null;
		string text4 = ((!flag3) ? string.Empty : (_bridgeLeaveDutyContext?.StatusLine ?? _bridgeLeaveDutyStatus));
		bool flag4 = flag3 && (_bridgeLeaveDutyContext?.StatusIsError ?? _bridgeLeaveDutyStatusIsError);
		if (flag3)
		{
			text3 = (string.IsNullOrWhiteSpace(text4) ? _bridgeLeaveDutyStatus : text4);
		}
		string mode;
		if (ddHost != null && flag)
		{
			mode = (ddHost.FsdActive ? "FSD" : "none");
		}
		else
		{
			mode = (flag3 ? "leave-duty" : "none");
		}
		bool flag5 = _bridgeDeleteSaveFlow != null;
		RunOptions runOptions = runHost?.RunOptionsProvider?.Current;
		string hostIdentity = _hostIdentity;
		string hostVersion = _hostVersion;
		string informationalVersion = FsdEngineIdentity.InformationalVersion;
		bool currentInDeepDungeon = _currentInDeepDungeon;
		bool hostActive = flag;
		string scenario = runHost?.CurrentScenarioName ?? string.Empty;
		int completedLoops = runHost?.CompletedLoops ?? 0;
		string cycleUnit = runHost?.CycleUnit ?? string.Empty;
		int farmingFailures = runHost?.FarmingFailures ?? 0;
		bool holdOnFailure = runHost != null && runHost.Context?.FarmingPlan?.HoldOnFailure == true;
		bool holdAfterClear = runHost != null && runHost.Context?.FarmingPlan?.HoldAfterClear == true;
		int hoardDiscoveries = runHost?.HoardDiscoveries ?? 0;
		string preparedSave = runHost?.PreparedSaveDescription ?? string.Empty;
		int targetLoops = runHost?.TargetLoops ?? 0;
		bool infiniteLoops = runHost?.Infinite ?? false;
		string leaveMode = runOptions?.LeaveMode.ToString() ?? string.Empty;
		int leaveAfterMinutes = runOptions?.LeaveAfterMinutes ?? 0;
		bool inDuty = tuple?.Item6 ?? (ptr2 != null);
		bool playerDead = localPlayer?.IsDead ?? false;
		uint? playerHp = localPlayer?.CurrentHp;
		uint? playerMaxHp = localPlayer?.MaxHp;
		uint? playerJobId = localPlayer?.ClassJob.RowId;
		bool inCombat = Service.Condition[ConditionFlag.InCombat];
		bool vnavRunning = VNav.Path.IsRunning();
		int vnavWaypoints = VNav.Path.NumWaypoints();
		var directMovement = new
		{
			owner = DirectMovementController.ActiveOwner,
			inputHooksReady = DirectMovementController.InputHooksReady,
			initializationFailure = DirectMovementController.InitializationFailure,
			moduleMvid = typeof(DirectMovementController).Module.ModuleVersionId
		};
		var camera = new
		{
			northLocked = _camera.NorthLocked,
			observedHeadingRadians = _camera.ObservedHeading,
			headingRadians = _camera.AppliedHeading
		};
		object? bossMovement = runHost?.FloorController.BossMovementSnapshot;
		object? sceneObservation = DeepDungeonSceneObservation.Capture(ptr2);
		ulong currentTargetId = target?.GameObjectId ?? 0;
		uint dungeonId = ((ptr2 != null) ? ptr2->DeepDungeonId : (tuple?.Item7 ?? 0));
		byte floor = ((ptr2 != null) ? ptr2->Floor : (tuple?.Item8 ?? 0));
		bool passageOpen = ((ptr2 != null) ? DeepDungeonHelper.IsPassageOpen(ptr2) : (tuple?.Item9 ?? false));
		string phase = debug?.Phase.ToString() ?? string.Empty;
		string taskPhase = debug?.TaskPhase ?? string.Empty;
		string status = text3;
		bool statusIsError = (flag3 ? flag4 : flag2);
		int hoardCount = debug?.HoardCount ?? 0;
		string hoardEvidenceState = debug?.HoardEvidenceState.ToString() ?? string.Empty;
		object? cachedHoardIndicator = SnapshotVector(debug?.CachedHoardIndicatorPos);
		FloorWorkDebugSnapshot floorWorkDebugSnapshot = debug;
		int? emptyCount;
		int? currentTargetRoom;
		if ((object)floorWorkDebugSnapshot == null)
		{
			emptyCount = null;
			currentTargetRoom = emptyCount;
		}
		else
		{
			currentTargetRoom = floorWorkDebugSnapshot.CurrentTargetRoom;
		}
		string error;
		bool observable;
		return new
		{
			ok = true,
			hostIdentity = hostIdentity,
			hostVersion = hostVersion,
			fsdEngineVersion = informationalVersion,
			inDeepDungeonTerritory = currentInDeepDungeon,
			mode = mode,
			hostActive = hostActive,
			scenario = scenario,
			completedLoops = completedLoops,
			cycleUnit = cycleUnit,
			farmingFailures = farmingFailures,
			holdOnFailure = holdOnFailure,
			holdAfterClear = holdAfterClear,
			hoardDiscoveries = hoardDiscoveries,
			preparedSave = preparedSave,
			targetLoops = targetLoops,
			infiniteLoops = infiniteLoops,
			leaveMode = leaveMode,
			leaveAfterMinutes = leaveAfterMinutes,
			inDuty = inDuty,
			playerDead = playerDead,
			playerHp = playerHp,
			playerMaxHp = playerMaxHp,
			playerJobId = playerJobId,
			inCombat = inCombat,
			vnavRunning = vnavRunning,
			vnavWaypoints = vnavWaypoints,
			directMovement = directMovement,
			camera = camera,
			bossMovement = bossMovement,
			sceneObservation = sceneObservation,
			currentTargetId = currentTargetId,
			dungeonId = dungeonId,
			floor = floor,
			passageOpen = passageOpen,
			playerRoom = playerRoom,
			phase = phase,
			taskPhase = taskPhase,
			status = status,
			statusIsError = statusIsError,
			hoardCount = hoardCount,
			hoardEvidenceState = hoardEvidenceState,
			cachedHoardIndicator = cachedHoardIndicator,
			currentTargetRoom = currentTargetRoom,
			roomPath = (debug?.RoomPath.ToArray() ?? Array.Empty<int>()),
			completedRooms = (debug?.CompletedRooms.OrderBy((int room) => room).ToArray() ?? Array.Empty<int>()),
			roomPlan = (debug?.Work.Select((ObjectiveSite site) =>
			{
				int roomIndex = site.RoomIndex;
				ObjectiveSiteKind kind = site.Kind;
				bool shouldProbeHoard = kind == ObjectiveSiteKind.Candidate || kind == ObjectiveSiteKind.HoardIndicator || kind == ObjectiveSiteKind.Hoard;
				bool shouldSearchChests = site.Kind == ObjectiveSiteKind.ConfirmedChest;
				kind = site.Kind;
				return new
				{
					RoomIndex = roomIndex,
					shouldProbeHoard = shouldProbeHoard,
					shouldSearchChests = shouldSearchChests,
					shouldVisitForIntel = (kind == ObjectiveSiteKind.RoomProbe || kind == ObjectiveSiteKind.PassageSearch),
					hoardEvidenceState = debug.HoardEvidenceState.ToString(),
					kind = site.Kind.ToString(),
					Key = site.Key,
					position = SnapshotVector(site.Position)
				};
			}).ToArray() ?? []),
			companions = new
			{
				farmingMode = runHost?.Context?.FarmingPlan?.Mode.ToString(),
				rotationProvider = _configuration.Rotation.Provider.ToString(),
				rotationSuppressionActive = (IsRunActive && runHost != null && runHost.Context?.FarmingPlan?.ReusesSave == true),
				rotationDesiredEnabled = (IsRunActive ? new bool?(_rotationControl.DesiredEnabled) : ((bool?)null)),
				rotationConfigurationError = (TryValidateRotation(out error) ? null : error),
				rotationFailure = _rotationControl.FailedProvider?.ToString(),
				rsr = ReadRotationState(FsdRotationProvider.RotationSolverReborn).ToString(),
				wrath = ReadRotationState(FsdRotationProvider.WrathCombo).ToString(),
				prome = ReadRotationState(FsdRotationProvider.PromeRotation).ToString()
			},
			saveSlots = BuildBridgeSaveSlotSnapshot(out observable, out emptyCount),
			saveDelete = new
			{
				active = flag5,
				slotNumber = ((flag5 && _bridgeDeleteSaveSlotIndex >= 0) ? new int?(_bridgeDeleteSaveSlotIndex + 1) : ((int?)null)),
				status = ((!flag5) ? string.Empty : (_bridgeDeleteSaveContext?.StatusLine ?? _bridgeDeleteSaveStatus)),
				statusIsError = (flag5 && (_bridgeDeleteSaveContext?.StatusIsError ?? _bridgeDeleteSaveStatusIsError))
			},
			leaveDuty = new
			{
				active = flag3,
				status = (flag3 ? text3 : string.Empty),
				statusIsError = flag4
			},
			recorderPath = (runHost?.FloorController.RunRecorderPath ?? string.Empty),
			lastFsd = new
			{
				status = (flag ? string.Empty : (ddHost?.LastStatus ?? string.Empty)),
				statusIsError = (!flag && (ddHost?.LastStatusIsError ?? false))
			},
			lastSaveDelete = new
			{
				status = (flag5 ? string.Empty : _bridgeDeleteSaveStatus),
				statusIsError = (!flag5 && _bridgeDeleteSaveStatusIsError)
			},
			lastLeaveDuty = new
			{
				status = (flag3 ? string.Empty : _bridgeLeaveDutyStatus),
				statusIsError = (!flag3 && _bridgeLeaveDutyStatusIsError)
			}
		};
	}

	private static IGameObject? FindObjectByBaseId(uint baseId)
	{
		foreach (IGameObject gameObject in Service.GameObjects)
		{
			if (gameObject != null && gameObject.BaseId == baseId)
			{
				return gameObject;
			}
		}
		return null;
	}

	private static object? SnapshotVector(Vector3? value)
	{
		if (!value.HasValue)
		{
			return null;
		}
		return SnapshotVector(value.Value);
	}

	private static object SnapshotVector(Vector3 value)
	{
		return new
		{
			x = value.X,
			y = value.Y,
			z = value.Z
		};
	}

	private static object BuildBridgeSaveSlotSnapshot(out bool observable, out int? emptyCount)
	{
		observable = false;
		emptyCount = null;
		if (!DeepDungeonUi.IsAddonOpen("DeepDungeonSaveData"))
		{
			return new
			{
				observable = false,
				reason = "DeepDungeonSaveData is not open.",
				slot1Empty = (bool?)null,
				slot2Empty = (bool?)null,
				emptyCount = (int?)null,
				hasEmptySlot = (bool?)null
			};
		}
		if (!DeepDungeonUi.TryGetEmptySlotsFromDeepDungeonSaveData(out var slot1Empty, out var slot2Empty, log: false))
		{
			return new
			{
				observable = false,
				reason = "DeepDungeonSaveData is open but slot state could not be read.",
				slot1Empty = (bool?)null,
				slot2Empty = (bool?)null,
				emptyCount = (int?)null,
				hasEmptySlot = (bool?)null
			};
		}
		observable = true;
		emptyCount = (slot1Empty ? 1 : 0) + (slot2Empty ? 1 : 0);
		return new
		{
			observable = true,
			reason = string.Empty,
			slot1Empty = (bool?)slot1Empty,
			slot2Empty = (bool?)slot2Empty,
			emptyCount = emptyCount,
			hasEmptySlot = (emptyCount > 0)
		};
	}

	private static bool ApplyLeaveModeOverride(RunHost host, string? leaveModeOverride, out string? error, out string appliedLeaveMode)
	{
		error = null;
		IRunOptionsProvider runOptionsProvider = host.RunOptionsProvider;
		LeaveMode value = runOptionsProvider?.Current.LeaveMode ?? LeaveMode.AfterFinishDungeon;
		appliedLeaveMode = $"default:{value}";
		if (string.IsNullOrWhiteSpace(leaveModeOverride) || string.Equals(leaveModeOverride, "default", StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}
		LeaveMode requestedMode;
		if (string.Equals(leaveModeOverride, "finish", StringComparison.OrdinalIgnoreCase) || string.Equals(leaveModeOverride, "afterFinishDungeon", StringComparison.OrdinalIgnoreCase))
		{
			requestedMode = LeaveMode.AfterFinishDungeon;
		}
		else if (string.Equals(leaveModeOverride, "hoard", StringComparison.OrdinalIgnoreCase) || string.Equals(leaveModeOverride, "afterHoard", StringComparison.OrdinalIgnoreCase))
		{
			requestedMode = LeaveMode.AfterHoard;
		}
		else if (string.Equals(leaveModeOverride, "immediate", StringComparison.OrdinalIgnoreCase))
		{
			requestedMode = LeaveMode.Immediate;
		}
		else if (string.Equals(leaveModeOverride, "boss", StringComparison.OrdinalIgnoreCase) || string.Equals(leaveModeOverride, "onBossFloorEntry", StringComparison.OrdinalIgnoreCase))
		{
			requestedMode = LeaveMode.OnBossFloorEntry;
		}
		else
		{
			if (!string.Equals(leaveModeOverride, "minutes", StringComparison.OrdinalIgnoreCase) && !string.Equals(leaveModeOverride, "afterNMinutes", StringComparison.OrdinalIgnoreCase))
			{
				error = "Unsupported leaveMode. Use default, finish, hoard, immediate, boss, or minutes.";
				return false;
			}
			requestedMode = LeaveMode.AfterNMinutes;
		}
		if (runOptionsProvider == null)
		{
			error = "Deep Dungeon run options are unavailable.";
			return false;
		}
		runOptionsProvider.Update((RunOptions options) =>
		{
			options.LeaveMode = requestedMode;
		});
		appliedLeaveMode = requestedMode.ToString();
		return true;
	}

	private static string GetRotationProviderLabel(FsdRotationProvider provider)
	{
		int num = Array.IndexOf(RotationProviderOptions, provider);
		if (num < 0)
		{
			return L10n.Text("自订", "Custom");
		}
		return RotationProviderLabels[num];
	}

	internal static string? GetBuiltInRotationCommand(FsdRotationProvider provider, bool enabled)
	{
		return provider switch
		{
			FsdRotationProvider.WrathCombo => enabled ? "/wrath auto on" : "/wrath auto off", 
			FsdRotationProvider.InsertNameHere3 => enabled ? "/inh3 on" : "/inh3 off", 
			FsdRotationProvider.AEAssist4 => enabled ? "/ae start" : "/ae stop", 
			_ => null
		};
	}

	private static bool ProcessBuiltInRotationCommand(FsdRotationProvider provider, bool enabled)
	{
		string? command = GetBuiltInRotationCommand(provider, enabled);
		return command != null && Service.CommandManager.ProcessCommand(command);
	}

	internal static bool MatchesRotationProvider(FsdRotationProvider provider, string internalName)
	{
		return provider switch
		{
			FsdRotationProvider.RotationSolverReborn => Matches(internalName, "RotationSolver") || Matches(internalName, "RotationSolverReborn"), 
			FsdRotationProvider.WrathCombo => Matches(internalName, "WrathCombo"), 
			FsdRotationProvider.PromeRotation => Matches(internalName, "PromeRotation"), 
			FsdRotationProvider.InsertNameHere3 => Matches(internalName, "InsertNameHere3"), 
			FsdRotationProvider.AEAssist4 => Matches(internalName, "AEAssist4"), 
			_ => false
		};
	}

	private static bool Matches(string value, string expected)
	{
		return string.Equals(value, expected, StringComparison.OrdinalIgnoreCase);
	}

	internal FsdEngine(FsdSettings configuration, IEncounterSource encounterSource, FsdExecutionLease executionLease, string hostIdentity, string hostVersion, string pluginConfigDirectory, DetailedMapHostOptions detailedMapHostOptions, IFloorEvidenceObserver? floorEvidenceObserver, IRunTelemetryObserver? runTelemetryObserver, FsdStartAuthorizationCallback? tryAuthorizeFsdStart = null, Func<string?>? fsdStartDenialNoticeProvider = null, Func<IBossMovementStrategy>? spinBossMovementFactory = null, Action<DeepDungeonStateSnapshot>? stateObserver = null, System.Action? beginTemporaryZeroOffset = null, System.Action? endTemporaryZeroOffset = null, string hostReleaseDate = null, FsdNotificationSettings notificationSettings = null, System.Action saveNotificationSettings = null)
	{
		_encounters = encounterSource;
		_configuration = configuration;
		L10n.Load(_configuration);
		GuideTheme.StartSession(_configuration, System.Random.Shared);
		_beginTemporaryZeroOffset = beginTemporaryZeroOffset;
		_endTemporaryZeroOffset = endTemporaryZeroOffset;
		_reportConfigDirectory = pluginConfigDirectory;
		_history = new HarvestHistory(pluginConfigDirectory);
		_history.Load();
		_checkpointPath = Path.Combine(pluginConfigDirectory, "FsdProgressionPause.json");
		LoadProgressionCheckpoint();
		FloorMapSource.Live?.Initialize(pluginConfigDirectory);
		FloorMapSource.Select(_configuration.UseBuiltInFloorMaps);
		_rotationControl = new FsdRotationController(ReadRotationState, SetRotationEnabled, RecordRotationControl);
		_executionLease = executionLease;
		_hostIdentity = hostIdentity;
		_hostVersion = hostVersion;
        TwTrace.Initialize(pluginConfigDirectory,hostVersion);
		_hostReleaseDate = ResolveHostReleaseDate(hostReleaseDate);
		InitializeNotifications(notificationSettings, saveNotificationSettings);
		_detailedMapHostOptions = detailedMapHostOptions;
		_detailedMapCatalogManager = new DetailedMapCatalogManager(pluginConfigDirectory, detailedMapHostOptions);
		_floorEvidenceObserver = floorEvidenceObserver;
		_runTelemetryObserver = runTelemetryObserver;
		_tryAuthorizeFsdStart = tryAuthorizeFsdStart;
		_fsdStartDenialNoticeProvider = fsdStartDenialNoticeProvider;
		_spinBossMovementFactory = spinBossMovementFactory;
		_stateObserver = stateObserver;
		_logMessageSource = new NativeDeepDungeonLogMessageSource(Service.GameInteropProvider);
		_instantTeleport = new InstantTeleportController(_configuration, _logMessageSource);
		ChatEvents.Message += ObserveTrap;
	}

	private void EnsureGeneralAssists()
	{
		if (_dutyState == null)
		{
			_dutyState = new DutyState();
			_recoveryPotion = new RecoveryPotionHelper(_configuration);
			_genericRecoveryPotion = new GenericRecoveryPotionHelper(_configuration);
			_scopeService ??= new DeepDungeonScopeService();
			_autoSprint = new AutoSprintController(_configuration, _encounters as DeepDungeon.Fsd.Dalamud.Encounter.EncounterMechanicHost, _scopeService);
			_antiKnockback = new AntiKnockbackController(_configuration, _scopeService);
			_movementSpeed = new MovementSpeedController(_configuration, _scopeService);
			_forceMovement = new ForceMovementController(
				_configuration,
				_scopeService,
                // On API 13 the native permission callback must not build local
                // hazards or query module readiness just to read HoldMovement.
                () => TwTrace.Enabled && _encounters is Encounter.EncounterMechanicHost host
                    ? host.GetEncounterSnapshot() : _encounters.Read(0uL).Encounter,
				fsdInteractionProvider: () => _ddHost?.FloorController?.ForceMovementInteractionProtected == true,
				recoveryDispatchedProvider: () => _recoveryDispatchedThisFrame);
		}
	}

	public void Initialize()
	{
		EnsureGeneralAssists();
		ClientStateEventCompat.SubscribeTerritoryChanged(Service.ClientState, OnTerritoryChanged);
		try
		{
			_fsfScenarioIndex = GetEffectiveScenarioIndex();
			_fsfLoopInfinite = _configuration.NecromancerFsdLoopInfinite;
			_fsfLoopCount = Math.Max(1, _configuration.NecromancerFsdLoopCount);
		}
		catch
		{
			_fsfScenarioIndex = 1;
			_fsfLoopInfinite = false;
			_fsfLoopCount = 1;
		}
		CheckDeepDungeonState();
		RefreshDeepDungeonStateSnapshot();
	}

	private int GetEffectiveScenarioIndex()
	{
        // Do not migrate or overwrite a user's selection while game data is unavailable.
        if (_configuration.Farming.DungeonId == 4 && !PilgrimsTraverseAvailability.IsAvailable) return 1;
        int necromancerFsdScenarioIndex = _configuration.NecromancerFsdScenarioIndex;
		if ((necromancerFsdScenarioIndex == 4 || necromancerFsdScenarioIndex == 5) && _configuration.Farming.Mode != FarmingMode.SpeedLeveling && _configuration.Farming.Mode != FarmingMode.Hoard && _configuration.Farming.Mode != FarmingMode.HoardDiscovery && _configuration.Farming.Mode != FarmingMode.Aetherpool)
		{
			_configuration.Farming.DungeonId = ((_configuration.NecromancerFsdScenarioIndex == 4) ? 1u : 2u);
			_configuration.Farming.Mode = FarmingMode.DeepProgression;
			_configuration.NecromancerFsdScenarioIndex = 1;
			_configuration.Save();
		}
		uint dungeonId = _configuration.Farming.DungeonId;
		if (dungeonId != 1 && dungeonId != 2 && dungeonId != 3 && dungeonId != 4)
		{
			_configuration.Farming.DungeonId = PilgrimsTraverseAvailability.IsAvailable ? 4u : 1u;
		}
		if (EurekaOrthosPolicy.IsEurekaOrthos(_configuration.Farming.DungeonId))
		{
			return 1;
		}
		if (_configuration.Farming.DungeonId != 4)
		{
			return 1;
		}
		return Math.Clamp(_configuration.NecromancerFsdScenarioIndex, 0, 2);
	}

	private void OnTerritoryChanged(uint territoryId)
	{
		VNav.Reset();
		FloorMap.Reset();
		try
		{
			CheckDeepDungeonState();
		}
		catch (Exception value)
		{
			Service.Log.Error($"[FsdEngine] Error in OnTerritoryChanged: {value}");
		}
	}

	private void OnTerritoryChangedApi13(ushort territoryId) => OnTerritoryChanged(territoryId);

	private void CheckDeepDungeonState()
	{
		try
		{
			bool currentInDeepDungeon = _currentInDeepDungeon;
			_currentInDeepDungeon = DeepDungeonHelper.IsInDeepDungeon();
			if (_currentInDeepDungeon && !currentInDeepDungeon)
			{
				EnterDeepDungeon();
			}
			else if (!_currentInDeepDungeon & currentInDeepDungeon)
			{
				ExitDeepDungeon();
			}
			RefreshDeepDungeonStateSnapshot();
		}
		catch (Exception value)
		{
			Service.Log.Error($"[FsdEngine] Error checking deep dungeon state: {value}");
		}
	}

	private void EnterDeepDungeon()
	{
		try
		{
			if (_dutyState == null)
			{
				EnsureGeneralAssists();
			}
			if (_ddHost == null)
			{
				DutyState dutyState = _dutyState ?? throw new InvalidOperationException("Shared deep-dungeon state was not initialized.");
				_ddHost = new RunHost(_configuration, _encounters, dutyState, _logMessageSource, _floorEvidenceObserver, _runTelemetryObserver, _spinBossMovementFactory, _beginTemporaryZeroOffset, _endTemporaryZeroOffset, _hostVersion, OnRunStopEvent);
				_ddHost.FloorController.SummitReached = OnSummitReached;
				_ddHost.ActivityNotice = NotifyDutyActivity;
				Service.Log.Info("[FsdEngine] Run host created.");
			}
			TryInvokePalantirFetch();
		}
		catch (Exception value)
		{
			Service.Log.Error($"[FsdEngine] Error entering deep dungeon: {value}");
		}
	}

	private void ExitDeepDungeon()
	{
		try
		{
			_scopeService?.Invalidate("exit-deep-dungeon");
			ClearPendingPassageFollowup();
			ResetRoomPresentation();
			RunHost? ddHost = _ddHost;
			if (ddHost == null || !ddHost.FsdActive)
			{
				_lastRunCompleted = ddHost?.LastRunCompleted ?? _lastRunCompleted;
				try
				{
					_ddHost?.Dispose();
				}
				catch
				{
				}
				_ddHost = null;
				Service.Log.Info("[FsdEngine] Exited deep dungeon - host disposed");
			}
			else
			{
				Service.Log.Info("[FsdEngine] Exited deep dungeon (host kept alive for DDH multi-loop)");
			}
			_dutyState?.MarkOutsideDuty();
			RefreshDeepDungeonStateSnapshot();
		}
		catch (Exception value)
		{
			Service.Log.Error($"[FsdEngine] Error exiting deep dungeon: {value}");
		}
	}

	internal void SuspendBossMovement()
	{
		_manualBoss.Stop();
		_ddHost?.FloorController.SuspendBossMovement();
	}

	public void Update(IFramework framework)
	{
        _lobbyAssistant.Update(_configuration);
		_backgroundRendering.Update(_configuration.PauseBackgroundRendering);
		UpdateLocalNotice();
		VNav.Tick();
		_instantTeleport?.Update();
		long frameStartTicks = System.Diagnostics.Stopwatch.GetTimestamp();
		_ddHost?.FloorController.BeginFrameworkUpdate();
		_fsfScenarioIndex = GetEffectiveScenarioIndex();
		string selectedDetailedMapScenarioKey = GetSelectedDetailedMapScenarioKey();
		_detailedMapCatalogManager.Update(_configuration.UseDetailedMap && _detailedMapHostOptions.HasOnlineCatalogService, selectedDetailedMapScenarioKey, _ddHost?.FsdActive ?? false);
		bool flag = true;
		bool recoveryDispatched = false;
		long recoveryNow = Environment.TickCount64;
		if (_currentInDeepDungeon && _dutyState != null)
		{
			flag = _dutyState.Update(framework);
            if (flag && !ObserveOnly)
			{
				if (_genericGuard.Uncertain(recoveryNow) || _dedicatedGuard.Uncertain(recoveryNow))
					recoveryDispatched = true;
				else if (_dedicatedGuard.Poll(_recoveryPotion, in _currentDeepDungeonState, recoveryNow))
				{
					recoveryDispatched = true;
					_genericRecoveryPotion?.DeferAttempt(DateTime.UtcNow.AddSeconds(1.0));
				}
				else recoveryDispatched = _genericGuard.Poll(_genericRecoveryPotion, in _currentDeepDungeonState, recoveryNow);
			}
		}
		else
		{
			_dutyState?.MarkOutsideDuty();
		}
		_recoveryDispatchedThisFrame = recoveryDispatched;
		RefreshDeepDungeonStateSnapshot();
		TwRuntimeProbe.ObserveFrame(_currentInDeepDungeon, (ushort)Service.ClientState.TerritoryType);
        TwTrace.ObserveDuty(_dutyState?.DungeonId ?? 0,_dutyState?.Floor ?? 0,_currentInDeepDungeon,
            _dutyState?.IsTransitioning == true,_dutyState?.StateReadFailed == true,(int)(_ddHost?.Context?.FarmingPlan?.Mode ?? _configuration.Farming.Mode));
		_scopeService?.Update(in _currentDeepDungeonState);
		_scopeService?.RefreshHeightPermission(in _currentDeepDungeonState);
        // Keep fresh duty observations and the original host. No exploration,
        // combat, item use, camera, sprint, re-entry or cleanup while held.
        if (ObserveOnly)
        {
            if (_encounters is Encounter.EncounterMechanicHost pausedMechanics)
                pausedMechanics.BossWindows.CheckStationaryLanding=false;
            if (_configuration.PilgrimKnockbackGuard) _configuration.SelectMovementScope(
                _currentDeepDungeonState.IsValid?_currentDeepDungeonState.DungeonId:0,false);
            _stateObserver?.Invoke(_currentDeepDungeonState);
            if (ManualInterventionActive) PollManual();
            else _ddHost?.Update(framework);
            UpdateNotificationDeathEdge();
            PublishActivitySnapshot();
            SampleFloorPanel();
            UpdateDesktop();
            UpdateRemoteReports();
            UpdateNotificationCountdown();
            return;
        }
		int currentOffsetFloor = _ddHost?.Context?.Duty.Floor ?? 0;
		if (Service.LocalPlayer is not { IsDead: false } || !HeightOffsetAllowed || currentOffsetFloor != _lastOffsetSyncFloor)
		{
			Utilities.DirectMovementController.StopOffsetSyncPulse();
			FixedPartyOffsetBridge.ForceRelease(FixedPartyOffsetBridge.CombatRaiseLease);
			FixedPartyOffsetBridge.ForceRelease(FixedPartyOffsetBridge.ChestRaiseLease);
		}
		_lastOffsetSyncFloor = currentOffsetFloor;
		if (HeightOffsetAllowed) Utilities.DirectMovementController.TickOffsetSyncPulse(
			Service.LocalPlayer?.Position ?? Vector3.Zero,
			Service.Condition[global::Dalamud.Game.ClientState.Conditions.ConditionFlag.Casting] || (Service.LocalPlayer?.IsCasting ?? false),
			Movement.UserMovementInput.IsActive,
			moveHelper.VNav.Path.IsRunning(),
			Service.LocalPlayer?.IsDead ?? true,
			DateTime.UtcNow);
        _configuration.SelectMovementScope(_currentDeepDungeonState.IsValid ? _currentDeepDungeonState.DungeonId : 0,
            BossKiteSpeedPauseBridge.OrthosGuard(in _currentDeepDungeonState, Service.Condition[ConditionFlag.InCombat],
            Service.LocalPlayer is { IsDead: false }),
            BossKiteSpeedPauseBridge.PilgrimGuard(in _currentDeepDungeonState, Service.Condition[ConditionFlag.InCombat],
            Service.LocalPlayer is { IsDead: false }));
        bool orbitCombat = BossKiteSpeedPauseBridge.SuppressOrbitSpeed(in _currentDeepDungeonState,
            Service.Condition[ConditionFlag.InCombat], _ddHost is { FsdActive: true } &&
            _ddHost.FloorController.UsesOrbitOn(_currentDeepDungeonState.DungeonId, _currentDeepDungeonState.Floor));
		try
		{
			_antiKnockback?.Update(in _currentDeepDungeonState);
		}
		catch (Exception ex)
		{
			_antiKnockback?.ReportException(ex, "update");
		}
        if (_encounters is Encounter.EncounterMechanicHost activeMechanics)
            activeMechanics.BossWindows.CheckStationaryLanding=_configuration.PilgrimKnockbackGuard &&
                _antiKnockback is { IsReady:true, IsOperationalOwner:true, IsScopeAllowed:true, IsUnavailable:false };
        bool suppressSpeed = orbitCombat;
		try
		{
            ApplyBossRoomSpeedPolicy(ref suppressSpeed);
            _movementSpeed?.Update(in _currentDeepDungeonState, suppressSpeed);
		}
		catch (Exception ex)
		{
			_movementSpeed?.ReportException(ex, "update");
		}
		try
		{
			_forceMovement?.Update(in _currentDeepDungeonState);
		}
		catch (Exception ex)
		{
			_forceMovement?.ReportException(ex, "update");
		}
        ObserveRoomMovement(orbitCombat,suppressSpeed);
		if (flag && _currentInDeepDungeon)
		{
			DutyState? dutyState = _dutyState;
			if (dutyState != null && !dutyState.IsTransitioning)
			{
				FloorMapSource.ActiveLive?.Observe();
			}
		}
		_stateObserver?.Invoke(_currentDeepDungeonState);
		UpdateCompanionControls();
		UpdateNotificationDeathEdge();
		CheckPotionStock();
		_fixedPartyDuty.Update(_ddHost?.Context);
        CheckRescueTimeout();
        if (ManualInterventionActive) return;
		long hostStartTicks = System.Diagnostics.Stopwatch.GetTimestamp();
		_ddHost?.Update(framework);
		_lastHostUpdateTicks = System.Diagnostics.Stopwatch.GetTimestamp() - hostStartTicks;
		var focus = _ddHost?.FsdActive == true && _ddHost.Context is { } cameraContext
            ? cameraContext.EntryView.Current(cameraContext) : null;
        _camera.Update(_ddHost?.FsdActive ?? false, focus ?? _ddHost?.FloorController.CameraChestPosition,
            DateTime.UtcNow, _ddHost?.FloorController.BossRequestsNorthCamera ?? false);
		UpdateCompanionControls(afterHost:true);
		if (_detailedMapCatalogManager.ActiveRunSnapshot != null)
		{
			RunHost? ddHost = _ddHost;
			if (ddHost == null || !ddHost.FsdActive)
			{
				_detailedMapCatalogManager.ReleaseRunSnapshot();
			}
		}
		if (_executionLease.IsHeld)
		{
			RunHost? ddHost2 = _ddHost;
			if (!ManualEncounterActive && (ddHost2 == null || !ddHost2.FsdActive))
			{
				_executionLease.Release();
			}
		}
		UpdateBridgeLeaveDuty(framework);
		UpdateBridgeDeleteSaveSlot(framework);
		bool bridgeBusy = _bridgeLeaveDutyFlow != null || _bridgeDeleteSaveFlow != null;
		var sprintFloor = _ddHost?.SprintPriority(DateTime.UtcNow) ?? default;
		bool leaveActive = _ddHost?.IsLeavingDuty == true;
		bool foodRequested = false;
		long foodSequence = _food.DispatchSequence;
		try
		{
			if (_currentInDeepDungeon && _configuration.AutoUseFood)
			{
				string before = _food.Status;
				// A selected chest can be many rooms away. Protect only an actual interaction,
				// an in-flight dungeon item, a potion or a duty transition, not the whole route.
				string delay = AutoFoodHelper.DelayReason(
					!flag || bridgeBusy || _ddHost?.IsLeavingDuty == true,
					recoveryDispatched, _ddHost?.FloorController.ForceMovementInteractionProtected == true);
				bool requested = _food.Update(_configuration, in _currentDeepDungeonState, delay);
				foodRequested = requested;
				if (requested || before != _food.Status)
				{
					_ddHost?.FloorController.RecordReplayEvent("auto-food", new
					{
						floor = _currentDeepDungeonState.Floor, itemId = _configuration.FoodItemId,
						hq = _configuration.FoodIsHq, requested, status = _food.Status
					});
				}
			}
		}
		catch (Exception ex)
		{
			Service.Log.Error(ex, "[DDH] 自动进食检查失败");
		}
		bool potionUnknown = _dedicatedGuard.Uncertain(recoveryNow) || _genericGuard.Uncertain(recoveryNow);
		var sprintOps = new SprintOperations(sprintFloor, recoveryDispatched && !potionUnknown, potionUnknown,
			_dedicatedGuard.Error, _genericGuard.Error, foodRequested || _food.DispatchSequence != foodSequence,
			leaveActive, bridgeBusy, orbitCombat, !flag);
		bool priorityOperationActive = sprintOps.Priority;
		try
		{
			_autoSprint?.Update(in _currentDeepDungeonState, priorityOperationActive, orbitCombat);
		}
		catch (Exception ex)
		{
			_autoSprint?.ReportException(ex, "update");
		}
		try
		{
			_autoSprint?.ReportFrame(_ddHost?.Context, in _currentDeepDungeonState, in sprintOps);
		}
		catch (Exception ex)
		{
			_autoSprint?.ReportException(ex, "sprint-diagnostic");
		}
        ObserveAssistFrame(priorityOperationActive);
		NavDebug.Tick();
		PublishActivitySnapshot();
		SampleFloorPanel();
		UpdateDesktop();
		UpdateRemoteReports();
		UpdateNotificationCountdown();
		if (!flag || !_currentInDeepDungeon)
		{
			ReportSlowFrame(frameStartTicks);
			return;
		}
		try
		{
			ProcessPendingPassageFollowup();
		}
		catch (Exception value)
		{
			Service.Log.Error($"[FsdEngine] Error in Update: {value}");
		}
		ReportSlowFrame(frameStartTicks);
	}

	private void ReportSlowFrame(long frameStartTicks)
	{
		long elapsedTicks = System.Diagnostics.Stopwatch.GetTimestamp() - frameStartTicks;
		double elapsedMs = elapsedTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
		if (elapsedMs <= 50.0 || frameStartTicks - _lastSlowFrameLogTicks < System.Diagnostics.Stopwatch.Frequency * 2)
		{
			return;
		}
		_lastSlowFrameLogTicks = frameStartTicks;
		double hostMs = _lastHostUpdateTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
		Service.Log.Warning($"[FsdEngine] slow-frame totalMs={elapsedMs:F1} hostUpdateMs={hostMs:F1} inDungeon={_currentInDeepDungeon} fixedParty={_ddHost?.Context?.FarmingPlan?.FixedParty.Enabled ?? false}");
		_ddHost?.FloorController.RecordReplayEvent("slow-frame", new
		{
			totalMs = elapsedMs,
			hostUpdateMs = hostMs,
			inDungeon = _currentInDeepDungeon,
			fixedParty = _ddHost?.Context?.FarmingPlan?.FixedParty.Enabled ?? false
		});
	}

	private void RefreshDeepDungeonStateSnapshot()
	{
		DutyState dutyState = _dutyState;
		DeepDungeonStateSnapshot other = ((!_currentInDeepDungeon) ? new DeepDungeonStateSnapshot(IsValid: true, IsInDeepDungeonTerritory: false, IsInDuty: false, 0u, 0, DeepDungeonFloorKind.Unknown, IsTransitioning: false, _currentDeepDungeonState.Revision) : new DeepDungeonStateSnapshot(dutyState != null && !dutyState.StateReadFailed, IsInDeepDungeonTerritory: true, dutyState?.IsInDuty ?? false, dutyState?.DungeonId ?? 0, dutyState?.Floor ?? 0, dutyState?.CurrentFloorKind ?? DeepDungeonFloorKind.Unknown, (dutyState != null && dutyState.IsTransitioning) || dutyState == null || !dutyState.IsInDuty, _currentDeepDungeonState.Revision));
		if (!_currentDeepDungeonState.SemanticallyEquals(in other))
		{
			_currentDeepDungeonState = other with
			{
				Revision = checked(_currentDeepDungeonState.Revision + 1)
			};
		}
	}

	private void UpdateBridgeDeleteSaveSlot(IFramework framework)
	{
		if (_bridgeDeleteSaveFlow == null || _bridgeDeleteSaveContext == null)
		{
			return;
		}
		if (DateTime.Now > _bridgeDeleteSaveTimeoutAt)
		{
			_bridgeDeleteSaveStatus = "PT save delete timed out; move to the PT entry NPC and retry if needed.";
			_bridgeDeleteSaveStatusIsError = true;
			StopBridgeDeleteSaveSlotSession();
			return;
		}
		try
		{
			if (_bridgeDeleteSaveFlow.Update(framework))
			{
				_bridgeDeleteSaveStatus = _bridgeDeleteSaveContext.StatusLine;
				_bridgeDeleteSaveStatusIsError = _bridgeDeleteSaveContext.StatusIsError;
				StopBridgeDeleteSaveSlotSession();
			}
			else
			{
				_bridgeDeleteSaveStatus = _bridgeDeleteSaveContext.StatusLine;
				_bridgeDeleteSaveStatusIsError = _bridgeDeleteSaveContext.StatusIsError;
			}
		}
		catch (Exception ex)
		{
			_bridgeDeleteSaveStatus = "PT save delete error: " + ex.Message;
			_bridgeDeleteSaveStatusIsError = true;
			Service.Log.Error($"[FsdEngine] PT save delete bridge session error: {ex}");
			StopBridgeDeleteSaveSlotSession();
		}
	}

	private void StopBridgeDeleteSaveSlotSession()
	{
		try
		{
			_bridgeDeleteSaveContext?.Dispose();
		}
		catch
		{
		}
		_bridgeDeleteSaveContext = null;
		_bridgeDeleteSaveFlow = null;
		_bridgeDeleteSaveTimeoutAt = DateTime.MinValue;
		_bridgeDeleteSaveSlotIndex = -1;
	}

	private void UpdateBridgeLeaveDuty(IFramework framework)
	{
		if (_bridgeLeaveDutyContext == null)
		{
			return;
		}
		if (DateTime.Now > _bridgeLeaveDutyTimeoutAt)
		{
			_bridgeLeaveDutyStatus = "Leave duty timed out; inspect current duty/rest-room UI before retrying.";
			_bridgeLeaveDutyStatusIsError = true;
			StopBridgeLeaveDutySession();
			return;
		}
		try
		{
			if (_bridgeLeaveDutyContext.Duty.IsInDuty)
			{
				if (_bridgeLeaveDutyFlow == null)
				{
					_bridgeLeaveDutyStatus = "Leave duty flow is unavailable.";
					_bridgeLeaveDutyStatusIsError = true;
					StopBridgeLeaveDutySession();
					return;
				}
				if (!_bridgeLeaveDutyFlow.Update(framework))
				{
					_bridgeLeaveDutyStatus = _bridgeLeaveDutyContext.StatusLine;
					_bridgeLeaveDutyStatusIsError = _bridgeLeaveDutyContext.StatusIsError;
					return;
				}
				_bridgeLeaveDutyStatus = "Leave: duty exited; handling PT rest exit.";
				_bridgeLeaveDutyStatusIsError = false;
			}
			if (_bridgeLeaveDutyRestExitFlow == null)
			{
				uint entranceNpcBaseId = (DungeonCatalog.TryGetByDungeonId(_dutyState?.DungeonId ?? 0, out DungeonData dungeon) ? dungeon.NpcDataId : 0u);
				_bridgeLeaveDutyRestExitFlow = new DungeonExitController(returnToEntrance: true, entranceNpcBaseId);
			}
			if (!_bridgeLeaveDutyRestExitFlow.IsPrepared)
			{
				_bridgeLeaveDutyRestExitFlow.Prepare(_bridgeLeaveDutyContext);
			}
			if (_bridgeLeaveDutyRestExitFlow.Update() != ExitOutcome.Completed)
			{
				_bridgeLeaveDutyStatus = _bridgeLeaveDutyContext.StatusLine;
				_bridgeLeaveDutyStatusIsError = _bridgeLeaveDutyContext.StatusIsError;
			}
			else if (_currentInDeepDungeon)
			{
				_bridgeLeaveDutyStatus = "Leave: PT rest exit flow complete; waiting for territory exit.";
				_bridgeLeaveDutyStatusIsError = false;
			}
			else
			{
				_bridgeLeaveDutyStatus = "Leave: duty and PT rest exit completed.";
				_bridgeLeaveDutyStatusIsError = false;
				StopBridgeLeaveDutySession();
			}
		}
		catch (Exception ex)
		{
			_bridgeLeaveDutyStatus = "Leave duty error: " + ex.Message;
			_bridgeLeaveDutyStatusIsError = true;
			Service.Log.Error($"[FsdEngine] Leave duty bridge session error: {ex}");
			StopBridgeLeaveDutySession();
		}
	}

	private void StopBridgeLeaveDutySession()
	{
		try
		{
			_bridgeLeaveDutyRestExitFlow?.Dispose();
		}
		catch
		{
		}
		try
		{
			_bridgeLeaveDutyContext?.Dispose();
		}
		catch
		{
		}
		_bridgeLeaveDutyContext = null;
		_bridgeLeaveDutyFlow = null;
		_bridgeLeaveDutyRestExitFlow = null;
		_bridgeLeaveDutyTimeoutAt = DateTime.MinValue;
	}

	public void Dispose()
	{
        _lobbyAssistant.Dispose();
		_backgroundRendering.Dispose();
        _runFloorIndex.Dispose();
		_manualBoss.Stop();
		ChatEvents.Message -= ObserveTrap;
		VNav.Reset();
		Utilities.DirectMovementController.StopOffsetSyncPulse();
		FixedPartyOffsetBridge.ForceRelease(FixedPartyOffsetBridge.CombatRaiseLease);
		FixedPartyOffsetBridge.ForceRelease(FixedPartyOffsetBridge.ChestRaiseLease);
		try { SaveDesktopPosition(); }
		catch (Exception ex) { Service.Log.Warning(ex, "[DDH] 保存桌面位置失败"); }
		CloseDesktop();
		DisposeNotifications();
		FloorMapSource.Live?.Dispose();
		_rotationControl.Reset();
		ClientStateEventCompat.UnsubscribeTerritoryChanged(Service.ClientState, OnTerritoryChanged);
		ResetRoomPresentation();
		_detailedMapCatalogManager.ReleaseRunSnapshot();
		_detailedMapCatalogManager.Dispose();
		try
		{
		_ddHost?.Dispose();
		}
		catch
		{
		}
		_ddHost = null;
		_instantTeleport?.Dispose();
		_instantTeleport = null;
		try
		{
			_logMessageSource.Dispose();
		}
		catch
		{
		}
		StopBridgeLeaveDutySession();
		if (_bridgeDeleteSaveContext != null || _bridgeDeleteSaveFlow != null)
		{
			StopBridgeDeleteSaveSlotSession();
		}
		_dutyState = null;
		_recoveryPotion = null;
		_fixedPartyDuty.Dispose();
		_antiKnockback?.Dispose();
		_antiKnockback = null;
		_movementSpeed?.Dispose();
		_movementSpeed = null;
		_forceMovement?.Dispose();
		_forceMovement = null;
		_autoSprint?.Dispose();
		_autoSprint = null;
		_scopeService?.Dispose();
		_scopeService = null;
        TwTrace.Shutdown();
		if (_executionLease.IsHeld)
		{
			_executionLease.Release();
		}
	}

	private static bool DispatchCompanionCommand(string command)
	{
		string text = command.Trim();
		if (!text.StartsWith('/') || text.IndexOfAny(new char[3] { '\r', '\n', '\0' }) >= 0)
		{
			Service.Log.Warning("[FSD] Rejected invalid companion command.");
			return false;
		}
		try
		{
			if (Service.CommandManager.ProcessCommand(text))
			{
				return true;
			}
			OmenServiceBase<ChatManager>.Instance().SendMessage(text);
			return true;
		}
		catch (Exception value)
		{
			Service.Log.Error($"[FSD] Companion command failed: {value}");
			return false;
		}
	}

	private string? GetSelectedDetailedMapScenarioKey()
	{
		if (!IsFixedFloorsetHoard)
		{
			return null;
		}
		return DetailedMapCatalogManager.GetScenarioKey(_fsfScenarioIndex);
	}

	internal FsdControlResult StartDefault()
	{
		if (FsdStartCommandRouter.BareStartShouldResume(1, ProgressionPauseLocked))
		{
			return ResumeProgression();
		}
		return StartSelectedFarming(new FsdStartRequest());
	}

	public FsdControlResult StartEmergencyTakeover()
	{
		RequestStartupReport();
		if (ProgressionPauseLocked)
		{
			return new FsdControlResult(Ok: false, L10n.Text("当前存在登顶暂停记录，请先「继续探索」或「清除暂停状态」后再使用紧急接手。", "Resume or clear the paused climb before taking over."));
		}
		if (!TryEnsureInDutyState(out DutyState? dutyState))
		{
			return new FsdControlResult(Ok: false, L10n.Text("紧急接手模式需先手动进入深层迷宫副本内（任意普通层或 Boss 层）后再启动。", "Enter a regular or boss floor manually before taking over."));
		}
		if (TwTrace.Enabled && !PilgrimsTraverseAvailability.CanEnter(dutyState!.DungeonId))
            return new FsdControlResult(false,PtUnavailable);
        if (!EmergencyTakeoverPolicy.TryCreatePlan(
			dutyState!.DungeonId,
			dutyState.Floor,
			dutyState.IsInDuty,
			dutyState.IsTransitioning,
			dutyState.StateReadFailed,
			out FarmingPlan? plan,
			out string planError))
		{
			return new FsdControlResult(Ok: false, planError);
		}
		FarmingSession session = new FarmingSession(plan!, ownedSlot: -1);
		if (!TryStartOutsideDutyFsd(() => new FarmingScenario(session), targetLoops: 1, infinite: false, detailedMapScenarioKey: null, out string error))
		{
			return new FsdControlResult(Ok: false, error);
		}
		ClearStalePauseFeedback();
		_farmingError = null;
		Service.Log.Info($"[EmergencyTakeover] Started: dungeon={plan!.DungeonId}, floor={dutyState.Floor}, segment={plan.StartFloor}-{plan.StopAfterFloor}");
		return new FsdControlResult(Ok: true, string.Empty);
	}

	private bool TryEnsureInDutyState(out DutyState? dutyState)
	{
		dutyState = _dutyState;
		return _currentInDeepDungeon && dutyState != null && dutyState.IsInDuty;
	}

	public FsdControlResult StartSelectedFarming(FsdStartRequest request)
	{
		RequestStartupReport();
		FarmingSettings farming = _configuration.Farming;
		uint dungeonId = farming.DungeonId;
		if (dungeonId == 4 && !PilgrimsTraverseAvailability.IsAvailable) return new FsdControlResult(false, PtUnavailable);
		uint num = ((dungeonId == 1 || dungeonId == 2 || EurekaOrthosPolicy.IsEurekaOrthos(dungeonId)) ? farming.DungeonId : 4u);
		if (request.Scenario == FsdStartScenario.ControlledSurvey)
		{
			return new FsdControlResult(Ok: false, L10n.Text("妖宫受控采集已移除。", "Controlled collection in Pilgrim's Traverse has been removed."));
		}
		FarmingMode farmingMode = farming.Mode;
		FarmingPreferences preferences = farming.GetPreferences(_configuration, farmingMode);
		bool flag2 = farmingMode == FarmingMode.Aetherpool || farmingMode == FarmingMode.HoardDiscovery;
		var target=farming.Goal();
        int startFloor = target!=null ? HoardBand.Find(num,target.Item)?.FirstEntry ?? 0 :
            farmingMode == FarmingMode.SpeedLeveling
			? farming.NormalizeSpeedLevelingEntrance(num)
			: (flag2
				? 0
				: ((farmingMode == FarmingMode.DeepProgression)
					? (farming.IsRush(farmingMode) ? FarmingPlan.SummitEntry(num) : 1)
					: (num == 4u
						? (_fsfScenarioIndex switch
						{
							0 => 21, 
							1 => 31, 
							2 => 71, 
							_ => 21, 
						})
						: farming.NormalizeHoardEntrance(num))));
		FixedPartyOptions fixedParty = farming.PartyFor(farmingMode);
		FsdFarmingRequest request2 = new FsdFarmingRequest(farmingMode, flag2 ? SaveUse.Prepared : SaveUse.Create, startFloor, preferences.Cycles, preferences.Infinite, new FarmingTargets(FarmingSettings.WantsHoard(farmingMode,preferences.BandedEnabled==true,_configuration.SearchHoardWithIntuitionOnly), preferences.OpenGold, preferences.OpenSilver, preferences.OpenBronze), request, num)
		{
			FixedParty = fixedParty,
			SummitRush = farming.IsRush(farmingMode),
            Target = target
		};
		string error;
		return new FsdControlResult(TryStartFarming(request2, out error), error);
	}

	public bool TryStartFarming(FsdFarmingRequest request, out string error)
	{
		RequestStartupReport();
		var (farmingMode2, saveUse2, num4, num5, infinite, farmingTargets2, fsdStartRequest2, num6) = request;
		TwTrace.Emit("tw-duty-transition",new { step="request",mode=farmingMode2.ToString(),dungeon=num6,party=request.FixedParty.Enabled },"request",farmingMode2.ToString());
        TraceTwDetection($"start mode={farmingMode2} dungeon={num6} party={request.FixedParty.Enabled}", true);
		if (num6 == 4 && !PilgrimsTraverseAvailability.IsAvailable) { error = PtUnavailable; return false; }
        FixedPartyOptions fixedParty = request.FixedParty;
		if (fixedParty.Enabled && (farmingMode2 is not (FarmingMode.SpeedLeveling or FarmingMode.DeepProgression or FarmingMode.Hoard) || !Enum.IsDefined(fixedParty.Role)))
		{
			error = L10n.Text("固定队模式或职责不正确。", "Invalid party mode or role.");
			return false;
		}
		TeamRoster team = default;
		bool coordinated = fixedParty.Enabled && farmingMode2 != FarmingMode.SpeedLeveling;
		if (coordinated)
		{
			if (!TeamRoster.TryRead(farmingMode2, fixedParty.Role, out team, out error,
                allowUnloadedJobs:!_currentInDeepDungeon)) return false;
			if (fsdStartRequest2?.ResumeSlot != null || fsdStartRequest2?.DiagnosticStartFloor != null || saveUse2 != SaveUse.Create)
			{
				error = L10n.Text("组队模式请从副本外统一开始或使用暂停续跑。", "Start together outside the duty or resume a paused run.");
				return false;
			}
			farmingTargets2 = TeamPolicy.Targets(farmingMode2, fixedParty.Role);
		}
		if (farmingMode2 == FarmingMode.DeepProgression &&
            !TeamPolicy.AllowsClimbJob(num6,coordinated,Service.LocalPlayer?.ClassJob.RowId ?? 0))
        {
            error = coordinated ? TeamRoster.WrongJob :
                L10n.Text("死宫／天宫登顶仅支持机工士、吟游诗人、舞者。请切换职业后再启动。", "Palace and Heaven climbs require MCH, BRD or DNC. Switch jobs first.");
            return false;
        }
        bool Hoard, Gold;
        FarmingTargets farmingTargets3 = farmingTargets2;
		farmingTargets3.Deconstruct(out Hoard, out Gold, out var Silver, out var Bronze);
		bool flag2 = Hoard;
		bool flag3 = Gold;
		bool flag4 = Silver;
		bool flag5 = Bronze;
		(fsdStartRequest2 ?? new FsdStartRequest()).Deconstruct(out var StopAfterFloor, out var DiagnosticStartFloor, out var ResumeSlot, out Bronze, out var _);
		int? stopAfterFloor = StopAfterFloor;
		int? num7 = DiagnosticStartFloor;
		int? num8 = ResumeSlot;
		bool flag6 = Bronze;
		bool flag7 = fsdStartRequest2?.HoldAfterClear ?? false;
		int num9 = ((num6 == 1) ? 200 : (EurekaOrthosPolicy.IsEurekaOrthos(num6) ? EurekaOrthosPolicy.LastFloor : 100));
		int num10 = num9 - 9;
		Bronze = flag7 && num6 == 4 && farmingMode2 == FarmingMode.Hoard;
		if (Bronze)
		{
			switch (num7)
			{
			case 21:
			case 31:
			case 71:
				Silver = true;
				break;
			default:
				Silver = false;
				break;
			}
			Bronze = Silver;
		}
		bool flag8 = Bronze && !stopAfterFloor.HasValue;
		if (stopAfterFloor.HasValue && (farmingMode2 != FarmingMode.DeepProgression || stopAfterFloor.Value < 10 || stopAfterFloor.Value > num9 || stopAfterFloor.Value % 10 != 0))
		{
			error = (L10n.English ? $"Stop floors require climb mode and a multiple of 10 from 10 to {num9}." : L10n.Chinese($"停止层数只支援深层攻略模式，且必须为 10 至 {num9} 的十层边界。"));
			return false;
		}
		if (request.SummitRush && (num7.HasValue || num8.HasValue || stopAfterFloor.HasValue || flag6 || flag7))
		{
			error = L10n.Text("快速登顶从最高入口新建存档，不支持指定层段或存档。", "Summit Rush starts a new save at the highest entrance. Custom floors and saves are unavailable.");
			return false;
		}
		FarmingPlan plan;
        if (request.Target is { } goal)
        {
            if (farmingMode2!=FarmingMode.Hoard || saveUse2!=SaveUse.Create || request.SummitRush ||
                num7.HasValue || num8.HasValue || stopAfterFloor.HasValue || flag6 || flag7 ||
                !FarmingPlan.TryTarget(num6,goal,farmingTargets2,out plan))
            {
                error=L10n.Text("定向挖宝仅支持为所选地宫的宝藏新建空档。","Select a valid sack and start with a free slot.");
                return false;
            }
            plan=plan with {BandedEnabled=!coordinated || fixedParty.Role==FixedPartyRole.Leader};
            num4=plan.StartFloor;
            num5=plan.TargetCycles;
            infinite=plan.Infinite;
        }
        else if (!FarmingPlan.TryCreateForRun(farmingMode2, saveUse2, num4, num5, infinite, flag2, flag3, flag4, flag5, out plan, out error, num6, request.SummitRush))
		{
			return false;
		}
		bool invalidHoldOrResume = farmingMode2 == FarmingMode.SpeedLeveling
			? num8.HasValue
			: (farmingMode2 != FarmingMode.DeepProgression || ((!stopAfterFloor.HasValue && (!num7.HasValue || (num8.HasValue && !flag6))) || (num8.HasValue && (num8.Value < 0 || !num7.HasValue))));
		if (!flag8 && (flag6 || num8.HasValue) && invalidHoldOrResume)
		{
			error = L10n.Text("保留现场须指定深层测试起点或停止层；续用槽位须指定起点，并设定停止层或保留失败现场。", "Preserving a test requires a starting or stopping floor. Reusing a save requires a starting floor and a stopping floor or preservation on failure.");
			return false;
		}
		if (farmingMode2 != FarmingMode.SpeedLeveling)
		{
		switch (num6)
		{
		case 1u:
			switch (num7)
			{
			case 1:
			case 51:
				Silver = true;
				break;
			default:
				Silver = false;
				break;
			}
			Bronze = Silver;
			break;
		case 2u:
			switch (num7)
			{
			case 1:
			case 21:
				Silver = true;
				break;
			default:
				Silver = false;
				break;
			}
			Bronze = Silver;
			break;
		case 3u:
			switch (num7)
			{
			case 1:
			case 21:
				Silver = true;
				break;
			default:
				Silver = false;
				break;
			}
			Bronze = Silver;
			break;
		default:
			switch (num7)
			{
			case 1:
			case 21:
			case 31:
			case 51:
			case 71:
				Silver = true;
				break;
			default:
				Silver = false;
				break;
			}
			Bronze = Silver;
			break;
		}
		}
		bool flag9 = Bronze;
		if (!flag8 && num7.HasValue)
		{
			int valueOrDefault = num7.GetValueOrDefault();
			if (farmingMode2 == FarmingMode.DeepProgression)
			{
				bool num11;
				if (!num8.HasValue)
				{
					num11 = !flag9;
				}
				else
				{
					if (valueOrDefault < 1 || valueOrDefault > num10)
					{
						goto IL_0391;
					}
					num11 = valueOrDefault % 10 != 1;
				}
				if (!num11)
				{
					if (stopAfterFloor.HasValue)
					{
						int valueOrDefault2 = stopAfterFloor.GetValueOrDefault();
						if (valueOrDefault2 < valueOrDefault + 9)
						{
							goto IL_0391;
						}
					}
					goto IL_039a;
				}
			}
			else if (farmingMode2 == FarmingMode.SpeedLeveling && SpeedLevelingPolicy.AllowsStartFloorValidation(num6, valueOrDefault, num8.HasValue, stopAfterFloor))
			{
				goto IL_039a;
			}
			goto IL_0391;
		}
		goto IL_039a;
		IL_0391:
		error = L10n.Text("新建测试起点与地宫设定不符；指定续用槽位须为十层组起点，且停止层数如有指定须为组末或之后。", "Invalid test start. Reuse must start at a ten-floor set boundary and stop at or after the end of the set.");
		return false;
		IL_039a:
		plan = plan with
		{
            ClimbSeries=coordinated && farmingMode2==FarmingMode.DeepProgression && (infinite || num5>1),
			PalaceSilverConfigured = plan.AllowPalaceSilver && !coordinated,
			StopAfterFloor = stopAfterFloor,
			StartFloor = (num7 ?? plan.StartFloor),
			HoldOnFailure = flag6,
			HoldAfterClear = flag7,
			TeamRoster = team.Key ?? "",
			MemberIndex = team.Index,
			MemberCount = team.Count,
			FixedParty = fixedParty
		};
		DutyState dutyState = _dutyState;
		Bronze = dutyState?.IsInDuty ?? false;
		if (Bronze)
		{
			Silver = (!flag6 && !flag8) || !num8.HasValue;
			if (!Silver)
			{
				switch (num8)
				{
				default:
					Gold = true;
					break;
				case null:
				case 0:
				case 1:
					Gold = false;
					break;
				}
				Silver = Gold;
			}
			Bronze = Silver || dutyState.IsTransitioning || dutyState.DungeonId != num6 || dutyState.Floor < plan.StartFloor || dutyState.Floor >= plan.StartFloor + 10;
		}
		if (Bronze)
		{
			error = L10n.Text("原副本接续只支援保留现场的测试，须指定来源槽位与目前所在层段起点。", "In-duty resume requires a preserved test, source slot and current starting floor.");
			return false;
		}
        if (plan.ClimbSeries && !plan.ValidSeries())
        {
            error=L10n.Text("请核对组队登顶的循环计划、队伍与入口。","Check the party, repeat limit and climb entrance.");
            return false;
        }
		FarmingSession session = new FarmingSession(plan, num8 ?? (-1));
        if (_resumingTarget is { } held)
        {
            if (plan.Target==null || held.Plan.Target!=plan.Target || held.Plan.DungeonId!=plan.DungeonId ||
                held.Plan.TeamRoster!=plan.TeamRoster || held.Plan.FixedParty!=plan.FixedParty ||
                held.Owner!=CreatedSaveProof.Current() || held.ReachedSacks ||
                held.OwnedSlot>=0 && CreatedSaveProof.Get(held)==null)
            {
                error=L10n.Text("定向挖宝的角色、职业、队伍或原档凭据不符，已保留存档。","Target run identity, party or save differs. Save preserved.");
                return false;
            }
            session=held;
        }
		string detailedMapScenarioKey;
		if (plan.ShowsDetailedMap)
		{
			detailedMapScenarioKey = ((num4 == 21) ? DetailedMapScenarioCatalog.PilgrimsTraverse21To30.Key : ((num4 == 31) ? DetailedMapScenarioCatalog.PilgrimsTraverse31To40.Key : null));
		}
		else
		{
			detailedMapScenarioKey = null;
		}
		bool flag10 = TryStartOutsideDutyFsd(
			() => plan.Mode == FarmingMode.SpeedLeveling && plan.FixedParty.Enabled && plan.FixedParty.Role == FixedPartyRole.Member
				? (IScenario)new FixedPartyMemberScenario(session)
				: new FarmingScenario(session),
			num5, infinite, detailedMapScenarioKey, out error, completedLoops: _resumingHoardLoops);
		if (flag10)
		{
			ClearStalePauseFeedback();
			_farmingError = null;
			if (plan.Target!=null) return true; // Never persist the leader’s goal or replace fixed-set preferences.
			_configuration.Farming.DungeonId = num6;
			_configuration.Farming.Mode = farmingMode2;
			_configuration.Farming.SummitRush = request.SummitRush;
			if (farmingMode2 == FarmingMode.SpeedLeveling)
			{
				_configuration.Farming.SpeedLevelingStartFloor = plan.StartFloor;
			}
			else if (farmingMode2 == FarmingMode.Hoard)
			{
				_configuration.Farming.HoardStartFloor = plan.StartFloor;
			}
			if (farmingMode2 != FarmingMode.SpeedLeveling)
			{
				_fsfScenarioIndex = ((num6 != 4 || farmingMode2 != FarmingMode.Hoard) ? 1 : ((num4 == 21) ? 0 : ((num4 == 31) ? 1 : 2)));
				_configuration.NecromancerFsdScenarioIndex = _fsfScenarioIndex;
			}
			FarmingPreferences preferences = _configuration.Farming.GetPreferences(_configuration, farmingMode2);
			preferences.BandedEnabled = flag2;
			preferences.OpenGold = flag3;
			preferences.OpenSilver = flag4;
			preferences.OpenBronze = flag5;
			preferences.Cycles = num5;
			preferences.Infinite = infinite;
			_configuration.Save();
		}
		return flag10;
	}

	private bool TryStartOutsideDutyFsd(Func<IScenario> scenarioFactory, int targetLoops, bool infinite, string? detailedMapScenarioKey, out string error, bool resumePausedProgression = false, int completedLoops = 0)
	{
		_runLogExportNotice = null;
		_runLogExportFailed = false;
		if (!TryValidateStartupPreflight(out error))
		{
			Service.Log.Warning("[FsdEngine] Startup preflight rejected: " + error);
			return false;
		}
		if (_tryAuthorizeFsdStart != null && !_tryAuthorizeFsdStart(out var _))
		{
			error = L10n.Text("启动请求被宿主拒绝。", "Host rejected the request.");
			Service.Log.Warning("[FsdEngine] DDH start rejected: " + error);
			return false;
		}
		if (!TryAuthorizeOutsideDutyOperation(OutsideDutyOperation.StartOrEnter, out error, resumePausedProgression))
		{
			return false;
		}
		if (!TryValidateRotation(out error, forceRefresh: true))
		{
			return false;
		}
		EnsureGeneralAssists();
		if (_dutyState == null)
		{
			error = "Deep Dungeon duty state is unavailable.";
			Service.Log.Error("[FsdEngine] DDH start rejected: " + error);
			return false;
		}
		if (EntranceTravel.SelectionError(_configuration, _dutyState.IsInDuty || _currentInDeepDungeon) is { } travelError)
		{
			error = travelError;
			return false;
		}
		bool detailedMapEnabled = _configuration.UseDetailedMap && _detailedMapHostOptions.HasOnlineCatalogService;
		if (!_detailedMapCatalogManager.TryAcquireRunSnapshot(detailedMapEnabled, detailedMapScenarioKey, out DetailedMapRunSnapshot snapshot, out error))
		{
			Service.Log.Warning("[FsdEngine] DDH start rejected: " + error);
			return false;
		}
		try
		{
			_manualBoss.Stop();
			_executionLease.Acquire();
			if (_ddHost == null)
			{
				_ddHost = new RunHost(_configuration, _encounters, _dutyState, _logMessageSource, _floorEvidenceObserver, _runTelemetryObserver, _spinBossMovementFactory, _beginTemporaryZeroOffset, _endTemporaryZeroOffset, _hostVersion, OnRunStopEvent);
				_ddHost.FloorController.SummitReached = OnSummitReached;
				_ddHost.ActivityNotice = NotifyDutyActivity;
			}
			_activitySessionGeneration++;
			_remoteRun = new RemoteRun(completedLoops);
            DamageEvidence?.Reset();
            _notificationDeathEdge.Reset();
			_sentRaises = 0;
			_ddHost.OnHarvestEnded = FinishHarvest;
			_potionWatch.Reset();
			_summary = null;
			_ddHost.StartFsd(scenarioFactory, targetLoops, infinite, snapshot, completedLoops);
		}
		catch (Exception ex)
		{
			_detailedMapCatalogManager.ReleaseRunSnapshot();
			if (_executionLease.IsHeld)
			{
				_executionLease.Release();
			}
			error = L10n.Text("探索启动失败：", "Start failed: ") + ex.Message;
			Service.Log.Error("[FSD] Start rejected: " + error);
			return false;
		}
		if (_ddHost.FsdActive)
		{
			ClearStalePauseFeedback();
			_farmingError = null;
			_bridgeLeaveDutyStatusIsError = false;
			_bridgeDeleteSaveStatusIsError = false;
			_lastRunCompleted = false;
			UpdateCompanionControls();
			PublishActivitySnapshot();
		}
		if (_ddHost.FsdActive)
		{
			error = string.Empty;
			return true;
		}
		error = _farmingError ?? L10n.Text("探索未能启动。", "Could not start.");
		_detailedMapCatalogManager.ReleaseRunSnapshot();
		if (_executionLease.IsHeld)
		{
			_executionLease.Release();
		}
		Service.Log.Error("[FsdEngine] DDH start rejected: " + error);
		return false;
	}

	private bool TryAuthorizeOutsideDutyOperation(OutsideDutyOperation requestedOperation, out string error, bool resumePausedProgression = false)
	{
		if (ProgressionPauseLocked && !resumePausedProgression)
		{
			error = _checkpointIssue?.Message ?? L10n.Text("登顶任务已要求暂停，请由「继续」接回任务。", "Pause requested. Click Resume to continue.");
			return false;
		}
		OutsideDutyOperationDecision outsideDutyOperationDecision = GetOutsideDutyOperationDecision(requestedOperation);
		if (outsideDutyOperationDecision.Allowed)
		{
			error = string.Empty;
			return true;
		}
		error = BuildOutsideDutyOperationConflictError(requestedOperation, outsideDutyOperationDecision.Conflict);
		Service.Log.Warning("[FsdEngine] Outside-duty operation rejected: " + error);
		return false;
	}

	private OutsideDutyOperationDecision GetOutsideDutyOperationDecision(OutsideDutyOperation requestedOperation)
	{
		OutsideDutyOperationSnapshot snapshot = new OutsideDutyOperationSnapshot
		{
			StartOrEnterActive = (_ddHost?.AssistModeActive ?? false),
			LeaveDutyActive = (_bridgeLeaveDutyContext != null),
			DeleteSaveActive = (_bridgeDeleteSaveContext != null || _bridgeDeleteSaveFlow != null)
		};
		return OutsideDutyOperationConflictPlanner.Decide(in snapshot, requestedOperation);
	}

	private static string BuildOutsideDutyOperationConflictError(OutsideDutyOperation requestedOperation, OutsideDutyOperationConflict conflict)
	{
		string value = requestedOperation switch
		{
			OutsideDutyOperation.StartOrEnter => "start or enter Deep Dungeon", 
			OutsideDutyOperation.LeaveDuty => "leave Deep Dungeon", 
			OutsideDutyOperation.DeleteSave => "delete a Deep Dungeon save", 
			_ => "start the requested Deep Dungeon operation", 
		};
		string value2 = conflict switch
		{
			OutsideDutyOperationConflict.StartOrEnterActive => "Deep Dungeon start/enter automation is active", 
			OutsideDutyOperationConflict.LeaveDutyActive => "a Deep Dungeon leave-duty session is active", 
			OutsideDutyOperationConflict.DeleteSaveActive => "a Deep Dungeon save-delete session is active", 
			OutsideDutyOperationConflict.MultipleOperationsActive => "multiple conflicting Deep Dungeon operations are active", 
			_ => "the requested Deep Dungeon operation is invalid", 
		};
		return $"Cannot {value}: {value2}.";
	}

	private unsafe NavBitmap? GetBoundaryOverlayMap()
	{
		EventFramework* ptr = EventFramework.Instance();
		InstanceContentDeepDungeon* ptr2 = ((ptr == null) ? null : ptr->GetInstanceContentDeepDungeon());
		if (_currentInDeepDungeon && !_currentDeepDungeonState.IsTransitioning && ptr2 != null)
		{
			FloorMapKey? floorMapKey = FloorMapKey.For(ptr2);
			if (floorMapKey.HasValue)
			{
				FloorMapKey valueOrDefault = floorMapKey.GetValueOrDefault();
				NavBitmap map = NavDiag.Map;
				if (map != null && map.Matches(valueOrDefault, ptr2))
				{
					return map;
				}
				DateTime utcNow = DateTime.UtcNow;
				floorMapKey = _overlayMapKey;
				FloorMapKey floorMapKey2 = valueOrDefault;
				if (!floorMapKey.HasValue || floorMapKey.GetValueOrDefault() != floorMapKey2 || utcNow >= _nextOverlayMapRefresh)
				{
					FloorMap floorMap = FloorMap.Get(valueOrDefault, 0);
					if (floorMap != _overlayTemplate)
					{
						_overlayMap = null;
					}
					_overlayTemplate = floorMap;
					_overlayMapKey = valueOrDefault;
					_nextOverlayMapRefresh = utcNow.AddSeconds(1.0);
				}
				if (_overlayTemplate == null)
				{
					return null;
				}
				if (_overlayMapFloor == ptr2->Floor)
				{
					NavBitmap? overlayMap = _overlayMap;
					if (overlayMap != null && overlayMap.Matches(valueOrDefault, ptr2))
					{
						goto IL_0162;
					}
				}
				_overlayMap = NavBitmap.Create(_overlayTemplate, ptr2);
				_overlayMapFloor = ptr2->Floor;
				goto IL_0162;
			}
		}
		_overlayTemplate = null;
		_overlayMapKey = null;
		_overlayMap = null;
		_nextOverlayMapRefresh = default;
		return null;
		IL_0162:
		return _overlayMap;
	}

	public void DrawSitePoolOverlay()
	{
		ObjectiveSiteDriver active = ObjectiveSiteDriver.Active;
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null)
		{
			return;
		}
		NavBitmap boundaryOverlayMap = GetBoundaryOverlayMap();
		if (boundaryOverlayMap != null)
		{
			Vector3 position = localPlayer.Position;
			foreach (var boundarySegment in boundaryOverlayMap.BoundarySegments)
			{
				Vector3 item = boundarySegment.A;
				Vector3 item2 = boundarySegment.B;
				float num = (item.X + item2.X) * 0.5f - position.X;
				float num2 = (item.Z + item2.Z) * 0.5f - position.Z;
				if (num * num + num2 * num2 <= 1024f)
				{
					WorldDrawHelper.DrawWorldLine(item, item2, 3439280224u, 1f);
				}
			}
		}
		if (active == null)
		{
			return;
		}
		ObjectiveSite? head;
		foreach (ObjectiveSite site in active.Sites)
		{
			ObjectiveSite s = site;
			head = active.Head;
			bool flag = head.HasValue && ObjectiveSiteDriver.SiteKey(head.GetValueOrDefault()) == ObjectiveSiteDriver.SiteKey(in s);
			uint num3;
			if (flag)
			{
				num3 = 4278247679u;
			}
			else
			{
				uint num4;
				switch (s.Status)
				{
				case ObjectiveSiteStatus.Open:
					num4 = 4287430576u;
					break;
				case ObjectiveSiteStatus.Retryable:
					num4 = 4282425599u;
					break;
				case ObjectiveSiteStatus.Done:
				case ObjectiveSiteStatus.Falsified:
					num4 = 4283783776u;
					break;
				default:
					num4 = 4283453680u;
					break;
				}
				num3 = num4;
			}
			uint color = num3;
			string text = $"{(flag ? "» " : "")}{s.Kind} {s.Status}";
			WorldDrawHelper.DrawWorldText(s.Position + new Vector3(0f, 1.2f, 0f), color, text);
			WorldDrawHelper.DrawWorldCircle(s.Position, flag ? 1.6f : 0.8f, color, 10, 1.5f);
		}
		head = active.Head;
		if (head.HasValue)
		{
			ObjectiveSite valueOrDefault = head.GetValueOrDefault();
			WorldDrawHelper.DrawWorldLine(localPlayer.Position, valueOrDefault.Position, 4278247679u, 3f);
			WorldDrawHelper.DrawWorldCircle(valueOrDefault.Position, 2.2f, 4278247679u, 12, 2.5f);
		}
		NavigationSurface navigation = NavDiag.Navigation;
		if (navigation != null && boundaryOverlayMap != null)
		{
			IReadOnlyList<Vector3> rawPath = navigation.RawPath;
			for (int i = 1; i < rawPath.Count; i++)
			{
				WorldDrawHelper.DrawWorldLine(rawPath[i - 1], rawPath[i], 3439280383u, 1f);
			}
			IReadOnlyList<Vector3> smoothedPath = navigation.SmoothedPath;
			for (int j = 1; j < smoothedPath.Count; j++)
			{
				WorldDrawHelper.DrawWorldLine(smoothedPath[j - 1], smoothedPath[j], 3426795775u, 2.5f);
			}
			if (navigation.LegIndex < smoothedPath.Count)
			{
				WorldDrawHelper.DrawWorldCircle(smoothedPath[navigation.LegIndex], 0.6f, 4278247679u);
			}
			WorldDrawHelper.DrawWorldCircle(navigation.CommandedTarget, 0.4f, 3426795775u);
			if (navigation.ArrivalRadius > 0f)
			{
				WorldDrawHelper.DrawWorldCircle(navigation.FinalDestination, navigation.ArrivalRadius, 4278247679u, 12, 1.5f);
			}
		}
	}

	private void LoadProgressionCheckpoint()
	{
		try
		{
			ProgressionCheckpoint progressionCheckpoint = ReadProgressionCheckpoint();
			string invalidSourceReason = progressionCheckpoint.InvalidSourceReason;
			if (invalidSourceReason != null)
			{
				_checkpointIssue = (invalidSourceReason, true);
			}
			else
			{
				_checkpoint = progressionCheckpoint;
			}
		}
		catch (FileNotFoundException)
		{
		}
		catch (DirectoryNotFoundException)
		{
		}
		catch (Exception ex3)
		{
			_checkpointIssue = (L10n.Text("无法读取暂停纪录：", "Could not read pause: ") + ex3.Message, ex3 is JsonException || ex3 is InvalidDataException);
			Service.Log.Error(ex3, "[FSD] Progression checkpoint read failed");
		}
	}

	private ProgressionCheckpoint ReadProgressionCheckpoint()
	{
		ProgressionCheckpoint progressionCheckpoint = JsonSerializer.Deserialize<ProgressionCheckpoint>(File.ReadAllBytes(_checkpointPath));
		if (progressionCheckpoint?.Plan is { } checkpointPlan && !EurekaOrthosPolicy.AllowsProgressionPause(checkpointPlan.DungeonId))
		{
			throw new InvalidDataException(L10n.Text("暂停档案的地宫不受支援。", "Unsupported dungeon in pause data."));
		}
		bool flag;
		if ((object)progressionCheckpoint != null && progressionCheckpoint.Character != 0 && progressionCheckpoint.CompletedCycles >= 0 && progressionCheckpoint.Failures >= 0)
		{
			FarmingPlan plan = progressionCheckpoint.Plan;
			if ((object)plan != null && plan.Mode == FarmingMode.DeepProgression &&
					(plan.SaveUse == SaveUse.Create || (plan.ValidSavedClimb() && progressionCheckpoint.Slot.Index is 0 or 1)))
			{
				uint dungeonId = plan.DungeonId;
				if ((dungeonId - 1 <= 1 || dungeonId == 3 || dungeonId == 4) && plan.TargetCycles > 0 && !plan.HoldAfterClear && !plan.StopAfterFloor.HasValue)
				{
					SaveSlotSnapshot slot = progressionCheckpoint.Slot;
					if (slot.Index >= 0 && !slot.Empty && slot.Enterable)
					{
						string rowFingerprint = slot.RowFingerprint;
						if (rowFingerprint != null && rowFingerprint.Length == 64)
						{
							flag = true;
							goto IL_00f3;
						}
					}
				}
			}
		}
		flag = false;
		goto IL_00f3;
		IL_00f3:
		if (!flag || progressionCheckpoint.Slot.StartFloor <= progressionCheckpoint.Plan.StartFloor || progressionCheckpoint.Slot.StartFloor > progressionCheckpoint.Plan.TerminalEntryFloor || progressionCheckpoint.Slot.StartFloor % 10 != 1 || (!progressionCheckpoint.Plan.Infinite && progressionCheckpoint.CompletedCycles >= progressionCheckpoint.Plan.TargetCycles))
		{
			throw new InvalidDataException(L10n.Text("暂停纪录内容无效。", "Invalid pause data."));
		}
		return progressionCheckpoint;
	}

	private void WriteProgressionCheckpoint(ProgressionCheckpoint checkpoint, bool overwrite)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(_checkpointPath));
		string text = _checkpointPath + ".tmp";
		File.WriteAllBytes(text, JsonSerializer.SerializeToUtf8Bytes(checkpoint));
		File.Move(text, _checkpointPath, overwrite);
	}

	private string SettingsFingerprint(FarmingPlan plan)
	{
		return ProgressionPauseResumePolicy.ComputeCoreFingerprint(plan);
	}

	private void RequestProgressionPause()
	{
		if (!EurekaOrthosPolicy.AllowsProgressionPause(_configuration.Farming.DungeonId) || (_ddHost?.ActiveFarming?.Session.Plan is { } activePlan && !EurekaOrthosPolicy.AllowsProgressionPause(activePlan.DungeonId)))
		{
			_farmingError = L10n.Text("目前地宫暂不开放暂停档案持久化与恢复；请使用正常停止并保留存档。", "Pause unavailable. Stop normally and keep your save.");
			return;
		}
		if (!CanRequestProgressionPause)
		{
			return;
		}
		RunHost ddHost = _ddHost;
		if (ddHost == null)
		{
			return;
		}
		FarmingScenario activeFarming = ddHost.ActiveFarming;
		if (activeFarming == null)
		{
			return;
		}
		ulong character = Service.PlayerState.ContentId;
		if (character == 0L)
		{
			_farmingError = L10n.Text("无法辨认目前角色，请稍后再要求暂停。", "Character unavailable. Retry pause later.");
			return;
		}
		FarmingSession session = activeFarming.Session;
        if (session.Plan.Mode == FarmingMode.Hoard)
        {
            session.PauseHoard = (completed, target, infinite) =>
            {
                var p = session.Plan;
                var targets = new FarmingTargets(session.BandedEnabled,session.OpenGold,session.OpenSilver,session.OpenBronze);
                var request = new FsdFarmingRequest(p.Mode,SaveUse.Create,p.StartFloor,target,infinite,targets,
                    DungeonId:p.DungeonId) { FixedParty=p.FixedParty, Target=p.Target };
                _pausedHoard = (character,request,completed,p.Target==null?null:session);
            };
            _farmingError = null;
            return;
        }
		FarmingPlan plan = session.Plan with
		{
			TargetCycles = ddHost.TargetLoops,
			Infinite = ddHost.Infinite,
			BandedEnabled = session.BandedEnabled,
			OpenGold = session.OpenGold,
			OpenSilver = session.OpenSilver,
			OpenBronze = session.OpenBronze
		};
		int completedCycles = ddHost.CompletedLoops;
		string settings = SettingsFingerprint(plan);
		session.PersistPause = (SaveSlotSnapshot slot) =>
        {
            var checkpoint=new ProgressionCheckpoint(character,plan,slot,completedCycles,session.Failures,settings);
            var result=PersistProgressionCheckpoint(checkpoint);
            if ((SaveEventCompat.Strict || plan.FreshSeries) && ReferenceEquals(_checkpoint,checkpoint))
                CreatedSaveProof.Pause(session,checkpoint);
            return result;
        };
		_farmingError = null;
	}

	private string? PersistProgressionCheckpoint(ProgressionCheckpoint checkpoint)
	{
		if (Service.PlayerState.ContentId == checkpoint.Character)
		{
			string rowFingerprint = checkpoint.Slot.RowFingerprint;
			if (rowFingerprint != null && rowFingerprint.Length == 64)
			{
				_checkpoint = checkpoint;
				try
				{
					WriteProgressionCheckpoint(checkpoint, _checkpointIssue?.CanReplace ?? false);
					_checkpointIssue = null;
					return null;
				}
				catch (Exception exception)
				{
					Service.Log.Error(exception, "[FSD] Progression checkpoint write failed");
					return L10n.Text("写入暂停纪录失败。本次仍可尝试继续，重新载入前请先检查日志。", "Pause save failed. Resume may still work. Check logs before reloading.");
				}
			}
		}
		return L10n.Text("无法验证目前角色与存档资料，暂停纪录未写入。", "Cannot verify character or save data. Pause not saved.");
	}

	private FsdControlResult ResumeProgression()
    {
        if (_pausedHoard is { } pause)
        {
            if (Service.PlayerState.ContentId != pause.Character)
                return new(false,L10n.Text("请切回暂停挖宝的角色。","Resume on the original character."));
            _pausedHoard = null;
            _resumingHoardLoops = pause.Completed;
            _resumingTarget = pause.Held;
            bool ok = false;
            try
            {
                ok = TryStartFarming(pause.Request, out string error);
                return new(ok,error);
            }
            finally
            {
                _resumingHoardLoops = 0;
                _resumingTarget = null;
                if (!ok) _pausedHoard = pause;
            }
        }
		ProgressionCheckpoint checkpoint = _checkpoint;
		if ((object)checkpoint == null)
		{
			return new FsdControlResult(Ok: false, _checkpointIssue?.Message ?? L10n.Text("没有暂停中的登顶任务。", "No paused climb."));
		}
		if (checkpoint.Plan.DungeonId == 4 && !PilgrimsTraverseAvailability.IsAvailable) return new FsdControlResult(false, PtUnavailable);
		if (!EurekaOrthosPolicy.AllowsProgressionPause(checkpoint.Plan.DungeonId))
		{
			return new FsdControlResult(Ok: false, L10n.Text("目前地宫暂不开放暂停档案持久化与恢复。", "Persistent pauses and resume unavailable here."));
		}
		if (!_currentInDeepDungeon)
		{
			DutyState? dutyState = _dutyState;
			if ((dutyState == null || !dutyState.IsInDuty) && !DeepDungeon.Fsd.Dalamud.GameState.DutyState.IsClientTransitioning)
			{
				IPlayerCharacter localPlayer = Service.LocalPlayer;
				if (localPlayer == null || localPlayer.IsDead || Service.PlayerState.ContentId != checkpoint.Character)
				{
					return new FsdControlResult(Ok: false, L10n.Text("请使用暂停任务时的角色继续。", "Resume with the original character."));
				}
				uint dungeonId = checkpoint.Plan.DungeonId;
				if (checkpoint.Plan.Mode==FarmingMode.DeepProgression &&
                    !TeamPolicy.AllowsClimbJob(dungeonId,checkpoint.Plan.IsTeam,localPlayer.ClassJob.RowId))
                    return new FsdControlResult(false,checkpoint.Plan.IsTeam ? TeamRoster.WrongJob :
                        L10n.Text("死宫／天宫登顶仅支持机工士、吟游诗人、舞者。", "Palace and Heaven climbs require MCH, BRD or DNC."));
                ProgressionPauseValidationResult pauseValidation = ProgressionPauseResumePolicy.Validate(checkpoint.Plan, _configuration);
				if (!pauseValidation.IsCompatible)
				{
					return new FsdControlResult(Ok: false, pauseValidation.ErrorMessage);
				}
                if (checkpoint.Plan.ClimbSeries && checkpoint.CompletedCycles!=checkpoint.Plan.ClimbsDone)
                    return new(false,L10n.Text("暂停记录的登顶轮数不一致，已保留存档。","Checkpoint round mismatch. Save kept."));
				if (checkpoint.Plan.IsTeam && (!TeamRoster.TryRead(checkpoint.Plan.Mode, checkpoint.Plan.FixedParty.Role, out var resumed, out var reason)
					|| resumed.Key != checkpoint.Plan.TeamRoster))
					return new FsdControlResult(false, reason.Length > 0 ? reason : L10n.Text("请恢复暂停时的固定队与队长。", "Restore the original party and leader."));
				FarmingSession session = new FarmingSession(checkpoint.Plan);
				session.RestoreCheckpoint(checkpoint.Slot, checkpoint.Failures, checkpoint.Character, ConfirmProgressionResume, (string reason) =>
				{
					if (!SaveEventCompat.Strict) InvalidateProgressionSource(checkpoint, reason);
                    else TwTrace.Emit("tw-save-read",new {reason="checkpoint-mismatch-preserved"});
				});
				if (SaveEventCompat.Strict || checkpoint.Plan.FreshSeries)
                {
                    bool cleanupProof=CreatedSaveProof.Restore(session,checkpoint);
                    if (checkpoint.Plan.FreshSeries && !cleanupProof)
                        return new(false,L10n.Text("未能恢复本轮新档的创建凭据。已保留暂停记录和存档，请核对后用原档接手。",
                            "New-save proof unavailable. Check the preserved checkpoint and resume as an existing save."));
                    TwTrace.Emit("tw-duty-transition",new {step="resume",cleanupProof});
                }
                string error;
				return new FsdControlResult(TryStartOutsideDutyFsd(() => new FarmingScenario(session), checkpoint.Plan.TargetCycles, checkpoint.Plan.Infinite, null, out error, resumePausedProgression: true, checkpoint.CompletedCycles), error);
			}
		}
		return new FsdControlResult(Ok: false, L10n.Text("请在副本外、过图完成后继续。", "Resume outside the duty after loading."));
	}

	private void InvalidateProgressionSource(ProgressionCheckpoint checkpoint, string reason)
	{
		if (_checkpoint != checkpoint || Service.PlayerState.ContentId != checkpoint.Character)
		{
			return;
		}
		_checkpoint = null;
		string text = L10n.Text("原任务不可继续：", "Cannot resume: ") + reason;
		_checkpointIssue = (text, false);
		try
		{
			if (File.Exists(_checkpointPath))
			{
				if (JsonSerializer.Deserialize<ProgressionCheckpoint>(File.ReadAllBytes(_checkpointPath)) != checkpoint)
				{
					throw new InvalidDataException(L10n.Text("本机暂停纪录已由其他操作变更。", "Local pause data has changed."));
				}
				WriteProgressionCheckpoint(checkpoint with
				{
					InvalidSourceReason = text
				}, overwrite: true);
				_checkpointIssue = (text, true);
			}
		}
		catch (Exception ex)
		{
			_checkpointIssue = (text + L10n.Text(" 暂停纪录更新失败：", " Could not update pause: ") + ex.Message, false);
			Service.Log.Error(ex, "[FSD] Could not mark the checkpoint source invalid.");
		}
	}

	private string? ConfirmProgressionResume()
	{
		ProgressionCheckpoint checkpoint = _checkpoint;
		if ((object)checkpoint == null || Service.PlayerState.ContentId != checkpoint.Character)
		{
			return L10n.Text("入场期间角色已变更，请检查暂停纪录。", "Character changed on entry. Check pause data.");
		}
		ProgressionPauseValidationResult pauseValidation = ProgressionPauseResumePolicy.Validate(checkpoint.Plan, _configuration);
		if (!pauseValidation.IsCompatible)
		{
			return L10n.Text("入场期间探索设定已变更：", "Settings changed on entry: ") + string.Join("；", pauseValidation.Mismatches) + "。";
		}
		try
		{
			if (File.Exists(_checkpointPath) && JsonSerializer.Deserialize<ProgressionCheckpoint>(File.ReadAllBytes(_checkpointPath)) != checkpoint)
			{
				return L10n.Text("入场期间本机暂停纪录已变更，请检查后重试。", "Local pause changed during entry. Verify and retry.");
			}
			File.Delete(_checkpointPath);
			_checkpoint = null;
			_checkpointIssue = null;
			return null;
		}
		catch (Exception exception)
		{
			Service.Log.Error(exception, "[FSD] Progression checkpoint could not be consumed");
			return L10n.Text("已入场，但无法清除暂停纪录。探索已停止。", "Could not clear pause after entry. Run stopped.");
		}
	}

	internal FsdControlResult DiscardProgressionPauseCheckpoint()
    {
        if (_pausedHoard != null) { _pausedHoard = null; return new(true); }
        if (HoardPausePending) { _ddHost.ActiveFarming.Session.PauseHoard = null; return new(true); }
		if (_ddHost?.ActiveFarming?.Session is { } activeSession && activeSession.PersistPause != null)
		{
			activeSession.PersistPause = null;
		}
		try
		{
			if (!string.IsNullOrWhiteSpace(_checkpointPath) && File.Exists(_checkpointPath))
			{
				File.Delete(_checkpointPath);
			}
			string tempPath = string.IsNullOrWhiteSpace(_checkpointPath) ? string.Empty : (_checkpointPath + ".tmp");
			if (!string.IsNullOrWhiteSpace(tempPath) && File.Exists(tempPath))
			{
				File.Delete(tempPath);
			}
		}
		catch (Exception ex)
		{
			string error = L10n.Text("清除本地暂停记录失败：", "Could not clear pause: ") + ex.Message;
			_farmingError = error;
			Service.Log?.Error(ex, "[FSD] Failed to discard local progression pause checkpoint");
			return new FsdControlResult(Ok: false, error);
		}
		_checkpoint = null;
		_checkpointIssue = null;
		_farmingError = null;
		Service.Log?.Info("[FSD] Discarded local progression pause checkpoint (in-game deep dungeon saves untouched).");
		return new FsdControlResult(Ok: true, string.Empty);
	}

	private unsafe RoomPresentationScope GetRoomPresentationScope(InstanceContentDeepDungeon* deepDungeon)
	{
		return new RoomPresentationScope(Service.ClientState.TerritoryType, deepDungeon->Floor, deepDungeon->ActiveLayoutIndex);
	}

	private unsafe void ValidateRoomPresentationScope(InstanceContentDeepDungeon* deepDungeon)
	{
		RoomPresentationScope roomPresentationScope = GetRoomPresentationScope(deepDungeon);
		if (!(_roomPresentationScope == roomPresentationScope))
		{
			_roomPresentationScope = roomPresentationScope;
			_selectedRoomIndex = -1;
		}
	}

	private unsafe void ToggleRoomPresentation(InstanceContentDeepDungeon* deepDungeon, int roomIndex)
	{
		ValidateRoomPresentationScope(deepDungeon);
		_selectedRoomIndex = ((_selectedRoomIndex == roomIndex) ? (-1) : roomIndex);
	}

	private void ResetRoomPresentation()
	{
		_roomPresentationScope = null;
		_selectedRoomIndex = -1;
	}

	private unsafe DetailedMapRoomGraphPresentationState GetRoomPresentationState(InstanceContentDeepDungeon* deepDungeon, int roomIndex)
	{
		if (_detailedMapCatalogManager.PresentationCatalog != null)
		{
			if (_detailedMapCatalogManager.TryGetPresentation(deepDungeon->ActiveLayoutIndex, roomIndex, out DetailedMapRoomGraphPresentation presentation))
			{
				return presentation.State;
			}
			return DetailedMapRoomGraphPresentationState.NoPositions;
		}
		if (_roomPresentationPalantirProvider.GetCandidatePositionsForRoom(deepDungeon, roomIndex).Count <= 0)
		{
			return DetailedMapRoomGraphPresentationState.NoPositions;
		}
		return DetailedMapRoomGraphPresentationState.Candidate;
	}

	private static string GetRoomPresentationStateName(DetailedMapRoomGraphPresentationState state)
	{
		return state switch
		{
			DetailedMapRoomGraphPresentationState.NoPositions => L10n.Text("无位置", "No position"),
			DetailedMapRoomGraphPresentationState.Candidate => L10n.Text("候选", "Candidate"),
			DetailedMapRoomGraphPresentationState.Partial => L10n.Text("部分完成", "Partial"),
			DetailedMapRoomGraphPresentationState.Complete => L10n.Text("完整", "Complete"),
			DetailedMapRoomGraphPresentationState.Conflict => L10n.Text("冲突", "Conflict"),
			_ => state.ToString(), 
		};
	}

	private static void DrawDeepDungeonRoomModelBadge(ImDrawListPtr drawList, Vector2 center, float unit, DetailedMapRoomGraphPresentationState state)
	{
		uint col = ((state == DetailedMapRoomGraphPresentationState.Conflict) ? ImGui.GetColorU32(new Vector4(1f, 0.34f, 0.26f, 1f)) : ImGui.GetColorU32(new Vector4(0.84f, 0.88f, 0.94f, 1f)));
		float num = unit * 1.15f;
		Vector2 vector = center + new Vector2(-5.5f, 4.4f) * num;
		Vector2 vector2 = center + new Vector2(0f, -5.1f) * num;
		Vector2 vector3 = center + new Vector2(5.5f, 4.4f) * num;
		float radius = 2.2f * num;
		float thickness = 1.5f * num;
		switch (state)
		{
		case DetailedMapRoomGraphPresentationState.NoPositions:
		{
			Vector2 vector4 = new Vector2(2.3f * num, 2.3f * num);
			drawList.AddLine(vector3 - vector4, vector3 + vector4, col, thickness);
			drawList.AddLine(vector3 + new Vector2(0f - vector4.X, vector4.Y), vector3 + new Vector2(vector4.X, 0f - vector4.Y), col, thickness);
			break;
		}
		case DetailedMapRoomGraphPresentationState.Candidate:
			drawList.AddCircle(vector3, radius, col, 12, thickness);
			break;
		case DetailedMapRoomGraphPresentationState.Partial:
			drawList.AddLine(vector3, vector2, col, thickness);
			drawList.AddCircle(vector3, radius, col, 12, thickness);
			drawList.AddCircle(vector2, radius, col, 12, thickness);
			break;
		case DetailedMapRoomGraphPresentationState.Complete:
			drawList.AddLine(vector3, vector2, col, thickness);
			drawList.AddLine(vector2, vector, col, thickness);
			drawList.AddCircle(vector3, radius, col, 12, thickness);
			drawList.AddCircle(vector2, radius, col, 12, thickness);
			drawList.AddCircle(vector, radius, col, 12, thickness);
			break;
		case DetailedMapRoomGraphPresentationState.Conflict:
			drawList.AddLine(vector, vector2, col, thickness);
			drawList.AddLine(vector2, vector3, col, thickness);
			drawList.AddLine(vector3, vector, col, thickness);
			drawList.AddCircle(vector, radius, col, 12, thickness);
			drawList.AddCircle(vector2, radius, col, 12, thickness);
			drawList.AddCircle(vector3, radius, col, 12, thickness);
			break;
		}
	}

	private static void DrawDeepDungeonRoomSelectionBrackets(ImDrawListPtr drawList, Vector2 topLeft, Vector2 bottomRight, float length, float thickness)
	{
		uint colorU = ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 1f));
		drawList.AddLine(topLeft, topLeft + new Vector2(length, 0f), colorU, thickness);
		drawList.AddLine(topLeft, topLeft + new Vector2(0f, length), colorU, thickness);
		drawList.AddLine(new Vector2(bottomRight.X - length, topLeft.Y), new Vector2(bottomRight.X, topLeft.Y), colorU, thickness);
		drawList.AddLine(new Vector2(bottomRight.X, topLeft.Y), new Vector2(bottomRight.X, topLeft.Y + length), colorU, thickness);
		drawList.AddLine(new Vector2(topLeft.X, bottomRight.Y - length), new Vector2(topLeft.X, bottomRight.Y), colorU, thickness);
		drawList.AddLine(new Vector2(topLeft.X, bottomRight.Y), new Vector2(topLeft.X + length, bottomRight.Y), colorU, thickness);
		drawList.AddLine(new Vector2(bottomRight.X - length, bottomRight.Y), bottomRight, colorU, thickness);
		drawList.AddLine(new Vector2(bottomRight.X, bottomRight.Y - length), bottomRight, colorU, thickness);
	}

	private void EnsureDeepDungeonLandmarkSprites()
	{
		if (_deepDungeonLandmarkSpritesInitialized)
		{
			return;
		}
		_deepDungeonLandmarkSpritesInitialized = true;
		try
		{
			UldFile file = Service.DataManager.GetFile<UldFile>("ui/uld/DeepDungeonNaviMap.uld");
			if (file == null)
			{
				throw new InvalidDataException("ui/uld/DeepDungeonNaviMap.uld was not found.");
			}
			_deepDungeonHomeSprite = ResolveDeepDungeonUldSprite(file, 3u, 6, "ui/uld/DeepDungeonNaviMap.tex");
			_deepDungeonReturnSprite = ResolveDeepDungeonUldSprite(file, 2u, 10, "ui/uld/DeepDungeonNaviMap_Ankh.tex");
			_deepDungeonPassageSprite = ResolveDeepDungeonUldSprite(file, 5u, 10, "ui/uld/DeepDungeonNaviMap_Key.tex");
		}
		catch (Exception ex)
		{
			_deepDungeonHomeSprite = null;
			_deepDungeonReturnSprite = null;
			_deepDungeonPassageSprite = null;
			_deepDungeonLandmarkSpriteError = "ULD landmark icons unavailable: " + ex.Message;
			if (!_deepDungeonLandmarkSpriteFailureLogged)
			{
				_deepDungeonLandmarkSpriteFailureLogged = true;
				Service.Log.Error("[FsdEngine] " + _deepDungeonLandmarkSpriteError);
			}
		}
	}

	private static DeepDungeonLandmarkSprite ResolveDeepDungeonUldSprite(UldFile uld, uint partsSetId, int partIndex, string expectedTexturePath)
	{
		int num = Array.FindIndex(uld.Parts, (UldRoot.PartsData parts) => parts.Id == partsSetId);
		if (num < 0)
		{
			throw new InvalidDataException($"ULD parts set {partsSetId} was not found.");
		}
		UldRoot.PartsData partsData = uld.Parts[num];
		if (partIndex < 0 || partIndex >= partsData.Parts.Length)
		{
			throw new InvalidDataException($"ULD parts set {partsSetId} has no part {partIndex}.");
		}
		UldRoot.PartData part = partsData.Parts[partIndex];
		int num2 = Array.FindIndex(uld.AssetData, (UldRoot.TextureEntry asset) => asset.Id == part.TextureId);
		if (num2 < 0)
		{
			throw new InvalidDataException($"ULD texture asset {part.TextureId} was not found.");
		}
		string text = new string(uld.AssetData[num2].Path);
		int num3 = text.IndexOf('\0');
		if (num3 >= 0)
		{
			text = text.Substring(0, num3);
		}
		if (!string.Equals(text, expectedTexturePath, StringComparison.Ordinal))
		{
			throw new InvalidDataException($"ULD set {partsSetId} part {partIndex} resolved to {text}, expected {expectedTexturePath}.");
		}
		return new DeepDungeonLandmarkSprite
		{
			Texture = Service.TextureProvider.GetFromGame(text),
			UvTopLeftPixels = new Vector2((int)part.U, (int)part.V),
			UvSizePixels = new Vector2((int)part.W, (int)part.H),
			Source = $"{text} · set {partsSetId} / part {partIndex}"
		};
	}

	private DeepDungeonLandmarkSprite? GetDeepDungeonLandmarkSprite(DeepDungeonLandmarkKind kind)
	{
		return kind switch
		{
			DeepDungeonLandmarkKind.Home => _deepDungeonHomeSprite, 
			DeepDungeonLandmarkKind.Return => _deepDungeonReturnSprite, 
			DeepDungeonLandmarkKind.Passage => _deepDungeonPassageSprite, 
			_ => null, 
		};
	}

	private void DrawDeepDungeonLandmark(ImDrawListPtr drawList, Vector2 tileTopLeft, float unit, DeepDungeonLandmarkKind kind, bool active)
	{
		EnsureDeepDungeonLandmarkSprites();
		DeepDungeonLandmarkSprite deepDungeonLandmarkSprite = GetDeepDungeonLandmarkSprite(kind);
		Exception exception = null;
		if (deepDungeonLandmarkSprite == null || !deepDungeonLandmarkSprite.Texture.TryGetWrap(out IDalamudTextureWrap texture, out exception))
		{
			if (exception != null && !_deepDungeonLandmarkSpriteFailureLogged)
			{
				_deepDungeonLandmarkSpriteFailureLogged = true;
				Service.Log.Error("[FsdEngine] ULD landmark texture unavailable: " + exception.Message);
			}
			return;
		}
		Vector2 vector = tileTopLeft + new Vector2(1f, 12f) * unit;
		Vector2 vector2 = vector + new Vector2(19f, 23f) * unit;
		uint col = (active ? ImGui.GetColorU32(new Vector4(78f / 255f, 128f / 255f, 101f / 255f, 1f)) : ImGui.GetColorU32(new Vector4(78f / 255f, 64f / 255f, 94f / 255f, 1f)));
		drawList.AddRectFilled(vector, vector2, col, 3f * unit);
		float num = deepDungeonLandmarkSprite.UvSizePixels.X / deepDungeonLandmarkSprite.UvSizePixels.Y;
		float num2 = 18f * unit;
		float num3 = num2 / num;
		if (num3 > 21f * unit)
		{
			num3 = 21f * unit;
			num2 = num3 * num;
		}
		Vector2 vector3 = new Vector2(vector.X + (19f * unit - num2) * 0.5f, vector2.Y - unit);
		Vector2 vector4 = new Vector2(vector3.X, vector3.Y - num3);
		Vector2 vector5 = vector4 + new Vector2(num2, num3);
		Vector2 vector6 = (vector + vector2) * 0.5f;
		Vector2 pMin = vector6 + (vector4 - vector6) * 1.35f;
		Vector2 pMax = vector6 + (vector5 - vector6) * 1.35f;
		Vector2 uvMin = deepDungeonLandmarkSprite.UvTopLeftPixels / texture.Size;
		Vector2 uvMax = (deepDungeonLandmarkSprite.UvTopLeftPixels + deepDungeonLandmarkSprite.UvSizePixels) / texture.Size;
		drawList.PushClipRect(vector, vector2, intersectWithCurrentClipRect: true);
		try
		{
			drawList.AddImage(texture.Handle, pMin, pMax, uvMin, uvMax, uint.MaxValue);
		}
		finally
		{
			drawList.PopClipRect();
		}
	}

	private static void DrawRoomGraphArrow(ImDrawListPtr drawList, Vector2 source, Vector2 target, float candidateRadius, uint color)
	{
		Vector2 vector = target - source;
		float num = vector.Length();
		if (!(num - candidateRadius * 2f <= 0f))
		{
			Vector2 vector2 = vector / num;
			Vector2 vector3 = new Vector2(0f - vector2.Y, vector2.X);
			source += vector2 * candidateRadius;
			target -= vector2 * candidateRadius;
			drawList.AddLine(source, target, color, 2f);
			drawList.AddTriangleFilled(target, target - vector2 * 8f + vector3 * 4f, target - vector2 * 8f - vector3 * 4f, color);
		}
	}

	private unsafe void DrawSelectedRoomPresentation(InstanceContentDeepDungeon* deepDungeon)
	{
		ValidateRoomPresentationScope(deepDungeon);
		if (_selectedRoomIndex < 0)
		{
			return;
		}
		int selectedRoomIndex = _selectedRoomIndex;
		Span<InstanceContentDeepDungeon.RoomFlags> mapData = deepDungeon->MapData;
		if (selectedRoomIndex >= mapData.Length || mapData[selectedRoomIndex] == InstanceContentDeepDungeon.RoomFlags.None)
		{
			_selectedRoomIndex = -1;
			return;
		}
		DetailedMapCatalogRoom detailedMapRoom = null;
		DetailedMapRoomGraphPresentation presentation = null;
		IReadOnlyList<Vector3> palaceCandidates = null;
		DetailedMapCatalog presentationCatalog = _detailedMapCatalogManager.PresentationCatalog;
		string text2;
		if (presentationCatalog != null && presentationCatalog.TryGetRoom(deepDungeon->ActiveLayoutIndex, selectedRoomIndex, out detailedMapRoom))
		{
			if (!_detailedMapCatalogManager.TryGetPresentation(deepDungeon->ActiveLayoutIndex, selectedRoomIndex, out presentation))
			{
				ImU8String text = new ImU8String(10, 1);
				text.AppendLiteral(L10n.Text("房间 ", "Room "));
				text.AppendFormatted(selectedRoomIndex);
				text.AppendLiteral(L10n.Text(" · 无法显示", " · Unavailable"));
				ImGui.Text(text);
				ImGui.TextDisabled(L10n.Text("已载入的房间缺少快取的显示资料。", "No cached display data for this room."));
				return;
			}
			text2 = presentationCatalog.DisplayName + " · " + presentationCatalog.ReleaseId;
		}
		else if (presentationCatalog != null)
		{
			text2 = presentationCatalog.DisplayName + " · " + presentationCatalog.ReleaseId;
		}
		else
		{
			palaceCandidates = _roomPresentationPalantirProvider.GetCandidatePositionsForRoom(deepDungeon, selectedRoomIndex);
			text2 = L10n.Text("Palantir 候选位置", "Palantir candidate");
		}
		int num = detailedMapRoom?.Candidates.Length ?? palaceCandidates?.Count ?? 0;
		DetailedMapRoomGraphPresentationState state = (DetailedMapRoomGraphPresentationState)(((int?)presentation?.State) ?? ((num > 0) ? 1 : 0));
		ImU8String text3 = new ImU8String(6, 2);
		text3.AppendLiteral(L10n.Text("房间 ", "Room "));
		text3.AppendFormatted(selectedRoomIndex);
		text3.AppendLiteral(" · ");
		text3.AppendFormatted(GetRoomPresentationStateName(state));
		ImGui.Text(text3);
		ImGui.SameLine();
		ImGui.TextDisabled(L10n.Text("图状态:", "Map:"));
		ImGui.SameLine();
		float num2 = 24f * ImGuiHelpers.GlobalScale;
		Vector2 cursorScreenPos = ImGui.GetCursorScreenPos();
		ImGui.Dummy(new Vector2(num2, num2));
		DrawDeepDungeonRoomModelBadge(ImGui.GetWindowDrawList(), cursorScreenPos + new Vector2(num2 * 0.5f), ImGuiHelpers.GlobalScale, state);
		ImGui.SameLine();
		ImGui.Text(GetRoomPresentationStateName(state));
		ImGui.TextDisabled(text2);
		if (!MapPos.TryGetRoomCenter(deepDungeon, selectedRoomIndex, out var roomCenter))
		{
			ImGui.TextDisabled(L10n.Text("此房间没有绑定中心点。", "No center for this room."));
			if (num == 0)
			{
				ImGui.TextDisabled(L10n.Text("此房间没有可用的候选位置。", "No candidate locations."));
			}
			return;
		}
		if (num == 0)
		{
			ImGui.TextDisabled(L10n.Text("此房间没有可用的候选位置。", "No candidate locations."));
			return;
		}
		float num3 = 0f;
		for (int i = 0; i < num; i++)
		{
			Vector3 vector = GetCandidatePosition(i);
			float y = new Vector2(vector.X - roomCenter.X, vector.Z - roomCenter.Z).Length();
			num3 = MathF.Max(num3, y);
		}
		float globalScale = ImGuiHelpers.GlobalScale;
		Vector2 vector2 = new Vector2(330f * globalScale, 330f * globalScale);
		Vector2 cursorScreenPos2 = ImGui.GetCursorScreenPos();
		Vector2 vector3 = cursorScreenPos2 + vector2;
		Vector2 canvasCenter = (cursorScreenPos2 + vector3) * 0.5f;
		float num4 = (num3 + 1.7f) * 1.1f;
		float pixelsPerMeter = (vector2.X * 0.5f - 16f * globalScale) / num4;
		ImDrawListPtr windowDrawList = ImGui.GetWindowDrawList();
		uint colorU = ImGui.GetColorU32(new Vector4(0.08f, 0.08f, 0.09f, 0.88f));
		uint colorU2 = ImGui.GetColorU32(new Vector4(0.64f, 0.66f, 0.7f, 1f));
		uint colorU3 = ImGui.GetColorU32(new Vector4(0.42f, 0.44f, 0.48f, 0.65f));
		uint colorU4 = ImGui.GetColorU32(new Vector4(0.5f, 0.72f, 0.88f, 0.95f));
		uint colorU5 = ImGui.GetColorU32(new Vector4(0.34f, 0.36f, 0.4f, 1f));
		uint colorU6 = ImGui.GetColorU32(new Vector4(0.84f, 0.88f, 0.94f, 1f));
		uint colorU7 = ImGui.GetColorU32(new Vector4(0.94f, 0.25f, 0.25f, 1f));
		uint colorU8 = ImGui.GetColorU32(new Vector4(1f, 0.78f, 0.18f, 1f));
		uint colorU9 = ImGui.GetColorU32(new Vector4(1f, 0.95f, 0.2f, 1f));
		float num5 = 1.7f * pixelsPerMeter;
		windowDrawList.AddRectFilled(cursorScreenPos2, vector3, colorU, 4f * globalScale);
		windowDrawList.AddRect(cursorScreenPos2, vector3, colorU2, 4f * globalScale);
		windowDrawList.PushClipRect(cursorScreenPos2, vector3, intersectWithCurrentClipRect: true);
		try
		{
			windowDrawList.AddLine(new Vector2(canvasCenter.X, cursorScreenPos2.Y), new Vector2(canvasCenter.X, vector3.Y), colorU3);
			windowDrawList.AddLine(new Vector2(cursorScreenPos2.X, canvasCenter.Y), new Vector2(vector3.X, canvasCenter.Y), colorU3);
			if (presentation != null)
			{
				for (int j = 0; j < presentation.ObservedEdges.Length; j++)
				{
					DetailedMapRoomObservedEdge detailedMapRoomObservedEdge = presentation.ObservedEdges[j];
					DrawRoomGraphArrow(windowDrawList, RawToScreen(detailedMapRoomObservedEdge.Source), RawToScreen(detailedMapRoomObservedEdge.Target), num5, colorU4);
				}
			}
			FloorPhaseController floorPhaseController = _ddHost?.FloorController;
			IReadOnlyList<Vector3> readOnlyList = floorPhaseController?.ObservedSightTrapPositions ?? Array.Empty<Vector3>();
			Vector3? vector4 = floorPhaseController?.CachedHoardIndicatorPos;
			for (int k = 0; k < num; k++)
			{
				Vector3 vector5 = GetCandidatePosition(k);
				bool flag = false;
				for (int l = 0; l < readOnlyList.Count; l++)
				{
					if (Vector3.DistanceSquared(vector5, readOnlyList[l]) <= 0.0100002f)
					{
						flag = true;
						break;
					}
				}
				int num6;
				if (vector4.HasValue)
				{
					Vector3 valueOrDefault = vector4.GetValueOrDefault();
					num6 = ((Vector3.DistanceSquared(vector5, valueOrDefault) <= 0.0100002f) ? 1 : 0);
				}
				else
				{
					num6 = 0;
				}
				Vector2 center = ToScreen(vector5);
				uint col;
				if (num6 != 0)
				{
					col = colorU8;
				}
				else
				{
					col = (flag ? colorU7 : colorU5);
				}
				uint col2;
				if (num6 != 0)
				{
					col2 = colorU8;
				}
				else
				{
					col2 = (flag ? colorU7 : colorU6);
				}
				windowDrawList.AddCircleFilled(center, num5, col);
				windowDrawList.AddCircle(center, num5, col2, 24, 1.25f);
			}
			if (presentation != null && presentation.State == DetailedMapRoomGraphPresentationState.Complete)
			{
				for (int m = 0; m < presentation.CompleteChainOrder.Length; m++)
				{
					Vector2 vector6 = RawToScreen(presentation.CompleteChainOrder[m]);
					Vector2 pos = vector6 + new Vector2(5f, -14f) * globalScale;
					ImU8String text4 = new ImU8String(1, 1);
					text4.AppendLiteral("r");
					text4.AppendFormatted(m);
					windowDrawList.AddText(pos, colorU6, text4);
				}
			}
			if (RoomGraph.GetLocalPlayerRoomIndex(deepDungeon) == selectedRoomIndex)
			{
				IPlayerCharacter localPlayer = Service.LocalPlayer;
				if (localPlayer != null && float.IsFinite(localPlayer.Position.X) && float.IsFinite(localPlayer.Position.Y) && float.IsFinite(localPlayer.Position.Z) && float.IsFinite(localPlayer.Rotation))
				{
					DrawPlayerArrow(windowDrawList, ToScreen(localPlayer.Position), (float)Math.PI - localPlayer.Rotation, colorU9);
				}
			}
		}
		finally
		{
			windowDrawList.PopClipRect();
		}
		ImGui.Dummy(vector2);
		Vector3 GetCandidatePosition(int index)
		{
			if (detailedMapRoom != null)
			{
				RawWorldPosition position = detailedMapRoom.Candidates[index].Position;
				return new Vector3(position.X, position.Y, position.Z);
			}
			return palaceCandidates[index];
		}
		Vector2 RawToScreen(RawWorldPosition position)
		{
			return canvasCenter + new Vector2((position.X - roomCenter.X) * pixelsPerMeter, (position.Z - roomCenter.Z) * pixelsPerMeter);
		}
		Vector2 ToScreen(Vector3 position)
		{
			return canvasCenter + new Vector2((position.X - roomCenter.X) * pixelsPerMeter, (position.Z - roomCenter.Z) * pixelsPerMeter);
		}
	}

	private void UpdateCompanionControls(bool afterHost = false)
	{
		FarmingMode? mode = _ddHost?.Context?.FarmingPlan?.Mode;
		if (IsRunActive && !_configuration.Rotation.TryValidate(out string error))
		{
			StopForRotationError(error);
			return;
		}
		bool flag = Service.Condition[ConditionFlag.InCombat];
		_ddHost?.Context?.ObserveCombatState(flag);
        var mechanic = _encounters as DeepDungeon.Fsd.Dalamud.Encounter.EncounterMechanicHost;
        bool gazePause = mechanic?.GazeTurn != null;
        if (!afterHost && mechanic != null)
        {
            while (mechanic.Gaze.TryReadTrace(out var detail))
                _ddHost?.FloorController.RecordReplayEvent("dungeon-gaze", new
                {
                    mode = mode?.ToString(), emergency = _ddHost?.Context?.FarmingPlan?.EmergencyTakeover,
                    orbit = _ddHost?.FloorController.UsesOrbitOn(_currentDeepDungeonState.DungeonId, _currentDeepDungeonState.Floor),
                    detail
                });
            while (mechanic.UpperFloors.TryReadTrace(out var castTrace))
                _ddHost?.FloorController.RecordReplayEvent("floor-cast-safety", castTrace);
        }
        bool flag2 = MechanicExecutionState.ActionsBlocked;
		if (IsRunActive)
		{
			EncounterPlanningSnapshot encounter = _encounters.Read(0uL).Encounter;
			if ((object)encounter != null)
			{
				EncounterHintState hints = encounter.Hints;
				if ((object)hints != null && encounter.Territory == (ushort)Service.ClientState.TerritoryType && DateTime.UtcNow - encounter.CapturedAt <= TimeSpan.FromMilliseconds(500L))
				{
					flag2 |= !encounter.BossDead && hints.HoldFire;
					RunHost? ddHost = _ddHost;
					if (ddHost != null && ddHost.FloorController.UsesEncounterCoordination)
					{
						flag2 |= hints.ForceCancelCast || (hints.Mode == AIHints.SpecialMode.Pyretic && hints.ModeActive(DateTime.UtcNow));
					}
				}
			}
		}
		FsdRotationController rotationControl = _rotationControl;
		bool isRunActive = IsRunActive;
		ref DeepDungeonStateSnapshot currentDeepDungeonState = ref _currentDeepDungeonState;
		bool inCombat = flag;
		FsdRotationSettings rotation = _configuration.Rotation;
        var recovery=_ddHost?.Context?.Revival;
        bool recoveryScope=isRunActive && _ddHost?.Context is { EntryReadyForDuty:true, FarmingPlan:{ReusesSave:false},
            DutyCompletionObserved:false, DutyFailureObserved:false } && currentDeepDungeonState is
            {IsValid:true,IsInDuty:true,IsInDeepDungeonTerritory:true,IsTransitioning:false,FloorKind:DeepDungeonFloorKind.Mob};
        if (recovery!=null && recoveryScope && Service.LocalPlayer is {IsDead:true})
            recovery.Death(currentDeepDungeonState.DungeonId,currentDeepDungeonState.Floor);
        if (recoveryScope && !afterHost && _ddHost?.Context is { } group)
            group.Revival.BindParty(group.FarmingPlan,currentDeepDungeonState.DungeonId,
                currentDeepDungeonState.Floor,Service.LocalPlayer);
        bool pauseForRevival=recoveryScope && recovery?.Applies(currentDeepDungeonState.DungeonId,currentDeepDungeonState.Floor)==true
            && (recovery.PauseOutput || recovery.InParty &&
                recovery.BlockRotation(CombatTargetingHelpers.CombatActive(),EnemyChaseHelper.CountAggroedHostiles()));
        // The post-host pass pauses our rotation on the death edge. The
        // pre-host pass must not re-enable it before a reset has been checked.
        if (isRunActive && currentDeepDungeonState.FloorKind==DeepDungeonFloorKind.Boss &&
            _ddHost?.FloorController.BlockingBossReengage(currentDeepDungeonState.DungeonId,currentDeepDungeonState.Floor)==true &&
            (!flag || Service.LocalPlayer is { IsDead:true }))
            pauseForRevival=true;
        if (isRunActive && currentDeepDungeonState is { IsValid:true,IsInDuty:true,
                IsInDeepDungeonTerritory:true,IsTransitioning:false,FloorKind:DeepDungeonFloorKind.Boss } &&
            _ddHost?.Context is { EntryReadyForDuty:true } party &&
            party.PartyBoss.Update(party,currentDeepDungeonState.DungeonId,currentDeepDungeonState.Floor,
                flag,party.DutyCompletionObserved || party.DutyFailureObserved ||
                party.Duty.Floor==currentDeepDungeonState.Floor && party.Duty.PassageOpen))
            pauseForRevival=true;
		bool suppressOutput = flag2 || pauseForRevival;
        if (currentDeepDungeonState.FloorKind == DeepDungeonFloorKind.Boss && _ddHost?.Context is { } boss)
            suppressOutput |= boss.DutyCompletionObserved || boss.Duty.PassageOpen ||
                _encounters.Read(0uL).Encounter is { BossDead:true } ended && ended.Territory == (ushort)Service.ClientState.TerritoryType;
        if (afterHost && IsRunActive && _ddHost?.Context is { } ctx)
            ctx.CombatAssist.CheckBossStart(ctx, flag || suppressOutput || gazePause || currentDeepDungeonState.IsTransitioning ||
                !currentDeepDungeonState.IsValid || !currentDeepDungeonState.IsInDuty ||
                Service.LocalPlayer is not { IsDead:false }, ReadRotationState);
		long valueOrDefault = (_ddHost?.Context?.CombatPreparationSequence).GetValueOrDefault();
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		rotationControl.UpdateWithGaze(isRunActive, mode, in currentDeepDungeonState, inCombat, rotation, suppressOutput, valueOrDefault, localPlayer != null && !localPlayer.IsDead && !Service.Condition[ConditionFlag.BetweenAreas] && !Service.Condition[ConditionFlag.BetweenAreas51], gazePause, pauseForRevival);
        if (afterHost && isRunActive && _ddHost?.Context is { } activeContext)
            activeContext.CombatAssist.ApplyOutputRecovery(activeContext,rotationControl,currentDeepDungeonState,
                !flag || suppressOutput || gazePause || _ddHost.IsLeavingDuty ||
                _ddHost.FloorController.ForceMovementInteractionProtected);
        if (afterHost && gazePause && isRunActive) mechanic?.ObserveGazeAfterControls();
		if (IsRunActive)
		{
			FsdRotationProvider? failedProvider = _rotationControl.FailedProvider;
			if (failedProvider.HasValue)
			{
				FsdRotationProvider valueOrDefault2 = failedProvider.GetValueOrDefault();
				StopForRotationError(L10n.English ? $"Could not {(_rotationControl.DesiredEnabled ? "enable" : "disable")} {GetRotationProviderLabel(valueOrDefault2)}." : $"无法{(_rotationControl.DesiredEnabled ? "启用" : "关闭")}输出：{GetRotationProviderLabel(valueOrDefault2)}。");
			}
		}
	}

	private void StopForRotationError(string error)
	{
		_farmingError = error;
		Service.Log.Warning("[FSD.Rotation] Stopping FSD: " + error);
		_ddHost?.StopFsd("rotation-control-failure", new
		{
			error = error,
			provider = _configuration.Rotation.Provider.ToString(),
			desiredEnabled = _rotationControl.DesiredEnabled,
			state = _currentDeepDungeonState,
			playerAvailable = (Service.LocalPlayer != null),
			inCombat = Service.Condition[ConditionFlag.InCombat],
			betweenAreas = Service.Condition[ConditionFlag.BetweenAreas],
			betweenAreas51 = Service.Condition[ConditionFlag.BetweenAreas51]
		}, "StopForRotationError");
	}

	private void RecordRotationControl(FsdRotationControlEvent control)
	{
		try
		{
			IExposedPlugin exposedPlugin = Service.PluginInterface.InstalledPlugins.FirstOrDefault((IExposedPlugin plugin) => MatchesRotationProvider(control.Provider, plugin.InternalName));
			_ddHost?.FloorController.RecordReplayEvent("rotation-control", new
			{
				provider = control.Provider.ToString(),
				Enabled = control.Enabled,
				before = control.Before.ToString(),
				after = control.After.ToString(),
				Accepted = control.Accepted,
				Reason = control.Reason,
				DungeonId = control.DungeonId,
				Floor = control.Floor,
				plugin = exposedPlugin?.InternalName,
				version = exposedPlugin?.Version.ToString(),
				playerAvailable = (Service.LocalPlayer != null),
				job = Service.LocalPlayer?.ClassJob.RowId,
				inCombat = Service.Condition[ConditionFlag.InCombat],
				state = _currentDeepDungeonState
			});
		}
		catch (Exception ex)
		{
			try { Service.Log?.Debug("[FSD.Rotation] replay/plugin metadata unavailable: " + ex.Message); } catch { }
		}
	}

	private bool IsRotationProviderLoaded(FsdRotationProvider provider)
	{
		return provider switch
		{
			FsdRotationProvider.RotationSolverReborn => _rsrLoaded,
			FsdRotationProvider.WrathCombo => _wrathLoaded,
			FsdRotationProvider.PromeRotation => _promeLoaded,
			FsdRotationProvider.InsertNameHere3 => _inh3Loaded,
			FsdRotationProvider.AEAssist4 => _aeAssist4Loaded,
			_ => false
		};
	}

	private bool TryValidateStartupPreflight(out string error)
	{
		RefreshCompanions(force: true);
		string blockMessage = FsdStartupPolicy.PalantirBlockMessage(_palantirLoaded, _companionCheckFailed);
		if (blockMessage != null)
		{
			error = blockMessage;
			return false;
		}
		error = string.Empty;
		return true;
	}

	private string GetPalantirStartupBlockMessage()
	{
		return FsdStartupPolicy.PalantirBlockMessage(_palantirLoaded, _companionCheckFailed);
	}

	private bool TryValidateRotation(out string error, bool forceRefresh = false)
	{
		RefreshCompanions(force: forceRefresh);
		return TryValidateRotationCore(out error);
	}

	private bool TryValidateRotationCore(out string error)
	{
		FsdRotationSettings rotation = _configuration.Rotation;
		if (!rotation.TryValidate(out error))
		{
			return false;
		}
		if (rotation.Provider == FsdRotationProvider.Custom)
		{
			if (HasRegisteredCommand(rotation.CustomEnableCommand) && HasRegisteredCommand(rotation.CustomDisableCommand))
			{
				return true;
			}
			error = FsdStartupPolicy.RotationCustomUnavailable;
			return false;
		}
		string label = GetRotationProviderLabel(rotation.Provider);
		if (!IsRotationProviderLoaded(rotation.Provider))
		{
			error = FsdStartupPolicy.RotationMissingMessage(label);
			return false;
		}
		if (ReadRotationState(rotation.Provider) != FsdRotationState.Unavailable)
		{
			return true;
		}
		error = FsdStartupPolicy.RotationUnavailableMessage(label);
		return false;
	}

	private static bool HasRegisteredCommand(string command)
	{
		string text = command.Trim();
		int i;
		for (i = 0; i < text.Length && !char.IsWhiteSpace(text[i]); i++)
		{
		}
		return Service.CommandManager.Commands.ContainsKey(text.Substring(0, i));
	}

	private FsdRotationState ReadRotationState(FsdRotationProvider provider)
	{
		if (provider == FsdRotationProvider.Custom)
		{
			return FsdRotationState.Unknown;
		}
		try
		{
			ICallGateSubscriber<bool> callGateSubscriber;
			switch (provider)
			{
			case FsdRotationProvider.RotationSolverReborn:
				if (_rsrRotationMode == null)
				{
					_rsrRotationMode = Service.PluginInterface.GetIpcSubscriber<string, object>("RotationSolverReborn.ChangeOperatingMode");
				}
				if (!_rsrRotationMode.HasAction)
				{
					return FsdRotationState.Unavailable;
				}
				callGateSubscriber = _rsrRotationState ?? (_rsrRotationState = Service.PluginInterface.GetIpcSubscriber<bool>("RotationSolverReborn.AutorotationActive"));
				break;
			case FsdRotationProvider.WrathCombo:
				if (!Service.CommandManager.Commands.ContainsKey("/wrath"))
				{
					return FsdRotationState.Unavailable;
				}
				callGateSubscriber = _wrathRotationState ?? (_wrathRotationState = Service.PluginInterface.GetIpcSubscriber<bool>("WrathCombo.GetAutoRotationState"));
				break;
			case FsdRotationProvider.InsertNameHere3:
				return Service.CommandManager.Commands.ContainsKey("/inh3") ? FsdRotationState.Unknown : FsdRotationState.Unavailable;
			case FsdRotationProvider.AEAssist4:
				return Service.CommandManager.Commands.ContainsKey("/ae") ? FsdRotationState.Unknown : FsdRotationState.Unavailable;
			case FsdRotationProvider.PromeRotation:
				if (_promeRotationStart == null)
				{
					_promeRotationStart = Service.PluginInterface.GetIpcSubscriber<bool>("PromeRotation.IPC.Start");
				}
				if (_promeRotationStop == null)
				{
					_promeRotationStop = Service.PluginInterface.GetIpcSubscriber<bool>("PromeRotation.IPC.Stop");
				}
				if (!_promeRotationStart.HasFunction || !_promeRotationStop.HasFunction)
				{
					return FsdRotationState.Unavailable;
				}
				callGateSubscriber = _promeRotationState ?? (_promeRotationState = Service.PluginInterface.GetIpcSubscriber<bool>("PromeRotation.IPC.IsRunning"));
				break;
			default:
				return FsdRotationState.Unavailable;
			}
			return (!callGateSubscriber.HasFunction) ? FsdRotationState.Unknown : (callGateSubscriber.InvokeFunc() ? FsdRotationState.On : FsdRotationState.Off);
		}
		catch (Exception ex)
		{
			_ddHost?.FloorController.RecordReplayEvent("rotation-state-read-error", new
			{
				provider = provider.ToString(),
				error = ex.ToString(),
				state = _currentDeepDungeonState
			});
			Service.Log.Warning($"[FSD.Rotation] ReadRotationState provider={provider} error={ex}");
			return FsdRotationState.Unavailable;
		}
	}

	private bool SetRotationEnabled(FsdRotationProvider provider, bool enabled, string customCommand)
	{
		try
		{
			bool flag2;
			bool flag;
			switch (provider)
			{
			case FsdRotationProvider.RotationSolverReborn:
				(_rsrRotationMode ?? (_rsrRotationMode = Service.PluginInterface.GetIpcSubscriber<string, object>("RotationSolverReborn.ChangeOperatingMode"))).InvokeAction(enabled ? "Manual" : "Off");
				flag2 = true;
				break;
			case FsdRotationProvider.WrathCombo:
			case FsdRotationProvider.InsertNameHere3:
			case FsdRotationProvider.AEAssist4:
				flag = ProcessBuiltInRotationCommand(provider, enabled);
				goto IL_0106;
			case FsdRotationProvider.PromeRotation:
				flag = (enabled ? (_promeRotationStart ?? (_promeRotationStart = Service.PluginInterface.GetIpcSubscriber<bool>("PromeRotation.IPC.Start"))) : (_promeRotationStop ?? (_promeRotationStop = Service.PluginInterface.GetIpcSubscriber<bool>("PromeRotation.IPC.Stop")))).InvokeFunc();
				goto IL_0106;
			case FsdRotationProvider.Custom:
				flag = FsdRotationSettings.IsSingleSlashCommand(customCommand) && HasRegisteredCommand(customCommand) && Service.CommandManager.ProcessCommand(customCommand.Trim());
				goto IL_0106;
			default:
				{
					flag = false;
					goto IL_0106;
				}
				IL_0106:
				flag2 = flag;
				break;
			}
			if (flag2)
			{
				Service.Log.Info($"[FSD.Rotation] {(enabled ? "Enable" : "Disable")} request accepted for {provider}; stop will not restore output.");
			}
			else
			{
				LogRotationFailure(provider, "mode request was not accepted");
			}
			return flag2;
		}
		catch (Exception ex)
		{
			_ddHost?.FloorController.RecordReplayEvent("rotation-control-error", new
			{
				provider = provider.ToString(),
				enabled = enabled,
				error = ex.ToString(),
				state = _currentDeepDungeonState
			});
			LogRotationFailure(provider, ex.Message);
			return false;
		}
	}

	private static void LogRotationFailure(FsdRotationProvider provider, string error)
	{
		DateTime utcNow = DateTime.UtcNow;
		if (!(utcNow < RotationErrorRetryAt[(int)provider]))
		{
			RotationErrorRetryAt[(int)provider] = utcNow.AddSeconds(5.0);
			Service.Log.Warning($"[FSD.Rotation] Cannot set output for {provider}: {error}");
		}
	}

	public unsafe void DrawDeepDungeonDebugPanel()
	{
		using var colors = new GuideTheme.ColorScope();
		_showBgCollisionOverlay = false;
		try
		{
			if (!ImGui.CollapsingHeader(L10n.Text("调试面板", "Debug"), ImGuiTreeNodeFlags.DefaultOpen))
			{
				return;
			}
			ImGui.Indent();
			DrawPilgrimsDebugStarts();
			if (!DeepDungeonHelper.IsInDeepDungeon())
			{
				ImGui.TextColored(GuideTheme.MutedText, L10n.Text("当前不在深宫/独立副本", "Outside dungeon/instance"));
				ImGui.Unindent();
				ImGui.Separator();
				return;
			}
			EventFramework* ptr = EventFramework.Instance();
			if (ptr == null)
			{
				ImGui.TextColored(GuideTheme.ErrorText, L10n.Text("EventFramework 为空", "Null EventFramework"));
				ImGui.Unindent();
				ImGui.Separator();
				return;
			}
			InstanceContentDeepDungeon* instanceContentDeepDungeon = ptr->GetInstanceContentDeepDungeon();
			if (instanceContentDeepDungeon == null)
			{
				ImGui.TextColored(GuideTheme.WarningText, L10n.Text("未检测到深宫导演 (DeepDungeon director)", "No DeepDungeon director"));
				ImGui.Unindent();
				ImGui.Separator();
				return;
			}
			ImU8String text = new ImU8String(20, 3);
			text.AppendLiteral(L10n.Text("层数: ", "Floor: "));
			text.AppendFormatted(instanceContentDeepDungeon->Floor);
			text.AppendLiteral(L10n.Text("    回归: ", "    Return: "));
			text.AppendFormatted(instanceContentDeepDungeon->ReturnProgress);
			text.AppendLiteral(L10n.Text("    通路: ", "    Passage: "));
			text.AppendFormatted(instanceContentDeepDungeon->PassageProgress);
			ImGui.Text(text);
			ImU8String text2 = new ImU8String(22, 3);
			text2.AppendLiteral(L10n.Text("武器: ", "Arm: "));
			text2.AppendFormatted(instanceContentDeepDungeon->WeaponLevel);
			text2.AppendLiteral(L10n.Text("    防具: ", "    Armor: "));
			text2.AppendFormatted(instanceContentDeepDungeon->ArmorLevel);
			text2.AppendLiteral(L10n.Text("    同步装等: ", "    Synced iLvl: "));
			text2.AppendFormatted(instanceContentDeepDungeon->SyncedGearLevel);
			ImGui.Text(text2);
			ImU8String text3 = new ImU8String(21, 3);
			text3.AppendLiteral(L10n.Text("藏宝: ", "Hoard: "));
			text3.AppendFormatted(instanceContentDeepDungeon->HoardCount);
			text3.AppendLiteral(L10n.Text("    机关(当前/下一层): ", "    Traps (current/next): "));
			text3.AppendFormatted(instanceContentDeepDungeon->DeepDungeonGimmickEffectIdCurrent);
			text3.AppendLiteral("/");
			text3.AppendFormatted(instanceContentDeepDungeon->DeepDungeonGimmickEffectIdNext);
			ImGui.Text(text3);
			ImU8String text4 = new ImU8String(30, 4);
			text4.AppendLiteral(L10n.Text("状态: ", "Status: "));
			text4.AppendFormatted(instanceContentDeepDungeon->DeepDungeonStatusId);
			text4.AppendLiteral(L10n.Text("    禁止: ", "    Restrictions: "));
			text4.AppendFormatted(instanceContentDeepDungeon->DeepDungeonBanId);
			text4.AppendLiteral(L10n.Text("    危险: ", "    Danger: "));
			text4.AppendFormatted(instanceContentDeepDungeon->DeepDungeonDangerId);
			text4.AppendLiteral(L10n.Text("    地城ID: ", "    Dungeon ID: "));
			text4.AppendFormatted(instanceContentDeepDungeon->DeepDungeonId);
			ImGui.Text(text4);
			ImU8String text5 = new ImU8String(25, 3);
			text5.AppendLiteral(L10n.Text("版面: ", "Layout: "));
			text5.AppendFormatted(instanceContentDeepDungeon->ActiveLayoutIndex);
			text5.AppendLiteral(L10n.Text("    布局初始化: ", "    Ready: "));
			text5.AppendFormatted(instanceContentDeepDungeon->LayoutInitializationType);
			text5.AppendLiteral(L10n.Text("    奖励物品: ", "    Reward: "));
			text5.AppendFormatted(instanceContentDeepDungeon->BonusLootItemId);
			ImGui.Text(text5);
			_bgCollisionDebug.DrawConfigUi();
			_showBgCollisionOverlay = _configuration.NecromancerShowBgCollisionOverlay;
			ImGui.Separator();
			try
			{
				if (instanceContentDeepDungeon->HasTimer())
				{
					int currentTimestamp = (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
					int timeRemaining = instanceContentDeepDungeon->GetTimeRemaining(currentTimestamp);
					uint contentTimeMax = instanceContentDeepDungeon->GetContentTimeMax();
					ImU8String text6 = new ImU8String(12, 2);
					text6.AppendLiteral(L10n.Text("计时: ", "Time: "));
					text6.AppendFormatted(timeRemaining);
					text6.AppendLiteral(L10n.Text("s / 上限 ", "s / limit "));
					text6.AppendFormatted(contentTimeMax);
					text6.AppendLiteral("s");
					ImGui.Text(text6);
				}
			}
			catch
			{
			}
			if (ImGui.CollapsingHeader(L10n.Text("队伍/房间", "Party / Rooms")))
			{
				Span<InstanceContentDeepDungeon.DeepDungeonPartyInfo> party = instanceContentDeepDungeon->Party;
				for (int i = 0; i < party.Length; i++)
				{
					InstanceContentDeepDungeon.DeepDungeonPartyInfo deepDungeonPartyInfo = party[i];
					ImU8String text7 = new ImU8String(18, 3);
					text7.AppendLiteral("[");
					text7.AppendFormatted(i);
					text7.AppendLiteral("] EntityId=0x");
					text7.AppendFormatted(deepDungeonPartyInfo.EntityId, "X8");
					text7.AppendLiteral(L10n.Text(" 房间=", " Room="));
					text7.AppendFormatted(deepDungeonPartyInfo.RoomIndex);
					ImGui.Text(text7);
				}
			}
			if (ImGui.CollapsingHeader(L10n.Text("道具 (风水/魔土) 与 魔石/仿生体", "Pomanders, protomanders, magicite and demiclones")))
			{
				Span<InstanceContentDeepDungeon.DeepDungeonItemInfo> items = instanceContentDeepDungeon->Items;
				Lumina.Excel.Sheets.DeepDungeon? deepDungeon = null;
				try
				{
					deepDungeon = Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.DeepDungeon>()?.GetRow(instanceContentDeepDungeon->DeepDungeonId);
				}
				catch
				{
				}
				for (int j = 0; j < items.Length; j++)
				{
					InstanceContentDeepDungeon.DeepDungeonItemInfo deepDungeonItemInfo = items[j];
					string value = (L10n.English ? $"Pomander slot {j}" : L10n.Chinese($"魔陶器槽位 {j}"));
					if (deepDungeon.HasValue && j < deepDungeon.Value.PomanderSlot.Count)
					{
						try
						{
							DeepDungeonItem? valueNullable = deepDungeon.Value.PomanderSlot[j].ValueNullable;
							value = ((!valueNullable.HasValue) ? GetPomanderDisplayName(deepDungeon.Value.PomanderSlot[j].RowId) : valueNullable.Value.Name.ToString());
						}
						catch
						{
							value = GetPomanderDisplayName(deepDungeon.Value.PomanderSlot[j].RowId);
						}
					}
					ImU8String text8 = new ImU8String(25, 6);
					text8.AppendLiteral("[");
					text8.AppendFormatted(j);
					text8.AppendLiteral("] ");
					text8.AppendFormatted(value);
					text8.AppendLiteral(L10n.Text("  数量=", "  Count="));
					text8.AppendFormatted(deepDungeonItemInfo.Count);
					text8.AppendLiteral(L10n.Text("  标志=0x", "  Flags=0x"));
					text8.AppendFormatted(deepDungeonItemInfo.Flags, "X2");
					text8.AppendLiteral(L10n.Text("  可用=", "  Available="));
					text8.AppendFormatted(deepDungeonItemInfo.IsUsable);
					text8.AppendLiteral(L10n.Text("  启用=", "  Active="));
					text8.AppendFormatted(deepDungeonItemInfo.IsActive);
					ImGui.Text(text8);
					ImGui.SameLine();
					ImGui.BeginDisabled(!deepDungeonItemInfo.IsUsable || deepDungeonItemInfo.Count <= 0);
					ImU8String label = new ImU8String(7, 1);
					label.AppendLiteral(L10n.Text("使用##pom", "Use##pom"));
					label.AppendFormatted(j);
					if (ImGui.Button(label))
					{
						FsdItemExecutor.UsePomander(instanceContentDeepDungeon, (uint)j);
					}
					ImGui.EndDisabled();
				}
				Span<byte> magicite = instanceContentDeepDungeon->Magicite;
				for (int k = 0; k < magicite.Length; k++)
				{
					ImU8String text9 = new ImU8String(11, 2);
					text9.AppendLiteral(L10n.Text("魔石/仿生体 槽 ", "Magicite/demiclone slot "));
					text9.AppendFormatted(k);
					text9.AppendLiteral(": ");
					text9.AppendFormatted(magicite[k]);
					ImGui.Text(text9);
					ImGui.SameLine();
					ImGui.BeginDisabled(magicite[k] == 0);
					ImU8String label2 = new ImU8String(9, 1);
					label2.AppendLiteral(L10n.Text("使用##stone", "Use##stone"));
					label2.AppendFormatted(k);
					if (ImGui.Button(label2))
					{
						FsdItemExecutor.UseStone(instanceContentDeepDungeon, (uint)k);
					}
					ImGui.EndDisabled();
				}
			}
			if (ImGui.CollapsingHeader(L10n.Text("宝箱", "Coffers")))
			{
				Span<InstanceContentDeepDungeon.DeepDungeonChestInfo> chests = instanceContentDeepDungeon->Chests;
				for (int l = 0; l < chests.Length; l++)
				{
					InstanceContentDeepDungeon.DeepDungeonChestInfo deepDungeonChestInfo = chests[l];
					ImU8String text10 = new ImU8String(10, 3);
					text10.AppendLiteral("[");
					text10.AppendFormatted(l);
					text10.AppendLiteral(L10n.Text("] 类型=", "] Type="));
					text10.AppendFormatted(deepDungeonChestInfo.ChestType);
					text10.AppendLiteral(L10n.Text(" 房间=", " Room="));
					text10.AppendFormatted(deepDungeonChestInfo.RoomIndex);
					ImGui.Text(text10);
				}
			}
			if (ImGui.CollapsingHeader(L10n.Text("地图", "Map")))
			{
				DrawDeepDungeonMiniMap(instanceContentDeepDungeon);
				try
				{
					FloorWorkDebugSnapshot floorWorkDebugSnapshot = _ddHost?.FloorController.GetDebugSnapshot();
					if (floorWorkDebugSnapshot != null && ImGui.CollapsingHeader(L10n.Text("楼层规划调试", "Floor planner")))
					{
						_ = Service.LocalPlayer?.Position;
						ImU8String text11 = new ImU8String(11, 2);
						text11.AppendLiteral(L10n.Text("阶段: ", "Stage: "));
						text11.AppendFormatted(floorWorkDebugSnapshot.Phase);
						text11.AppendLiteral(L10n.Text(" | 任务: ", " / Task: "));
						text11.AppendFormatted(floorWorkDebugSnapshot.TaskPhase);
						ImGui.Text(text11);
						ImU8String text12 = new ImU8String(4, 1);
						text12.AppendLiteral(L10n.Text("状态: ", "Status: "));
						text12.AppendFormatted(floorWorkDebugSnapshot.Status);
						ImGui.Text(text12);
						ImU8String text13 = new ImU8String(11, 1);
						text13.AppendLiteral(L10n.Text("埋藏的宝藏数量: ", "Hoards: "));
						text13.AppendFormatted(floorWorkDebugSnapshot.HoardCount);
						text13.AppendLiteral("/5");
						ImGui.Text(text13);
						ImGui.Separator();
						if (floorWorkDebugSnapshot.RoomPath != null && floorWorkDebugSnapshot.RoomPath.Count > 0)
						{
							ImGui.TextDisabled(L10n.Text("房间访问顺序:", "Visit order:"));
							ImGui.Indent();
							for (int m = 0; m < floorWorkDebugSnapshot.RoomPath.Count; m++)
							{
								int num = floorWorkDebugSnapshot.RoomPath[m];
								bool flag = floorWorkDebugSnapshot.CompletedRooms.Contains(num);
								bool flag2 = m == floorWorkDebugSnapshot.CurrentRoomIdx;
								if (flag)
								{
									Vector4 col = GuideTheme.MutedText;
									ImU8String text14 = new ImU8String(5, 1);
									text14.AppendLiteral(L10n.Text("✓ 房间 ", "✓ Room "));
									text14.AppendFormatted(num);
									ImGui.TextColored(in col, text14);
								}
								else if (flag2)
								{
									Vector4 col = GuideTheme.SuccessText;
									ImU8String text15 = new ImU8String(9, 1);
									text15.AppendLiteral(L10n.Text("→ 房间 ", "→ Room "));
									text15.AppendFormatted(num);
									text15.AppendLiteral(L10n.Text("（当前）", " (current)"));
									ImGui.TextColored(in col, text15);
								}
								else
								{
									ImU8String text16 = new ImU8String(5, 1);
									text16.AppendLiteral(L10n.Text("  房间 ", "  Room "));
									text16.AppendFormatted(num);
									ImGui.Text(text16);
								}
							}
							ImGui.Unindent();
						}
						else
						{
							ImGui.TextDisabled(L10n.Text("（尚无房间路径）", "(No room path)"));
						}
						ImGui.Separator();
						int value2 = ((floorWorkDebugSnapshot.CompletedRooms != null) ? floorWorkDebugSnapshot.CompletedRooms.Count : 0);
						int value3 = ((floorWorkDebugSnapshot.RoomPath != null) ? floorWorkDebugSnapshot.RoomPath.Count : 0);
						ImU8String text17 = new ImU8String(13, 2);
						text17.AppendLiteral(L10n.Text("进度: 已完成 ", "Completed "));
						text17.AppendFormatted(value2);
						text17.AppendLiteral("/");
						text17.AppendFormatted(value3);
						text17.AppendLiteral(L10n.Text(" 个房间", " rooms"));
						ImGui.Text(text17);
					}
				}
				catch
				{
				}
			}
			DrawDeepDungeonOverlayToggles();
			ImGui.Unindent();
			ImGui.Separator();
		}
		catch (Exception ex)
		{
			Vector4 col = GuideTheme.ErrorText;
			ImU8String text18 = new ImU8String(22, 1);
			text18.AppendLiteral(L10n.Text("DeepDungeon Debug 错误: ", "DeepDungeon debug error: "));
			text18.AppendFormatted(ex.Message);
			ImGui.TextColored(in col, text18);
		}
	}

	private static string FormatSprintStatus(uint statusId)
	{
		string name = GetSprintStatusName(statusId);
		return string.IsNullOrWhiteSpace(name) ? statusId.ToString(System.Globalization.CultureInfo.InvariantCulture) : $"{statusId} {name}";
	}

	private static string GetSprintStatusName(uint statusId)
	{
		try
		{
			var row = Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Status>().GetRowOrDefault(statusId);
			if (row.HasValue)
			{
				string name = row.Value.Name.ToString();
				if (!string.IsNullOrWhiteSpace(name))
				{
					return name;
				}
			}
		}
		catch
		{
		}
		return string.Empty;
	}

	private void DrawDeepDungeonOverlayToggles()
	{
		ImGui.Spacing();
		if (ImGui.CollapsingHeader(L10n.Text("叠加显示控制", "Overlay controls"), ImGuiTreeNodeFlags.DefaultOpen))
		{
			ImGui.Indent();
			DrawOverlayToggleCheckbox(L10n.Text("房间中心（世界）", "Room centers"), _configuration.NecromancerShowRoomCenterOverlay, (bool v) =>
			{
				_configuration.NecromancerShowRoomCenterOverlay = v;
			}, L10n.Text("控制是否在 3D 世界中显示已发现房间中心的绿色十字。", "Mark discovered room centers with green crosses."));
			DrawOverlayToggleCheckbox(L10n.Text("陷阱（世界）", "Traps"), _configuration.NecromancerShowTrapOverlay, (bool v) =>
			{
				_configuration.NecromancerShowTrapOverlay = v;
			}, L10n.Text("控制是否在世界叠加层中显示 Palantir 陷阱标记。", "Show Palantir traps in the world."));
			DrawOverlayToggleCheckbox(L10n.Text("自动导航房间路径（世界）", "Room routes"), _configuration.NecromancerShowRoomPathOverlay, (bool v) =>
			{
				_configuration.NecromancerShowRoomPathOverlay = v;
			}, L10n.Text("控制是否显示顺序自动导航的路径线和房间指示器。", "Show routes and room indicators."));
			DrawOverlayToggleCheckbox(L10n.Text("背景碰撞调试（世界）", "Collision debug"), _configuration.NecromancerShowBgCollisionOverlay, (bool v) =>
			{
				_configuration.NecromancerShowBgCollisionOverlay = v;
			}, L10n.Text("控制是否显示背景碰撞调试图形。", "Draw collision geometry."));
			ImGui.Unindent();
		}
	}

	private void DrawOverlayToggleCheckbox(string label, bool currentValue, Action<bool> setter, string hint)
	{
		bool v = currentValue;
		ImGui.BeginDisabled(ProgressionPauseLocked);
		if (ImGui.Checkbox(label, ref v))
		{
			setter(v);
			_configuration.Save();
		}
		ImGui.EndDisabled();
		if (!string.IsNullOrEmpty(hint))
		{
			UiHelpers.DrawGrayTipText(hint);
		}
	}

	private unsafe void DrawDeepDungeonMiniMap(InstanceContentDeepDungeon* deepDungeon)
	{
		DrawDeepDungeonMiniMap(deepDungeon, showActions: true);
	}

	private static void DrawFloorWorkOverlay(IReadOnlyList<ObjectiveSite> work)
	{
		Vector3? vector = null;
		for (int i = 0; i < work.Count; i++)
		{
			ObjectiveSite objectiveSite = work[i];
			Vector3 position = objectiveSite.Position;
			if (float.IsFinite(position.X) && float.IsFinite(position.Y) && float.IsFinite(position.Z))
			{
				uint colorU = ImGui.GetColorU32((i == 0) ? new Vector4(0.2f, 0.85f, 1f, 0.95f) : new Vector4(1f, 0.78f, 0.35f, 0.75f));
				if (vector.HasValue)
				{
					Vector3 valueOrDefault = vector.GetValueOrDefault();
					WorldDrawHelper.DrawWorldLine(valueOrDefault, position, colorU);
				}
				WorldDrawHelper.DrawWorldText(position + new Vector3(0f, 0.35f, 0f), colorU, $"{i + 1} {objectiveSite.Kind}");
				vector = position;
			}
		}
	}

	private unsafe bool TryNavigateWithRoomFallback(InstanceContentDeepDungeon* dd, int playerRoom, int targetRoom, Vector3 finalDest)
	{
		if (VNav.SimpleMove.PathfindAndMoveTo(finalDest))
		{
			return true;
		}
		if (dd == null || playerRoom < 0 || targetRoom < 0)
		{
			return false;
		}
		if (Service.LocalPlayer == null)
		{
			return false;
		}
		ProgressiveRoomNavigator progressiveRoomNavigator = new ProgressiveRoomNavigator();
		progressiveRoomNavigator.Configure(dd, playerRoom, targetRoom, finalDest);
		Vector3 fallbackDestination;
		while (progressiveRoomNavigator.IsActive && progressiveRoomNavigator.TryHandleFailure(dd, playerRoom, out fallbackDestination))
		{
			if (VNav.SimpleMove.PathfindAndMoveTo(fallbackDestination))
			{
				Service.Log.Info("[Necromancer] Click navigation fallback via " + progressiveRoomNavigator.StageLabel);
				return true;
			}
		}
		Service.Log.Warning("[Necromancer] Unable to route to requested room (manual click)");
		return false;
	}

	private static void DrawPlayerArrow(ImDrawListPtr drawList, Vector2 center, float rotationRadians, uint fillColor)
	{
		Vector2 value = new Vector2(0f, -10f);
		Vector2 value2 = new Vector2(-6f, 6f);
		Vector2 value3 = new Vector2(6f, 6f);
		float cos = MathF.Cos(rotationRadians);
		float sin = MathF.Sin(rotationRadians);
		drawList.AddTriangleFilled(Rotate(value), Rotate(value2), Rotate(value3), fillColor);
		drawList.AddTriangle(Rotate(value), Rotate(value2), Rotate(value3), ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 1f)), 1f);
		Vector2 Rotate(Vector2 vector)
		{
			return new Vector2(center.X + vector.X * cos - vector.Y * sin, center.Y + vector.X * sin + vector.Y * cos);
		}
	}

	private unsafe void DrawRealWorldCenterMapPanel(InstanceContentDeepDungeon* dd)
	{
		FloorMapKey? floorMapKey = FloorMapKey.For(dd);
		FloorMap floorMap;
		if (floorMapKey.HasValue)
		{
			FloorMapKey valueOrDefault = floorMapKey.GetValueOrDefault();
			floorMap = FloorMap.Get(valueOrDefault, 0);
			if (floorMap == null)
			{
				ImGui.TextWrapped(FloorMap.Error);
				return;
			}
			if (_displayedMapFloor == dd->Floor)
			{
				NavBitmap? displayedMap = _displayedMap;
				if (displayedMap != null && displayedMap.Matches(valueOrDefault, dd))
				{
					goto IL_0153;
				}
			}
			_displayedMapFloor = dd->Floor;
			_displayedMap = NavBitmap.Create(floorMap, dd);
			_floorMapStrips.Clear();
			int num = Math.Max(1, Math.Max(floorMap.Width, floorMap.Height) / 240);
			for (int i = 0; i < floorMap.Height; i += num)
			{
				int num2 = -1;
				for (int j = 0; j < floorMap.Width + num; j += num)
				{
					if (_displayedMap.IsFree(j, i))
					{
						if (num2 < 0)
						{
							num2 = j;
						}
					}
					else if (num2 >= 0)
					{
						_floorMapStrips.Add((new Vector2(num2, i), new Vector2(Math.Min(j, floorMap.Width), Math.Min(i + num, floorMap.Height))));
						num2 = -1;
					}
				}
			}
			goto IL_0153;
		}
		ImGui.TextUnformatted(L10n.Text("Boss 场地使用 BMR 机制地图", "Use BMR arena maps for bosses"));
		return;
		IL_0153:
		Vector2 cursorScreenPos = ImGui.GetCursorScreenPos();
		float num3 = 240f * ImGuiHelpers.GlobalScale / (float)Math.Max(floorMap.Width, floorMap.Height);
		Vector2 vector = num3 * new Vector2(floorMap.Width, floorMap.Height);
		ImDrawListPtr windowDrawList = ImGui.GetWindowDrawList();
		windowDrawList.AddRectFilled(cursorScreenPos, cursorScreenPos + vector, 4281608473u);
		foreach (var floorMapStrip in _floorMapStrips)
		{
			windowDrawList.AddRectFilled(cursorScreenPos + floorMapStrip.Start * num3, cursorScreenPos + floorMapStrip.End * num3, 4290564989u);
		}
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer != null && _displayedMap.ContainsWorld(localPlayer.Position))
		{
			var (num4, num5) = _displayedMap.WorldToGrid(localPlayer.Position);
			windowDrawList.AddCircleFilled(cursorScreenPos + new Vector2((float)num4 + 0.5f, (float)num5 + 0.5f) * num3, 3f * ImGuiHelpers.GlobalScale, 4283457791u);
		}
		ImGui.Dummy(vector);
		ImU8String text = new ImU8String(13, 2);
		text.AppendLiteral(L10n.Text("第 ", "Floor "));
		text.AppendFormatted(dd->Floor);
		text.AppendLiteral(L10n.Text(" 层 · 封闭碰撞盒 ", " · Barriers "));
		text.AppendFormatted(_displayedMap.ClosedBoxes);
		ImGui.TextDisabled(text);
	}

	private unsafe static int GetLocalPlayerRoomIndex(InstanceContentDeepDungeon* deepDungeon)
	{
		return RoomGraph.GetLocalPlayerRoomIndex(deepDungeon);
	}

	private unsafe static bool IsRoomReachable(InstanceContentDeepDungeon* deepDungeon, int fromRoom, int toRoom)
	{
		return RoomGraph.IsRoomReachable(deepDungeon, fromRoom, toRoom);
	}

	private unsafe void BeginPassageFollowup(InstanceContentDeepDungeon* deepDungeon, int passageRoomIndex)
	{
		if (deepDungeon != null)
		{
			_pendingPassageFollowup = true;
			_pendingPassageDungeonId = deepDungeon->DeepDungeonId;
			_pendingPassageFloor = deepDungeon->Floor;
			_pendingPassageRoomIndex = passageRoomIndex;
			_pendingPassageRetryAt = DateTime.UtcNow.AddMilliseconds(500.0);
			_pendingPassageTimeout = DateTime.UtcNow.AddSeconds(12.0);
		}
	}

	private void ClearPendingPassageFollowup()
	{
		_pendingPassageFollowup = false;
		_pendingPassageRoomIndex = -1;
		_pendingPassageRetryAt = DateTime.MinValue;
		_pendingPassageTimeout = DateTime.MinValue;
	}

	private unsafe void ProcessPendingPassageFollowup()
	{
		if (!_pendingPassageFollowup)
		{
			return;
		}
		if (!_currentInDeepDungeon)
		{
			ClearPendingPassageFollowup();
			return;
		}
		DateTime utcNow = DateTime.UtcNow;
		if (_pendingPassageTimeout != DateTime.MinValue && utcNow >= _pendingPassageTimeout)
		{
			ClearPendingPassageFollowup();
		}
		else
		{
			if (utcNow < _pendingPassageRetryAt)
			{
				return;
			}
			EventFramework* ptr = EventFramework.Instance();
			InstanceContentDeepDungeon* ptr2 = ((ptr != null) ? ptr->GetInstanceContentDeepDungeon() : null);
			if (ptr2 == null || ptr2->DeepDungeonId != _pendingPassageDungeonId || ptr2->Floor != _pendingPassageFloor)
			{
				ClearPendingPassageFollowup();
				return;
			}
			_pendingPassageRetryAt = utcNow.AddSeconds(0.75);
			if (PassageLocator.TryResolveRequestedRoom(ptr2, _pendingPassageRoomIndex, out var destination, out var usedActor) && usedActor && VNav.SimpleMove.PathfindAndMoveTo(destination))
			{
				Service.Log.Info("[Necromancer] Passage已显示，已更新导航至出口。");
				ClearPendingPassageFollowup();
			}
		}
	}

	private static void TryInvokePalantirFetch()
	{
		try
		{
			PalantirData.OnEnterDeepDungeon();
		}
		catch (Exception value)
		{
			TwTrace.Emit("tw-dependency",new { palantir="read-error",error=value.GetType().Name },"palantir","read-error",true);
            Service.Log.Error($"[FsdEngine] Palantir fetch failed: {value}");
		}
	}

	private static (bool failed, bool hasLocal) GetPalantirStatus()
	{
		try
		{
			bool lastFetchFailedForCurrentTerritory = PalantirData.LastFetchFailedForCurrentTerritory;
			bool hasMarkersForCurrentTerritory = PalantirData.HasMarkersForCurrentTerritory;
			return (failed: lastFetchFailedForCurrentTerritory, hasLocal: hasMarkersForCurrentTerritory);
		}
		catch
		{
			return (failed: false, hasLocal: false);
		}
	}

	public void StartFullSelfDelvingPTChest()
	{
		try
		{
			FsdFarmingRequest request = new FsdFarmingRequest(FarmingMode.Hoard, SaveUse.Create, 31, 1, Infinite: false, new FarmingTargets(_configuration.NecromancerAutoBandedFarmEnabled, _configuration.NecromancerAutoOpenGoldChest, _configuration.NecromancerAutoOpenSilverChest, _configuration.NecromancerAutoOpenBronzeChest));
			if (TryStartFarming(request, out string error))
			{
				Service.Log.Info("[Necromancer] FullSelfDelving started: PT chest (banded only)");
			}
			else
			{
				Service.Log.Warning("[Necromancer] FullSelfDelving start rejected: " + error);
			}
		}
		catch (Exception value)
		{
			Service.Log.Error($"[Necromancer] StartFullSelfDelvingPTChest failed: {value}");
		}
	}

	public void StopFullSelfDelving()
	{
		try
		{
			if (_ddHost?.ActiveFarming?.Session is { } stoppingSession && (stoppingSession.PauseHoard != null || stoppingSession.PersistPause != null))
			{
				stoppingSession.PauseHoard = null;
				stoppingSession.PersistPause = null;
			}
			VNav.Path.Stop();
			_ddHost?.StopFsd("requested", null, "StopFullSelfDelving");
			_lastRunCompleted = false;
			if (!_currentInDeepDungeon)
			{
				try
				{
					_ddHost?.Dispose();
				}
				catch
				{
				}
				_ddHost = null;
			}
			Service.Log.Info("[Necromancer] FullSelfDelving stopped");
		}
		catch (Exception value)
		{
			Service.Log.Error($"[Necromancer] StopFullSelfDelving failed: {value}");
		}
	}

	private static string GetPomanderDisplayName(uint pomanderId)
	{
		return pomanderId switch
		{
			1u => L10n.Text("安全", "Safety"),
			2u => L10n.Text("视野", "Sight"),
			3u => L10n.Text("强化自身", "Strength"),
			4u => L10n.Text("钢铁", "Steel"),
			5u => L10n.Text("宝箱增多", "Affluence"),
			6u => L10n.Text("敌人减少", "Flight"),
			7u => L10n.Text("敌人变化", "Alteration"),
			8u => L10n.Text("解咒", "Purity"),
			9u => L10n.Text("运气", "Fortune"),
			10u => L10n.Text("魔陶器：形态变化", "Pomander of Witching"),
			11u => L10n.Text("解除", "Serenity"),
			12u => L10n.Text("愤怒", "Rage"),
			13u => L10n.Text("梦魔", "Lust"),
			14u => L10n.Text("感知宝藏", "Intuition"),
			15u => L10n.Text("重生", "Raising"),
			16u => L10n.Text("解除石化", "Resolution"),
			17u => L10n.Text("弱化", "Frailty"),
			18u => L10n.Text("隐身", "Concealment"),
			19u => L10n.Text("石化", "Petrification"),
			20u => L10n.Text("迟缓原型魔陶器", "Protomander of Lethargy"),
			21u => L10n.Text("风暴原型魔陶器", "Protomander of Storms"),
			22u => L10n.Text("恐惧原型魔陶器", "Protomander of Dread"),
			23u => L10n.Text("安全原型魔陶器", "Protomander of Safety"),
			24u => L10n.Text("视野原型魔陶器", "Protomander of Sight"),
			25u => L10n.Text("强化自身原型魔陶器", "Protomander of Strength"),
			26u => L10n.Text("钢铁原型魔陶器", "Protomander of Steel"),
			27u => L10n.Text("宝箱增多原型魔陶器", "Protomander of Affluence"),
			28u => L10n.Text("敌人减少原型魔陶器", "Protomander of Flight"),
			29u => L10n.Text("敌人变化原型魔陶器", "Protomander of Alteration"),
			30u => L10n.Text("解咒原型魔陶器", "Protomander of Purity"),
			31u => L10n.Text("运气原型魔陶器", "Protomander of Fortune"),
			32u => L10n.Text("魔科学器：形态变化", "Protomander of Witching"),
			33u => L10n.Text("解除原型魔陶器", "Protomander of Serenity"),
			34u => L10n.Text("感知宝藏原型魔陶器", "Protomander of Intuition"),
			35u => L10n.Text("重生原型魔陶器", "Protomander of Raising"),
			36u => L10n.Text("敏捷", "Haste"),
			37u => L10n.Text("净化", "Purification"),
			38u => L10n.Text("奉献", "Devotion"),
			_ => (L10n.English ? $"Pomander #{pomanderId}" : L10n.Chinese($"魔陶器 #{pomanderId}")),
		};
	}

	private PomanderVisual[] GetPomanderVisuals(uint deepDungeonId)
	{
		if (deepDungeonId != 0 && _pomanderVisualCache.TryGetValue(deepDungeonId, out PomanderVisual[] value) && value.Length != 0)
		{
			return value;
		}
		PomanderVisual[] array;
		try
		{
			if (deepDungeonId == 0)
			{
				return CreateFallbackPomanderVisuals();
			}
			Lumina.Excel.Sheets.DeepDungeon? deepDungeon = Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.DeepDungeon>()?.GetRow(deepDungeonId);
			if (deepDungeon.HasValue)
			{
				Lumina.Excel.Sheets.DeepDungeon value2 = deepDungeon.Value;
				int count = value2.PomanderSlot.Count;
				array = new PomanderVisual[count];
				for (int i = 0; i < count; i++)
				{
					uint rowId = value2.PomanderSlot[i].RowId;
					_ = (L10n.English ? $"Pomander slot {i + 1}" : L10n.Chinese($"魔陶器槽位 {i + 1}"));
					uint iconId = 0u;
					string name;
					try
					{
						DeepDungeonItem? valueNullable = value2.PomanderSlot[i].ValueNullable;
						if (valueNullable.HasValue)
						{
							name = valueNullable.Value.Name.ToString();
							iconId = valueNullable.Value.Icon;
						}
						else
						{
							ItemInfo orRegister = ItemManager.GetOrRegister(rowId);
							if (orRegister.IsValid)
							{
								name = orRegister.Name;
								iconId = orRegister.Icon;
							}
							else
							{
								name = GetPomanderDisplayName(rowId);
							}
						}
					}
					catch
					{
						name = GetPomanderDisplayName(rowId);
					}
					bool isValid = rowId != 0;
					array[i] = new PomanderVisual(rowId, name, iconId, isValid);
				}
			}
			else
			{
				array = CreateFallbackPomanderVisuals();
			}
		}
		catch (ArgumentOutOfRangeException)
		{
			array = CreateFallbackPomanderVisuals();
		}
		catch (Exception value3)
		{
			Service.Log.Error($"[Necromancer] Failed to fetch pomander metadata: {value3}");
			array = CreateFallbackPomanderVisuals();
		}
		if (deepDungeonId != 0)
		{
			_pomanderVisualCache[deepDungeonId] = array;
		}
		return array;
	}

	private MagiciteVisual[] GetMagiciteVisuals(uint deepDungeonId)
	{
		if (deepDungeonId != 0 && _magiciteVisualCache.TryGetValue(deepDungeonId, out MagiciteVisual[] value))
		{
			return value;
		}
		MagiciteVisual[] array = Array.Empty<MagiciteVisual>();
		try
		{
			if (deepDungeonId == 0)
			{
				return array;
			}
			Lumina.Excel.Sheets.DeepDungeon? deepDungeon = Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.DeepDungeon>()?.GetRow(deepDungeonId);
			if (!deepDungeon.HasValue)
			{
				throw new InvalidDataException($"DeepDungeon row {deepDungeonId} is unavailable.");
			}
			byte deepDungeonType = deepDungeon.Value.DeepDungeonType;
			Collection<RowRef> magiciteSlot = deepDungeon.Value.MagiciteSlot;
			array = new MagiciteVisual[magiciteSlot.Count];
			ExcelSheet<DeepDungeonMagicStone> excelSheet = Service.DataManager.GetExcelSheet<DeepDungeonMagicStone>();
			ExcelSheet<DeepDungeonDemiclone> excelSheet2 = Service.DataManager.GetExcelSheet<DeepDungeonDemiclone>();
			for (int i = 0; i < magiciteSlot.Count; i++)
			{
				uint rowId = magiciteSlot[i].RowId;
				if (rowId == 0)
				{
					array[i] = MagiciteVisual.Unresolved(i, rowId, $"DeepDungeon.MagiciteSlot definition {i + 1} is empty.");
					continue;
				}
				if (!MagiciteSlotMapping.TryGetRowKind(deepDungeonType, i, out var rowKind))
				{
					string text = $"DeepDungeon type {deepDungeonType} has no established magicite row kind for definition {i + 1}.";
					array[i] = MagiciteVisual.Unresolved(i, rowId, text);
					Service.Log.Warning($"[Necromancer] Cannot resolve {text} RowId {rowId}.");
					continue;
				}
				switch (rowKind)
				{
				case MagiciteRowKind.MagicStone:
				{
					DeepDungeonMagicStone? deepDungeonMagicStone = excelSheet?.GetRow(rowId);
					if (!deepDungeonMagicStone.HasValue || deepDungeonMagicStone.Value.RowId != rowId)
					{
						array[i] = MagiciteVisual.Unresolved(i, rowId, $"DeepDungeonMagicStone row {rowId} is unavailable.");
					}
					else
					{
						string text3 = deepDungeonMagicStone.Value.Name.ToString();
						uint icon2 = deepDungeonMagicStone.Value.Icon;
						array[i] = ((string.IsNullOrWhiteSpace(text3) || icon2 == 0) ? MagiciteVisual.Unresolved(i, rowId, $"DeepDungeonMagicStone row {rowId} has no official name/icon.") : new MagiciteVisual(i, rowId, text3, icon2, IsResolved: true, string.Empty));
					}
					break;
				}
				case MagiciteRowKind.Demiclone:
				{
					DeepDungeonDemiclone? deepDungeonDemiclone = excelSheet2?.GetRow(rowId);
					if (!deepDungeonDemiclone.HasValue || deepDungeonDemiclone.Value.RowId != rowId)
					{
						array[i] = MagiciteVisual.Unresolved(i, rowId, $"DeepDungeonDemiclone row {rowId} is unavailable.");
					}
					else
					{
						string text2 = deepDungeonDemiclone.Value.TitleCase.ToString();
						uint icon = deepDungeonDemiclone.Value.Icon;
						array[i] = ((string.IsNullOrWhiteSpace(text2) || icon == 0) ? MagiciteVisual.Unresolved(i, rowId, $"DeepDungeonDemiclone row {rowId} has no official name/icon.") : new MagiciteVisual(i, rowId, text2, icon, IsResolved: true, string.Empty));
					}
					break;
				}
				}
			}
		}
		catch (Exception value2)
		{
			Service.Log.Error($"[Necromancer] Failed to fetch magicite metadata: {value2}");
		}
		if (deepDungeonId != 0)
		{
			_magiciteVisualCache[deepDungeonId] = array;
		}
		return array;
	}

	private static PomanderVisual[] CreateFallbackPomanderVisuals()
	{
		PomanderVisual[] array = new PomanderVisual[16];
		for (int i = 0; i < array.Length; i++)
		{
			array[i] = new PomanderVisual((uint)(i + 1), (L10n.English ? $"Pomander slot {i + 1}" : L10n.Chinese($"魔陶器槽位 {i + 1}")), 0u, IsValid: true);
		}
		return array;
	}

	private static string BuildPomanderAbbreviation(string name)
	{
		if (string.IsNullOrWhiteSpace(name))
		{
			return "?";
		}
		name = name.Trim();
		if (name.Length <= 2)
		{
			return name;
		}
		string[] array = name.Split(new char[5] { ' ', '\u3000', '/', '／', '-' }, StringSplitOptions.RemoveEmptyEntries);
		if (array.Length == 0)
		{
			return name.Substring(0, Math.Min(2, name.Length));
		}
		if (array.Length == 1)
		{
			string text = array[0];
			if (text.Length > 2)
			{
				return text.Substring(0, Math.Min(2, text.Length));
			}
			return text;
		}
		char[] array2 = new char[Math.Min(2, array.Length)];
		int num = 0;
		string[] array3 = array;
		foreach (string text2 in array3)
		{
			if (!string.IsNullOrEmpty(text2))
			{
				array2[num++] = text2[0];
				if (num >= array2.Length)
				{
					break;
				}
			}
		}
		if (num == 0)
		{
			return name.Substring(0, Math.Min(2, name.Length));
		}
		return new string(array2, 0, num);
	}

	private ISharedImmediateTexture? GetIconTexture(uint iconId)
	{
		if (iconId == 0 || Service.TextureProvider == null)
		{
			return null;
		}
		if (_iconTextureCache.TryGetValue(iconId, out ISharedImmediateTexture value))
		{
			return value;
		}
		try
		{
			ISharedImmediateTexture fromGameIcon = Service.TextureProvider.GetFromGameIcon(new GameIconLookup(iconId));
			_iconTextureCache[iconId] = fromGameIcon;
			return fromGameIcon;
		}
		catch (Exception ex)
		{
			Service.Log.Debug($"[Necromancer] 无法载入图示 {iconId}: {ex.Message}");
			_iconTextureCache[iconId] = null;
			return null;
		}
	}

	private void DrawPilgrimsDebugStarts()
	{
		ImGui.Text("\ufffd\ufffd\ufffdm\ufffd\ufffd\ufffdc\ufffdyԇ\ufffd\ufffd\ufffd\ufffd\ufffd`\ufffdgʿģʽ\ufffd\ufffd");
		ImGui.TextWrapped("\ufffd\ufffd\u05b8\ufffd\ufffd\ufffd\ufffd\ufffd½\ufffd\ufffd\ufffdn\ufffd\ufffd\ufffd\ufffd100\ufffd\ufffd\ufffd\ufffd\ufffdM\ufffd\ufffd\ufffdδΈ\ufffd\ufffdУ\ufffd\ufffd\ufffdѭ\ufffdh\ufffd\ufffdՈ\ufffd\ufffd\ufffd\ufffd\ufffd NPC \ufffd\ufffd\ufffd\ufffdʹ\ufffdã\ufffd\ufffd\ufffd\ufffdпմ\ufffdn\ufffd\ufffdλ\ufffd\ufffd");
		RunHost? ddHost = _ddHost;
		ImGui.BeginDisabled((ddHost != null && ddHost.FsdActive) || DeepDungeonHelper.IsInDeepDungeon());
		int[] pilgrimsDebugStartFloors = PilgrimsDebugStartFloors;
		foreach (int num in pilgrimsDebugStartFloors)
		{
			if (num != 1)
			{
				ImGui.SameLine();
			}
			ImU8String label = new ImU8String(24, 2);
			label.AppendLiteral("\ufffd\ufffd");
			label.AppendFormatted(num);
			label.AppendLiteral("\ufffd\ufffd\ufffd_ʼ##pt_debug_start_");
			label.AppendFormatted(num);
			if (ImGui.Button(label))
			{
				FarmingTargets targets = new FarmingTargets(Hoard: false, Gold: true, Silver: true, Bronze: false);
				int? stopAfterFloor = 100;
				int? diagnosticStartFloor = num;
				FsdStartScenario? scenario = FsdStartScenario.Farming;
				FsdFarmingRequest request = new FsdFarmingRequest(FarmingMode.DeepProgression, SaveUse.Create, 1, 1, Infinite: false, targets, new FsdStartRequest(stopAfterFloor, diagnosticStartFloor, null, HoldOnFailure: false, scenario));
				_debugStartNotice = (TryStartFarming(request, out string error) ? $"\ufffdц\ufffd\ufffd\ufffd\ufffd\ufffd\ufffd`\ufffdgʿģʽ\ufffd\ufffd\ufffd\ufffd{num}\ufffd\ufffd\ufffd_ʼ\ufffd\ufffdĿ\ufffd\ufffd100\ufffdӡ\ufffd" : ("\ufffd\ufffd\ufffd\ufffdʧ\ufffd\ufffd\ufffd\ufffd" + error));
			}
		}
		ImGui.EndDisabled();
		if (_debugStartNotice != null)
		{
			ImGui.TextWrapped(_debugStartNotice);
		}
		ImGui.Separator();
	}
}
