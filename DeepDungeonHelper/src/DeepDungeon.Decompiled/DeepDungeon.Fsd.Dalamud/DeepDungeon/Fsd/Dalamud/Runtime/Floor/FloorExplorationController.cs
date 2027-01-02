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
using System.Text;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.ClientState.Statuses;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Encounter;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Map;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Dalamud.Runtime.Search;
using DeepDungeon.Fsd.Dalamud.Utilities;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed partial class FloorExplorationController : IDisposable
{
	internal delegate void NativeStateRecorder(string checkpoint, bool force);

	internal delegate void NativeStateSnapshotRecorder(string checkpoint, bool force, bool nativeStateAvailable, bool nativeIntuitionActive);

	private readonly RunContext _ctx;

	private readonly EnemyChaseHelper _chaseHelper;

	private readonly PomanderManager _pomanderManager;

	private readonly ChatWatchers? _chatWatchers;

	private readonly IRunTelemetryObserver? _runTelemetryObserver;

	private readonly PassageDestinationResolver _passageDestination;

	private readonly Func<FloorPhase> _getPhase;

	private readonly Action<FloorPhase> _setPhase;

	private readonly Func<string> _getStatus;

	private readonly Action<string> _setStatus;

	private readonly Func<bool> _getNativeIntuition;

	private readonly Action CancelActiveMovement;

	private readonly Action<string, object> RecordReplayEvent;

	private readonly NativeStateRecorder RecordNativeIntuitionState;

	private readonly NativeStateSnapshotRecorder RecordNativeIntuitionSnapshot;

	private readonly Func<RunOptions> SnapshotRunOptions;

	private string _blockedMovementOperation = string.Empty;

	private static readonly TimeSpan GeneralTickInterval = TimeSpan.FromMilliseconds(500L);

	private DateTime _lastGeneralTickAt;

	private EnemyChaseAcquisitionFailure _lastChaseAcquisitionFailure;

	private readonly int[] _pomanderStock = new int[16];

	private readonly bool[] _pomanderActive = new bool[16];

	internal const float SilverWaitTimeoutSeconds = 30f;

	internal const uint StrengthStatusId = 687u;

	internal const uint SteelStatusId = 1100u;

	internal const uint DeepDungeonCurseStatusId = 1087u;

	internal const uint PtHasteStatusId = 4718u;

	private long _seenRunOptionsVersion = -1L;

	private string? _lastImmediateIntuitionSkipReason;

	private DateTime _lastImmediateIntuitionSkipLogAtUtc = DateTime.MinValue;

	private static readonly TimeSpan ImmediateIntuitionSkipLogInterval = TimeSpan.FromSeconds(5.0);

	private DateTime _selectionNowUtc = DateTime.UtcNow;

	private CoordPipeline? _coordPipeline;
	private readonly HohLanternSurvey? _lanterns;

	private readonly FloorNoProgressWatchdog _floorNoProgressWatchdog = new FloorNoProgressWatchdog();

	private FloorNoProgressAction _lastFloorNoProgressAction;

	private RealNativeBoundary? _coordReal;

	private FloorActivity _normalActivity;

	private CombatPositionRecoveryController? _coordRecoveryController;

	private CombatActionEvidence? _combatActionEvidence;

    private readonly CombatOutputWatch _outputWatch = new();
    private FsdRotationProvider? _watchedProvider;
    internal OutputRepair ObserveOutput(IBattleChara target, uint player, bool ready, DateTime now)
    {
        var nav = _navigation;
        var id = target.GameObjectId;
        var provider = _ctx.Configuration.Rotation.Provider;
        if (_watchedProvider != provider)
        {
            _watchedProvider = provider;
            _outputWatch.Reset();
        }
        ready = ready && nav != null && !nav.NeedsSafetyPlan && nav.AttackRegion.Holding &&
            nav.AttackRegion.TargetId == id && !ForceMovementInteractionProtected &&
            _coordRecoveryController?.ActionLocked == false &&
            !EvadingZaghnal && !FixedPartyRuntimeBridge.BlocksFloorExploration;
        if (!_outputWatch.SampleDue(id,target.CurrentHp,ready,now) || _combatActionEvidence?.LiveCaptureAvailable != true)
            return OutputRepair.None;
        var since = _outputWatch.Since(now);
        var sample = _combatActionEvidence.ReadOutput(id,player,since);
        var repair = _outputWatch.Decide(sample,now);
        if (repair != OutputRepair.None)
            RecordReplayEvent("combat-output-stalled",new {
                floor=Floor,targetId=id,hp=target.CurrentHp,activeSeconds=_outputWatch.Seconds,
                since, sample, repair=repair.ToString(), currentYOffset=CombatPositionNavigation.CurrentYOffset,
                provider=_ctx.Configuration.Rotation.Provider.ToString(),native=_combatActionEvidence.Snapshot(since,id)
            });
        return repair;
    }

    internal bool RepositionForOutput(ulong id,Vector3 player)
    {
        if (_navigation == null || _navigation.NeedsSafetyPlan || EvadingZaghnal ||
            _navigation.AttackRegion.TargetId != id || !_navigation.AttackRegion.Holding ||
            _coordRecoveryController == null) return false;
        return _coordRecoveryController.RequestOutputMove(_navigation,id,player,DateTime.UtcNow);
    }

	private readonly HashSet<string> _navFailureReported = new HashSet<string>();

	private bool _coordTookOver;

	private NavBitmap? _navBitmap;

	private CoverageSet? _coverage;

	private NavigationSurface? _navigation;
    private readonly ZaghnalEscape _zaghnal = new();
    internal string EscapeSource => _zaghnal.EscapeSource;
    internal bool EvadingZaghnal => _zaghnal.Evading;

    internal unsafe bool TryEvadeZaghnal(InstanceContentDeepDungeon* dd)
    {
        if (dd == null || !ZaghnalEscape.ScansFloor(dd->DeepDungeonId, dd->Floor) ||
            Service.LocalPlayer is not { IsDead: false } player || FixedPartyRuntimeBridge.BlocksFloorExploration)
            return false;
        EnsureCoordScope(dd);
        if (!_zaghnal.Tick(dd->Floor, player.Position, _navBitmap, _navigation, RecordReplayEvent)) return false;
        _coordRecoveryController?.Suspend();
        // Escape owns movement, not damage. TickCombatChannel rechecks live enmity.
        _ctx.ClearingTargetId = null;
        return true;
    }

    internal IBattleNpc? PreventiveTarget()
    {
        if (!ZaghnalEscape.ScansFloor(DungeonId, Floor) || _ctx == null || _ctx.PartyRecovery || _navigation == null ||
            !ZaghnalEscape.MayPull(_normalActivity.InCombat, _normalActivity.PassageOpen,
                ForceMovementInteractionProtected || _navigation.NeedsSafetyPlan ||
                FixedPartyRuntimeBridge.BlocksFloorExploration || MechanicExecutionState.ActionsBlocked,
                EvadingZaghnal) || Service.LocalPlayer is not { IsDead: false } player) return null;
        return _zaghnal.Pick(_ctx, player.Position, _ctx.CombatAssist.GetEngageRange(), _coordRecoveryController);
    }

	private SiteSearchBoundary? _siteSearch;

	private ObjectiveSiteDriver? _siteDriver;

	private unsafe InstanceContentDeepDungeon* _scopeDd;

	private string _navBackend = "navigation";

	private int _navBitmapFloor = -1;

	private readonly List<Vector3> _sightProjection = new List<Vector3>();

	private bool _magiciteAwaitingRelease;

	private FloorPhase _phase
	{
		get
		{
			return _getPhase();
		}
		set
		{
			_setPhase(value);
		}
	}

	private string _status
	{
		get
		{
			return _getStatus();
		}
		set
		{
			_setStatus(value);
		}
	}

	private bool _nativeIntuitionActive => _getNativeIntuition();

	internal Vector3? CameraChestPosition => _coordPipeline?.ActiveChestAttempt?.Waypoint.Position;

	internal bool ForceMovementInteractionProtected => _coordPipeline?.ChestInteractionProtected == true
		|| ItemUse.Pending != null
		|| ItemUse.DispatchedThisUpdate
		|| _ctx?.ChestInteraction?.InteractionAttemptedThisFrame == true;

	private FarmingItemPolicy ItemPolicy => FarmingItemPolicy.For(_ctx.FarmingPlan?.Mode);

	public long Generation { get; }

	public uint DungeonId { get; }

	public byte Floor { get; }

	public FloorRuntimeKind Kind { get; }

	public DateTime ReadyAtUtc { get; }

	public NormalFloorGraphSnapshot? NormalGraph { get; private set; }

	private bool? NativeIntuitionActive { get; set; }

	public FloorObjectiveSession Objectives { get; }

	public PendingIntuitionState PendingIntuition => Items.PendingIntuition;

	public FloorItemExecutor Items { get; }

	public FloorItemUseSession ItemUse => Items.Session;

	internal SprintFloorPriority SprintPriority(DateTime now)
	{
		var floor = _ctx?.Knowledge.Floor;
		return SprintPriorityEvaluator.Observe(ItemUse, PendingIntuition, floor?.HoardChestRetry,
			_coordPipeline?.ActiveChestOp, _ctx?.ChestInteraction?.InteractionAttemptedThisFrame == true,
			Floor, floor != null && (floor.ChatSaysHoard || floor.ChatSaysNoHoard), now, _coordPipeline?.SprintTask);
	}

	public FloorObjectEvidenceTracker ObjectEvidence { get; }

	public RunFloorTelemetryTrace? RunTelemetry { get; }

	private RunFloorStateCumulativePublisher? RunFloorStatePublisher { get; set; }

	private int LastObservedRoomIndex { get; set; } = -1;
    internal int RescueRoom {get; private set;} = -1;
    internal bool IsRescueUnsafe => _navigation?.NeedsSafetyPlan==true || EvadingZaghnal ||
        MechanicExecutionState.ActionsBlocked || MechanicExecutionState.MovementBlocked;

    internal void InterruptForManual()
    {
        StopReturnMotion();
        _floorNoProgressWatchdog.Reset();
        _coordPipeline?.Reset();
        Pulls.Observe(null,FloorObjectiveKind.None,null,DateTime.UtcNow);
        RescueRoom=-1;
        _siteSearch?.MarkRouteDirty();
        Objectives.ClearObjectiveDecision();
        _outputWatch.Reset();
    }

	private bool FarmingPassageItemConfirmed { get; set; }

	public FloorBossController Boss { get; private set; }

	public FloorSurveyController Survey { get; private set; }

	public bool IsDisposed { get; private set; }

	internal bool CoordEscapeActive { get; private set; }

	internal bool UsesSiteCoordination => Kind == FloorRuntimeKind.Normal;

	internal bool UsesEncounterCoordination
	{
		get
		{
			if (Kind == FloorRuntimeKind.Boss)
			{
				if (_coordPipeline?.CurrentEncounterOp == null)
				{
					EncounterPlanningSnapshot encounterPlanningSnapshot = _ctx?.Encounters.Read(0uL).Encounter;
					if ((object)encounterPlanningSnapshot != null && (object)encounterPlanningSnapshot.Hints != null)
					{
						return encounterPlanningSnapshot.Territory == (ushort)Service.ClientState.TerritoryType;
					}
					return false;
				}
				return true;
			}
			return false;
		}
	}

	private ChestInteractionAttempt? CurrentInteractionAttempt => _coordPipeline?.ActiveChestAttempt;

	internal bool PassageAttemptActive
	{
		get
		{
			CoordPipeline? coordPipeline = _coordPipeline;
			if (coordPipeline == null)
			{
				return false;
			}
			return coordPipeline.CurrentObjective == FloorObjectiveKind.EnterPassage;
		}
	}

	internal bool HoardAcquired => _ctx.Knowledge.Floor?.HoardAcquired ?? false;

	internal IReadOnlyList<Vector3> ObservedSightTrapPositions
	{
		get
		{
			FloorKnowledge floor = _ctx.Knowledge.Floor;
			if (floor == null)
			{
				return Array.Empty<Vector3>();
			}
			while (_sightProjection.Count < floor.ObservedSightPositions.Count)
			{
				RawWorldPosition rawWorldPosition = floor.ObservedSightPositions[_sightProjection.Count];
				_sightProjection.Add(new Vector3(rawWorldPosition.X, rawWorldPosition.Y, rawWorldPosition.Z));
			}
			return _sightProjection;
		}
	}

	private Vector3 ResolvePassageWalkingPosition(Vector3 actor)
	{
		return _passageDestination.Resolve(actor, Generation);
	}

	private bool EntryIncenseWindowOpen()
	{
		return Survey.EntryIncenseWindowOpen();
	}

	private bool CombatBuffUsable(uint slot, bool overcapRelief = false)
	{
		if (IsPomanderAvailableForFloorUse(slot))
		{
			return ItemPolicy.AllowsCombatBuff(_pomanderManager.GetCount(slot), _ctx?.Duty.IsBossFloor ?? false, overcapRelief);
		}
		return false;
	}

	public FloorExplorationController(long generation, uint dungeonId, byte floor, FloorRuntimeKind kind, DateTime readyAtUtc, NormalFloorGraphSnapshot? normalGraph, bool? nativeIntuitionActive, RunFloorTelemetryTrace? runTelemetry, FloorItemExecutor items, RunContext context, EnemyChaseHelper chase, PomanderManager pomanders, ChatWatchers? watchers, IRunTelemetryObserver? telemetryObserver, PassageDestinationResolver passageDestination, Func<FloorPhase> getPhase, Action<FloorPhase> setPhase, Func<string> getStatus, Action<string> setStatus, Func<bool> getNativeIntuition, Action cancelMovement, Action<string, object> record, NativeStateRecorder recordNative, Func<RunOptions> snapshotRunOptions, NativeStateSnapshotRecorder recordNativeSnapshot)
	{
		Generation = generation;
		DungeonId = dungeonId;
		Floor = floor;
		Kind = kind;
		ReadyAtUtc = readyAtUtc;
		NormalGraph = normalGraph;
		Objectives = new FloorObjectiveSession(generation);
		context.Knowledge.BeginFloor(generation, dungeonId, floor, -1, -1);
		NativeIntuitionActive = nativeIntuitionActive;
		ObjectEvidence = new FloorObjectEvidenceTracker();
		RunTelemetry = runTelemetry;
		Items = items;
		_ctx = context;
		_chaseHelper = chase;
		_pomanderManager = pomanders;
		_chatWatchers = watchers;
		context.ClearingTargetId = null;
		context.LastResortTargetId = 0;
        context.Revival.EnterFloor(dungeonId,floor,RevivalWindow.Party(context.FarmingPlan));
        context.FailedPulls.Reset(context.Metrics?.ConfirmedKills??0);
        context.PullResets.Reset();
        chase.IsTargetBlocked = id =>
			context.IsCombatTargetSuppressed(id)
			|| (_coordRecoveryController?.IsPullTargetUnavailable(id, _selectionNowUtc) ?? false);
		_runTelemetryObserver = telemetryObserver;
		_passageDestination = passageDestination;
		_getPhase = getPhase;
		_setPhase = setPhase;
		_getStatus = getStatus;
		_setStatus = setStatus;
		_getNativeIntuition = getNativeIntuition;
		CancelActiveMovement = cancelMovement;
		RecordReplayEvent = record;
		if (kind == FloorRuntimeKind.Normal && HohLanternPolicy.Applies(dungeonId, floor))
			_lanterns = new HohLanternSurvey(floor, context.LanternSession ??= new(), !TwTrace.Enabled, record);
		RecordNativeIntuitionState = recordNative;
		SnapshotRunOptions = snapshotRunOptions;
		RecordNativeIntuitionSnapshot = recordNativeSnapshot;
	}

	public void AttachBoss(FloorBossController boss)
	{
		Boss = boss;
	}

	public void AttachSurvey(FloorSurveyController survey)
	{
		Survey = survey;
	}

	public void Dispose()
	{
		if (!IsDisposed)
		{
			IsDisposed = true;
            StopReturnMotion();
            NormalGraph = null;
			NativeIntuitionActive = null;
			LastObservedRoomIndex = -1;
			Survey.Dispose();
			Boss?.Dispose();
			Items.Dispose();
			_lanterns?.Dispose();
			ObjectEvidence.Dispose();
			_floorNoProgressWatchdog.Reset();
			_coordPipeline?.Reset();
            _hoardField?.Release();
			_navigation?.Cancel();
			_navigation?.Dispose();
			_siteDriver?.Dispose();
			_coordRecoveryController?.ResetPullRecovery("dispose");
			_coordRecoveryController = null;
			_combatActionEvidence?.Dispose();
			_combatActionEvidence = null;
			if (NavDiag.Navigation == _navigation)
			{
				NavDiag.Navigation = null;
			}
			if (NavDiag.Map == _navBitmap)
			{
				NavDiag.Map = null;
			}
			_navFailureReported.Clear();
			_siteSearch = null;
			_coordPipeline = null;
			_siteDriver = null;
			_navigation = null;
			_ctx?.Knowledge.EndFloor(Generation);
			RunFloorStatePublisher = null;
			Objectives.Dispose();
		}
	}

	internal bool RequireMovementPermission(string operation, FloorObjectiveKind? requiredObjective = null, bool primaryOwnsOperation = true)
	{
		ObjectiveArbiterDecision objectiveDecision = Objectives.ObjectiveDecision;
		if (((Objectives.HasObjectiveDecision && objectiveDecision.Channels.Movement != CommandChannelPermission.Blocked) & primaryOwnsOperation) && (!requiredObjective.HasValue || objectiveDecision.PrimaryObjective == requiredObjective.Value))
		{
			ClearPermissionBlock(ref _blockedMovementOperation, "Movement");
			return true;
		}
		RecordPermissionBlock(ref _blockedMovementOperation, "Movement", operation, requiredObjective);
		_status = $"Waiting: movement permission blocked for {operation} ({objectiveDecision.PrimaryObjective})";
		return false;
	}

	private EncounterPlanningSnapshot? ReadNavigationSnapshot()
	{
		if (Kind != FloorRuntimeKind.Normal)
		{
			return _ctx?.Encounters.Read(0uL).Encounter;
		}
		return _zaghnal.ProtectLocalPlan(_ctx?.Encounters.Read(0uL).LocalHazards);
	}

	private unsafe ChestOffsetRaiseGateResult EvaluateChestDynamicOffsetAt(Vector3 playerPosition, Vector3 chestPosition)
	{
		bool flexibleEnabled = _ctx?.Configuration?.FlexibleDynamicOffsetEnabled ?? false;
		if (Service.GameObjects == null) return ChestOffsetRaiseGateResult.Disabled;
		var dd = _scopeDd;
		int playerRoom = dd != null ? RoomIndexOf(dd, playerPosition) ?? -1 : -1;
		int chestRoom = dd != null ? RoomIndexOf(dd, chestPosition) ?? -1 : -1;
		bool excluded = false;
		bool mimic = false;
		foreach (var obj in Service.GameObjects)
		{
			if (obj is not IBattleNpc mob || mob.SubKind != 5 || mob.IsDead || mob.CurrentHp == 0) continue;
			var pos = mob.Position;
			if (!FlexibleDynamicOffsetPolicy.MimicThreatens(playerPosition, chestPosition, pos)) continue;
			if (PriorityAggroTargeting.IsMimic(mob.NameId)) mimic = true;
			var hostile = new HostilePresence(pos, dd != null ? RoomIndexOf(dd, pos) ?? -1 : -1);
			if (!FlexibleDynamicOffsetPolicy.ThreatensChest(playerPosition, playerRoom, chestPosition, chestRoom, hostile)) continue;
			if (_ctx.IsPullExcluded(mob) && !CombatTargetingHelpers.IsEngaged(mob)) excluded = true;
			else return FlexibleDynamicOffsetPolicy.EvaluateChestDynamicOffset(flexibleEnabled, true);
		}
		if (excluded) return ChestOffsetRaiseGateResult.OnlyExcludedHostiles;
		return FlexibleDynamicOffsetPolicy.EvaluateChestDynamicOffset(flexibleEnabled, mimic);
	}

	private unsafe void EnsureCoordScope(InstanceContentDeepDungeon* dd)
	{
		_scopeDd = dd;
        _ctx?.ChestInteraction?.Gold?.BindFloor(DungeonId,Floor,Generation);
		if (_coordPipeline == null)
		{
			_coordPipeline = new CoordPipeline(
				RecordReplayEvent,
				() => _ctx?.FarmingPlan?.Mode == FarmingMode.Hoard,
				EvaluateChestDynamicOffsetAt);
		}
		if (_navigation == null)
		{
			_navigation = new NavigationSurface(() => _navBitmap, RecordReplayEvent, ReadNavigationSnapshot)
			{
				BossCasts = Kind == FloorRuntimeKind.Boss &&
                    ((DungeonId==4 && Floor is 30 or 90) || (DungeonId==3 && Floor==40))
                    ? (_ctx?.Encounters as EncounterMechanicHost)?.BossWindows : null,
                DragonHeads = Kind == FloorRuntimeKind.Boss && Floor == 30 && DungeonId == 3
					? (_ctx?.Encounters as EncounterMechanicHost)?.DragonHeads : null,
				BlastGuard = _zaghnal.AllowsCommand,
				LanternGuard = _lanterns == null ? null : AllowsLanternStep,
                LanternTerrain = _lanterns == null ? null : grid =>
                    _normalActivity.PassageOpen && !_normalActivity.InCombat ? _lanterns.SafeTerrain(grid) : grid,
				SightEvidence = () => Kind == FloorRuntimeKind.Normal ? ObjectEvidence.Current : null,
				ActiveProbe = () => Kind == FloorRuntimeKind.Normal && !_normalActivity.InCombat &&
					Service.LocalPlayer is { IsDead: false } ? _siteSearch?.Head : null,
				AttackSuspended = () =>
				{
					_coordRecoveryController?.Suspend();
				},
				MovementCancelled = () =>
				{
					_coordRecoveryController?.CancelPullMotionKeepCooldowns("external-preempt");
				}
			};
		}
		FloorMapKey? key = ((dd == null) ? ((FloorMapKey?)null) : FloorMapKey.For(dd));
		if (dd != null)
		{
			if (Floor == _navBitmapFloor)
			{
				bool num;
				if (!key.HasValue)
				{
					num = _navBitmap != null;
				}
				else
				{
					NavBitmap? navBitmap = _navBitmap;
					if (navBitmap == null)
					{
						goto IL_00c2;
					}
					num = !navBitmap.Matches(key, dd);
				}
				if (!num)
				{
					goto IL_02e5;
				}
			}
			goto IL_00c2;
		}
		goto IL_02e5;
		IL_02e5:
		if (_coordReal == null)
		{
			_coordReal = new RealNativeBoundary(() => _navigation, () => Service.LocalPlayer?.Position ?? Vector3.Zero, () => _ctx?.ChestInteraction, () => _siteSearch, SelectClearingTarget, NavigateToAttack, SelectHoardBlocker, ResolveCoordChestOvercap, (EncounterPlanningSnapshot snapshot) => _ctx?.CombatAssist.SelectForNavigation(_ctx, snapshot), () => _ctx?.BeginTemporaryZeroOffset?.Invoke(), () => _ctx?.EndTemporaryZeroOffset?.Invoke(), pulls: Pulls)
            {
                HoardField = OwnsHoard(_ctx.FarmingPlan) ? _hoardField ??= new HoardField(this) : null
            };
		}
		return;
		IL_00c2:
		if (key.HasValue)
		{
			FloorMapKey valueOrDefault = key.GetValueOrDefault();
			FloorMap map = FloorMap.Get(valueOrDefault, dd->Floor) ?? throw new InvalidDataException(FloorMap.Error);
			_navBitmap = NavBitmap.Create(map, dd);
			_coverage = new CoverageSet(_navBitmap.SampleCoverageAnchors(_navBitmap.RoomAnchors), _navBitmap.RoomFlags, RoomGraph.GetLocalPlayerRoomIndex(dd));
			RecordReplayEvent("coord-floor-map", new
			{
				floor = dd->Floor,
				territory = valueOrDefault.Territory,
				layout = valueOrDefault.Layout,
				anchors = _navBitmap.RoomAnchors.Count,
				closedBoxes = _navBitmap.ClosedBoxes
			});
		}
		else
		{
			_navBitmap = null;
			_coverage = null;
		}
		_navBitmapFloor = Floor;
		NavDiag.Map = _navBitmap;
		_navFailureReported.Clear();
		if (_siteDriver == null)
		{
			_siteDriver = new ObjectiveSiteDriver { Lanterns = _lanterns };
		}
		_siteDriver.ChasePositionProvider = () => (_chaseHelper?.LastTarget)?.LivePosition;
		RunOptions runOptions = SnapshotRunOptions();
		_siteDriver.Configure(new ObjectiveSiteSource.ObjectiveSiteFilter(runOptions.OpenBronze, runOptions.OpenSilver, runOptions.OpenGold, runOptions.BandedEnabled, HuntMobs: _ctx?.TeamTreasureLeader != true, ProbeRooms: true, Exit: true));
		_siteDriver.SetNormalGraph(NormalGraph);
		_siteDriver.SetNavigationMap(_navBitmap);
		if (UsesSiteCoordination && _ctx != null)
		{
            _siteDriver.ProbeDeferred=ProbeDeferred;
			_siteDriver.ConfigureWork(_ctx.DetailedMap, _ctx.Knowledge, () => FloorWorkPolicyBuilder.Build(_ctx.FarmingPlan, SnapshotRunOptions(), _ctx.Configuration.Farming.FinishSelectedHoardCoffers)
                .WithIntuition(_ctx.FarmingPlan,_ctx.Configuration.SearchHoardWithIntuitionOnly,_ctx.Knowledge.Floor),
                RecordReplayEvent, CanClearChestOvercap);
		}
		_siteSearch = new SiteSearchBoundary(_siteDriver, () => _scopeDd, () => Service.LocalPlayer?.Position ?? Vector3.Zero, () => ObjectEvidence.Current)
            { FailedPulls=_ctx?.FailedPulls };
		_navigation?.Cancel();
		UpdateEncounterTask();
		NavDiag.Navigation = _navigation;
		goto IL_02e5;
	}

	internal FloorPullGuard Pulls { get; } = new();

    internal bool ActiveHoardBlocker => _ctx.HasHoardBlocker && _coordPipeline?.ActiveChestOp?.Claim.Verb
        is AttackTargetVerb { IsHoardBlocker: true } attack && attack.TargetId == _ctx.ClearingTargetId;

    private unsafe EnemyChaseTarget? SelectHoardBlocker(Vector3 player, Vector3 chest, ulong previous)
    {
        var dd = _scopeDd;
        if (dd == null || _ctx.Revival.Active || _normalActivity.InCombat || CombatTargetingHelpers.CombatActive() ||
            PriorityAggroTargeting.MimicNearby(player,chest)) return null;
        int playerRoom = RoomIndexOf(dd,player) ?? -1;
        int chestRoom = RoomIndexOf(dd,chest) ?? -1;
        const float limit = FlexibleDynamicOffsetPolicy.ChestBlockingHostileClearRadiusMeters;
        float best = limit * limit;
        EnemyChaseTarget? result = null;
        foreach (var obj in Service.GameObjects)
        {
            if (obj is not IBattleNpc mob || mob.SubKind != 5 ||
                (previous != 0 && previous != mob.GameObjectId)) continue;
            Vector3 pos = mob.Position;
            float distance = Vector3.DistanceSquared(pos,chest);
            if (!float.IsFinite(distance) || distance >= best ||
                !FlexibleDynamicOffsetPolicy.ThreatensChest(player,playerRoom,chest,chestRoom,
                    new HostilePresence(pos,RoomIndexOf(dd,pos) ?? -1)) ||
                !_ctx.CanClearHoardBlocker(mob) ||
                _coordRecoveryController?.IsPullTargetUnavailable(mob.GameObjectId,pos,DateTime.UtcNow) == true) continue;
            result = new EnemyChaseTarget(mob.GameObjectId,pos);
            best = distance;
        }
        return result;
    }

    private unsafe EnemyChaseTarget? SelectClearingTarget(Vector3 position, bool allowNew, bool quotaSearchExhausted)
	{
		if (_ctx.Revival.Applies(DungeonId,Floor) && _ctx.Revival.PauseOutput) return null;
        if (!_ctx.Duty.IsBossFloor && (_ctx.Revival.Active || _ctx.ProtectHoardRoute || _ctx.Duty.PassageOpen
			|| _normalActivity.PassageOpen || _normalActivity.InCombat || CombatTargetingHelpers.CombatActive())) allowNew = false;
        _ctx.FailedPulls.Observe(_ctx.Metrics?.ConfirmedKills??0,_ctx.Duty.PassageOpen || _normalActivity.PassageOpen);
		float range = _ctx.CombatAssist.GetEngageRange();
		DateTime utcNow = DateTime.UtcNow;
		_selectionNowUtc = utcNow;
		ulong blockedAggroId = _coordRecoveryController?.BlockedAggroId ?? 0uL;
		bool excludeBlockedAggro = _coordRecoveryController?.ShouldExcludeBlockedAggro(
			blockedAggroId,
			position,
			range,
			utcNow) ?? false;
		Func<IBattleChara, bool>? canEngage = excludeBlockedAggro
			? ((IBattleChara actor) => actor.GameObjectId != blockedAggroId)
			: null;
        if (allowNew && PreventiveTarget() is { } priority)
        {
            _ctx.ClearingTargetId = priority.GameObjectId;
            return new EnemyChaseTarget(priority.GameObjectId, priority.Position);
        }
		var previousChase = _chaseHelper.LastTarget;
		EnemyChaseTarget? enemyChaseTarget = _chaseHelper.GetClearingTarget(_ctx, _scopeDd, NormalGraph, LastObservedRoomIndex, position, out var acquisitionFailure, allowNew, canEngage);
		if ((!enemyChaseTarget.HasValue & allowNew) && (acquisitionFailure == EnemyChaseAcquisitionFailure.PlayerRoomUnavailable || acquisitionFailure == EnemyChaseAcquisitionFailure.TargetRoomUnavailable))
		{
			IBattleChara battleChara = CombatTargetingHelpers.PickNearestHostile(range, out var _, (IBattleChara actor) => !_ctx.IsCombatTargetSuppressed(actor.GameObjectId) && !(_coordRecoveryController?.IsPullTargetUnavailable(actor.GameObjectId, actor.Position, utcNow) ?? false) && _ctx.IsNewCombatTargetAllowed(actor) && CombatPositionNavigation.CheckAttack(position, actor.Position, range).Allowed, _ctx);
			if (battleChara != null)
			{
				enemyChaseTarget = new EnemyChaseTarget(battleChara.GameObjectId, battleChara.Position);
				acquisitionFailure = EnemyChaseAcquisitionFailure.AttackableWithoutRoomIndex;
			}
		}
		// Only quota work can request the last resort, never chest recovery or generic combat.
		ulong previousOverride = _ctx.LastResortTargetId;
		_ctx.LastResortTargetId = 0;
		if (!enemyChaseTarget.HasValue && quotaSearchExhausted && allowNew && !_ctx.Duty.PassageOpen
			&& !_ctx.Duty.IsBossFloor && !_normalActivity.PassageOpen && !_normalActivity.InCombat)
		{
			var last = EnemyChaseHelper.PickQuotaFallback(Service.GameObjects, position, _ctx.IsPullExcluded,
				mob => MobPullPolicy.QuotaEligible(DungeonId,mob.NameId) && !_ctx.CoolingNewPull(mob)
                    && !_ctx.IsCombatTargetSuppressed(mob.GameObjectId)
					&& !(_coordRecoveryController?.IsPullTargetUnavailable(mob.GameObjectId, mob.Position, utcNow) ?? false),
                previousOverride,DungeonId,Floor,_ctx.FailedPulls.Exhausted);
			if (last != null)
			{
				enemyChaseTarget = new EnemyChaseTarget(last.GameObjectId, last.Position);
				acquisitionFailure = EnemyChaseAcquisitionFailure.None;
				if (_ctx.IsPullExcluded(last))
				{
					_ctx.LastResortTargetId = last.GameObjectId;
					if (previousOverride != last.GameObjectId)
						RecordReplayEvent("quota-last-resort", new { floor = Floor, last.NameId, last.GameObjectId });
				}
			}
		}
        if(allowNew && (enemyChaseTarget.HasValue || quotaSearchExhausted) &&
            _ctx.FailedPulls.Sweep(enemyChaseTarget.HasValue,utcNow))
            RecordReplayEvent("quota-unreachable-sweep",new {floor=Floor,blocked=_ctx.FailedPulls.Blocked,
                passes=_ctx.FailedPulls.EmptySweeps,offset=CombatPositionNavigation.CurrentYOffset,
                flexible=_ctx.Configuration.FlexibleDynamicOffsetEnabled});
		_ctx.ClearingTargetId = enemyChaseTarget?.GameObjectId;
		if (acquisitionFailure != _lastChaseAcquisitionFailure)
		{
			_lastChaseAcquisitionFailure = acquisitionFailure;
            var prior = previousChase is { } priorChase ? Service.GameObjects.SearchById(priorChase.GameObjectId) as IBattleChara : null;
			RecordReplayEvent("clearing-target-observation", new
			{
				floor = Floor,
				reason = acquisitionFailure.ToString(),
                targetId = enemyChaseTarget?.GameObjectId,
                previousTargetId = previousChase?.GameObjectId,
                previousVisible = previousChase.HasValue ? prior != null : (bool?)null,
                previousNameId = (prior as IBattleNpc)?.NameId,
                previousTargetable = prior?.IsTargetable,
                previousDead = prior?.IsDead
			});
		}
		if (!enemyChaseTarget.HasValue && acquisitionFailure != EnemyChaseAcquisitionFailure.None)
		{
			_status = _ctx.FailedPulls.Stalled
                ? L10n.Text("清怪站位受阻，等待可攻击目标。请检查偏移与视线。","No usable firing position. Waiting for a viable target. Check height and line of sight.")
                : $"等待清怪目标：{acquisitionFailure}";
		}
		return enemyChaseTarget;
	}

	private static object V(Vector3 p)
	{
		return new { p.X, p.Y, p.Z };
	}

	private static object? BitmapWindow(NavBitmap? map, Vector3 center, float half)
	{
		if (map == null)
		{
			return null;
		}
		(int x, int y) tuple = map.WorldToGrid(center + new Vector3(0f - half, 0f, 0f - half));
		int item = tuple.x;
		int item2 = tuple.y;
		(int x, int y) tuple2 = map.WorldToGrid(center + new Vector3(half, 0f, half));
		int item3 = tuple2.x;
		int item4 = tuple2.y;
		int num = Math.Clamp(Math.Min(item, item3), 0, map.Width - 1);
		int num2 = Math.Clamp(Math.Max(item, item3), 0, map.Width - 1);
		int num3 = Math.Clamp(Math.Min(item2, item4), 0, map.Height - 1);
		int num4 = Math.Clamp(Math.Max(item2, item4), 0, map.Height - 1);
		bool truncated = false;
		if (num2 - num > 256)
		{
			num2 = num + 256;
			truncated = true;
		}
		if (num4 - num3 > 256)
		{
			num4 = num3 + 256;
			truncated = true;
		}
		List<string> list = new List<string>(num4 - num3 + 1);
		for (int i = num3; i <= num4; i++)
		{
			StringBuilder stringBuilder = new StringBuilder(num2 - num + 1);
			for (int j = num; j <= num2; j++)
			{
				stringBuilder.Append(map.IsFree(j, i) ? '.' : '#');
			}
			list.Add(stringBuilder.ToString());
		}
		Vector3 vector = map.GridToWorld(num, num3);
		return new
		{
			x0 = num,
			y0 = num3,
			x1 = num2,
			y1 = num4,
			pixel = map.PixelSize,
			origin = new { vector.X, vector.Y, vector.Z },
			width = num2 - num + 1,
			height = num4 - num3 + 1,
			truncated = truncated,
			rows = list
		};
	}

	private NavOutcome NavigateToAttack(AttackTargetVerb goal)
	{
		if (_ctx != null)
		{
			IPlayerCharacter localPlayer = Service.LocalPlayer;
			if (localPlayer != null && !localPlayer.IsDead)
			{
				IBattleChara battleCharaByGameObjectId = CombatTargetingHelpers.GetBattleCharaByGameObjectId(goal.TargetId);
				if (battleCharaByGameObjectId != null && !battleCharaByGameObjectId.IsDead && battleCharaByGameObjectId.CurrentHp != 0)
				{
                    if (_ctx.PartyRecovery && !CombatTargetingHelpers.IsEngaged(battleCharaByGameObjectId))
                    {
                        _navigation.Cancel();
                        return NavOutcome.Pending;
                    }
					if (goal.IsHoardBlocker && (CombatTargetingHelpers.CombatActive() || !_ctx.ArmHoardBlocker(battleCharaByGameObjectId)))
                    {
                        _navigation.Cancel();
                        return NavOutcome.Pending;
                    }
                    if (goal.IsHoardBlocker && IsolatingHoardMob)
                    {
                        _navigation.Cancel();
                        return NavOutcome.Arrived;
                    }
                    if (_coordRecoveryController == null)
                    {
						_coordRecoveryController = new CombatPositionRecoveryController(_ctx, _chaseHelper, RunTelemetry, _combatActionEvidence ?? (_combatActionEvidence = new CombatActionEvidence(_ctx.Encounters as EncounterMechanicHost)), (string status) =>
						{
							_status = status;
						}, RecordReplayEvent);
					}
					float num = _ctx.CombatAssist.GetEngageRange();
					if (!float.IsFinite(num) || num <= 0f)
					{
						num = CombatPositionPolicy.DefaultAttackRange(localPlayer.ClassJob.RowId);
					}
					return _coordRecoveryController.Navigate(_navigation, battleCharaByGameObjectId, localPlayer.Position, goal.Position, num, DateTime.UtcNow, goal.AllowUnaggroedRaise, goal.IsProactivePull);
				}
			}
		}
		_navigation.Cancel();
		return NavOutcome.Pending;
	}

	internal EncounterReadiness GetBossReadiness()
	{
		IEncounterSource encounterSource = _ctx?.Encounters ?? throw new InvalidOperationException("Boss floor has no encounter source.");
		EncounterFrame encounterFrame = encounterSource.Read(0uL);
		EncounterPlanningSnapshot encounter = encounterFrame.Encounter;
		if ((object)encounter != null && encounter.Territory == (ushort)Service.ClientState.TerritoryType)
		{
			return encounterFrame.Readiness;
		}
		IBattleChara battleChara = CombatTargetingHelpers.PickNearestHostile(60f, out var _);
		return encounterSource.Read(battleChara?.EntityId ?? 0, battleChara?.BaseId ?? 0).Readiness;
	}

	private void UpdateEncounterTask()
	{
		if (!UsesEncounterCoordination)
		{
			_coordPipeline?.RetireEncounter();
		}
		_navBackend = _navigation?.Solver ?? "navigation";
		NavDiag.Navigation = _navigation;
	}

	internal unsafe bool UpdateBossEncounter(InstanceContentDeepDungeon* dd)
	{
		if (!UsesEncounterCoordination)
		{
			if (_coordPipeline?.CurrentEncounterOp != null)
			{
				UpdateEncounterTask();
			}
			return false;
		}
		if (Service.Condition[ConditionFlag.BetweenAreas] || Service.Condition[ConditionFlag.BetweenAreas51])
		{
			_navigation?.Cancel();
			_coordPipeline?.SuspendEncounter();
			_status = "boss encounter - waiting for floor load";
			return true;
		}
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null || localPlayer.IsDead)
		{
			_navigation?.Cancel();
			_coordPipeline?.SuspendEncounter();
			_status = "boss encounter - waiting for player";
			return true;
		}
		if (!RequireMovementPermission("boss encounter", FloorObjectiveKind.DefeatBoss))
		{
			_navigation?.Cancel();
			_coordPipeline?.SuspendEncounter();
			return true;
		}
		EnsureCoordScope(dd);
		UpdateEncounterTask();
		EncounterPlanningSnapshot encounterPlanningSnapshot = _ctx?.Encounters.Read(0uL).Encounter;
		if (encounterPlanningSnapshot != null && encounterPlanningSnapshot.Territory != (ushort)Service.ClientState.TerritoryType)
		{
			encounterPlanningSnapshot = null;
		}
		_coordPipeline?.TickEncounter(Floor, RoomGraph.GetLocalPlayerRoomIndex(dd), DateTime.UtcNow, localPlayer.Position, Service.Condition[ConditionFlag.InCombat], localPlayer.IsDead, encounterPlanningSnapshot, ObjectEvidence.Current, _coordReal);
		int num;
		if ((object)encounterPlanningSnapshot != null && !encounterPlanningSnapshot.BossDead && DateTime.UtcNow - encounterPlanningSnapshot.CapturedAt <= TimeSpan.FromMilliseconds(500L))
		{
			CoordPipeline? coordPipeline = _coordPipeline;
			num = ((coordPipeline != null && coordPipeline.EncounterStatus == OpStatus.Running) ? 1 : 0);
		}
		else
		{
			num = 0;
		}
		bool liveEncounter = (byte)num != 0;
		FloorBossController boss = Boss;
		FloorOperation floorOperation = _coordPipeline?.CurrentEncounterOp;
		boss.UpdateManagedEncounter(dd, (floorOperation != null) ? (floorOperation.Describe() + "|nav:" + (_navigation?.Status ?? _navBackend)) : _status, liveEncounter);
		return true;
	}

	internal unsafe void UpdateBossEscape(InstanceContentDeepDungeon* dd)
	{
		CoordEscapeActive = false;
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer != null)
		{
			EnsureCoordScope(dd);
			_coverage?.Update(localPlayer.Position);
			CoordEscapeActive = !localPlayer.IsDead && _navigation.NeedsSafetyPlan;
			_coordPipeline.ExecuteFloorMovement(_coordReal, null, CoordEscapeActive, localPlayer.Position);
		}
	}

    internal void PauseFloorForRevival()
    {
        if (!UsesSiteCoordination || IsDisposed) return;
        StopReturnMotion();
        _floorNoProgressWatchdog.Reset();
        _lastFloorNoProgressAction=FloorNoProgressAction.None;
        _coordPipeline?.ParkForRevival();
        if (_siteDriver!=null)
        {
            _siteDriver.CommitProtected=false;
            _siteDriver.SetRecoveryChests(true);
            _siteDriver.MarkRouteDirty();
        }
        Pulls.Observe(null,FloorObjectiveKind.None,null,DateTime.UtcNow);
        Objectives.ClearObjectiveDecision();
        _outputWatch.Reset();
        _recoveryTraceAfter=0;
    }

    private long _recoveryTraceAfter;
    private string _lastRecoveryStage="";
    internal unsafe bool RecoverAfterRevival(InstanceContentDeepDungeon* dd)
    {
        var window=_ctx.Revival;
        if (!window.Applies(DungeonId,Floor) || Service.LocalPlayer is not {IsDead:false} pc) return false;
        EnsureCoordScope(dd);
        long now=Environment.TickCount64;
        bool inCombat=CombatTargetingHelpers.CombatActive();
        bool defending=inCombat && EnemyChaseHelper.CountAggroedHostiles()>0;
        bool danger=_navigation.NeedsSafetyPlan || MechanicExecutionState.MovementBlocked ||
            MechanicExecutionState.ActionsBlocked || _ctx.Encounters is EncounterMechanicHost { GazeTurn:not null };
        var policy=Items.Policy;
        bool nearby=policy.Threat.NearbyCount>0;
        bool busy=ItemUse.Pending!=null || ItemUse.DispatchedThisUpdate ||
            Service.Condition[ConditionFlag.Casting] || pc.IsCasting;
        uint debuff=RevivalWindow.ReadWeakness(pc,out int remaining);
        if (window.InParty) window.ObserveParty(DungeonId,Floor,debuff,remaining);

        long elapsed=window.Elapsed(now);
        bool pending=window.Hold(now,pc.CurrentHp,pc.MaxHp,defending,danger,busy,nearby,debuff!=0);
        // The first idle check after recovery must start a new interval, even
        // when the character spent the entire status duration with no objective.
        _floorNoProgressWatchdog.Reset();
        _lastFloorNoProgressAction=FloorNoProgressAction.None;
        bool travel=pending && window.AllowPartyRoute(inCombat,_ctx.Duty.IsTransitioning,
            _ctx.Duty.StateReadFailed,_ctx.DutyCompletionObserved,_ctx.DutyFailureObserved,
            ObjectEvidence.Current is { Available:true });
        _siteDriver.SetPartyRecovery(pending && window.InParty);
        _siteDriver.SetRecoveryChests(pending && !defending && !travel);
        if (!pending)
        {
            _ctx.ForgetPreparation();
            _chaseHelper.Reset();
            _siteSearch.MarkRouteDirty();
        }
        bool opening=false;
        if (pending && !defending)
        {
            if (!travel || !_ctx.Rescue.Active) StopReturnMotion();
            _ctx.ClearingTargetId=null;
            _ctx.LastResortTargetId=0;
            _ctx.CombatAssist.Suspend();
            if ((!window.InParty || (!_ctx.Rescue.Active && !FixedPartyRuntimeBridge.BlocksFloorExploration)) &&
                !inCombat && !busy && !danger && elapsed>=550 && elapsed<9000 &&
                _ctx.FarmingPlan is {TeamMember:false,ReusesSave:false} &&
                CurrentInteractionAttempt==null && ShouldRunGeneralTick() && Items.CanAttemptPomanderUse())
                Items.TryRecovery(dd,Survey);
            if (!window.InParty && window.CanLoot && !inCombat && ItemUse.Pending==null && !ItemUse.DispatchedThisUpdate &&
                !FixedPartyRuntimeBridge.BlocksFloorExploration && !_ctx.Rescue.Active &&
                ObjectEvidence.Current is {Available:true} && !_ctx.Duty.IsTransitioning &&
                !_ctx.Duty.StateReadFailed && !_ctx.DutyCompletionObserved && !_ctx.DutyFailureObserved)
            {
                SyncLiveRunOptions(dd);
                _normalActivity=new FloorActivity(_ctx.Duty.PassageOpen,false);
                _siteSearch.SetActivity(in _normalActivity);
                _siteSearch.Tick();
                opening=_siteSearch.Head is {Kind:ObjectiveSiteKind.ConfirmedChest};
                if (opening)
                {
                    RefreshCoordObjectiveDecision();
                    UpdateFloorActive(dd);
                    RefreshCoordObjectiveDecision();
                }
                else if (_coordPipeline.HasObjectiveOperation)
                {
                    _coordPipeline.ParkForRevival();
                    _siteDriver.CommitProtected=false;
                    Objectives.ClearObjectiveDecision();
                }
            }
            if (!travel && !opening && !(window.InParty && FixedPartyRuntimeBridge.BlocksFloorExploration))
                _coordPipeline.ExecuteFloorMovement(_coordReal,null,_navigation.NeedsSafetyPlan,pc.Position);
            if (!travel && !_ctx.StatusIsError)
            {
                _status=opening ? L10n.Text("衰弱中，仅收取可用宝箱","Weakened · collecting available chests only") :
                    window.InParty && window.Weak ? window.PartyStatus() :
                    window.Weak ? L10n.Text("等待衰弱消失，暂停主动开怪","Waiting for Weakness to end · no new pulls") :
                    L10n.Text("重生后检查血量、保命道具和附近威胁","Checking HP, supplies and threats after revival");
            }
        }
        string stage=!pending?"ready":defending?"defend":travel?"party-travel":opening?"chest":window.Weak?"weakness":"recover";
        if (_recoveryTraceAfter<=now || stage!=_lastRecoveryStage)
        {
            _recoveryTraceAfter=now+10000;
            _lastRecoveryStage=stage;
            RecordReplayEvent("revival-recovery",new { area=DungeonId,floor=Floor,elapsed,stage,debuff,
                hp=pc.CurrentHp,maxHp=pc.MaxHp,nearby=policy.Threat.NearbyCount,defending,danger,busy,
                raising=dd->Items[14].IsActive,stock=dd->Items[14].Count,waiting=pending && !travel,
                party=window.InParty,remaining=window.Seconds,travel,passage=_ctx.Duty.PassageOpen,
                chest=opening?_siteSearch.HeadToken.Key:null });
        }
        // Let the existing return-device owner, chest/room allocation,
        // navigation and party passage confirmations execute in that order.
        return pending && !defending && !travel;
    }

	internal unsafe void PrepareNormalDecision(InstanceContentDeepDungeon* dd)
	{
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null)
		{
			return;
		}
		EnsureCoordScope(dd);
		SyncLiveRunOptions(dd);
        if (_ctx?.FarmingPlan?.TeamMember != true)
        {
            if (_ctx?.PartyRecovery==true && !CombatTargetingHelpers.CombatActive())
            {
                if (CurrentInteractionAttempt==null && ShouldRunGeneralTick()) TryUseImmediateIntuition(dd);
            }
            else if (ShouldRunGeneralTick()) TryUseGeneralAutoPomander(dd);
            else if (!Service.Condition[ConditionFlag.InCombat] && CurrentInteractionAttempt == null) TryUseImmediateIntuition(dd);
		}
		_normalActivity = new FloorActivity(_ctx?.Duty.PassageOpen ?? false, Service.Condition[ConditionFlag.InCombat]);
		_siteSearch?.SetActivity(in _normalActivity);
		RunContext abandonContext = _ctx;
		if (abandonContext != null && _siteSearch != null)
		{
			bool noActiveChestOperation = !(_coordPipeline?.ChestInteractionProtected == true
				|| _coordPipeline?.ActiveChestAttempt != null
				|| _coordPipeline?.CurrentObjective == FloorObjectiveKind.OpenVisibleBandedChest);
			_siteSearch.SetHoardAbandonContext(
				hoardMode: abandonContext.FarmingPlan is { Mode: FarmingMode.Hoard, TeamMember: false },
				normalMonsterFloor: Kind == FloorRuntimeKind.Normal
					&& _phase == FloorPhase.FloorActive
					&& abandonContext.Duty.CurrentFloorKind == DeepDungeonFloorKind.Mob
					&& !abandonContext.Duty.IsBossFloor,
				playerAlive: localPlayer != null && !localPlayer.IsDead,
				inCombat: _normalActivity.InCombat,
				transitioning: abandonContext.Duty.IsTransitioning || DutyState.IsClientTransitioning,
				evidenceValid: ObjectEvidence.Current?.Available == true,
				noActiveChestOperation: noActiveChestOperation);
		}
		if (_lanterns != null && _siteDriver != null)
		{
			var passage = _coordPipeline?.PassageOperation;
			_siteDriver.LanternWaiting = passage is { WaitingForParty:true } or { WaitingForLamp:true };
		}
		_siteSearch?.Tick();
		RunContext ctx = _ctx;
		if (ctx != null && ctx.Knowledge.Floor?.WorkDecisionInitialized == true)
		{
			PublishInitialRunFloorState(dd, localPlayer.Position);
		}
		ObjectiveSiteDriver siteDriver = _siteDriver;
		if (siteDriver == null)
		{
			return;
		}
		_status = siteDriver.Status;
		if (!siteDriver.PassageSearchExhausted)
		{
			return;
		}
		string blockedWorkReason = siteDriver.BlockedWorkReason;
		if (blockedWorkReason == null)
		{
			return;
		}
		RunContext ctx2 = _ctx;
		if (ctx2 != null)
		{
			FarmingPlan? farmingPlan = ctx2.FarmingPlan;
			if ((object)farmingPlan == null || !farmingPlan.ReusesSave)
			{
				ctx2.StatusLine = blockedWorkReason;
				ctx2.StatusIsError = true;
				CancelCoordMovement();
			}
		}
	}

	internal unsafe void UpdateFloorActive(InstanceContentDeepDungeon* dd)
	{
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null)
		{
			return;
		}
		if (localPlayer.IsDead)
		{
			_coordRecoveryController?.ResetPullRecovery("player-dead");
			_navigation?.Cancel();
		}
		_coverage?.Update(localPlayer.Position);
		Vector3? passageDestination = null;
		Vector3? passageRoomCenter = null;
		Vector3? passageActorPosition = null;
		int num = -1;
		FloorObjectEvidenceSnapshot current = ObjectEvidence.Current;
		if ((object)current != null && current.Available)
		{
			SiteSearchBoundary siteSearch = _siteSearch;
			if (siteSearch != null)
			{
				ObjectiveSite? head = siteSearch.Head;
				if (head.HasValue)
				{
					ObjectiveSite valueOrDefault = head.GetValueOrDefault();
					if (valueOrDefault.Kind == ObjectiveSiteKind.Passage)
					{
						Vector3 position = valueOrDefault.Position;
						foreach (FloorObjectEvidence passageActor in current.PassageActors)
						{
							if (passageActor.GameObjectId == valueOrDefault.ActorId)
							{
								position = passageActor.Position;
								passageActorPosition = position;
								break;
							}
						}
						passageDestination = ((valueOrDefault.ActorId != 0L) ? ResolvePassageWalkingPosition(position) : position);
						num = valueOrDefault.RoomIndex;
						if (MapPos.TryGetRoomCenter(dd, num, out var center))
						{
							passageRoomCenter = center;
						}
					}
				}
			}
		}
		bool flag = !_coordTookOver;
		_coordTookOver = true;
		if (!localPlayer.IsDead)
		{
			CombatPositionRecoveryController coordRecoveryController = _coordRecoveryController;
			if (coordRecoveryController != null)
			{
				coordRecoveryController.ObserveTargetEngagement(_navigation);
				RunContext ctx = _ctx;
				if (ctx != null && ctx.StatusIsError)
				{
					return;
				}
			}
		}
		if (_ctx != null)
		{
			_ctx.ClearingTargetId = null;
		}
		INativeBoundary coordReal = _coordReal;
		if (_ctx?.Metrics is { } metrics)
        {
            metrics.Passage = passageActorPosition ?? metrics.Passage;
            if (current is { Available: true })
                foreach (var chest in current.Chests)
                    if (chest.NativeStateAvailable)
                        metrics.Chest(chest.Object.GameObjectId, NativeTreasureCompletionPlanner.IsOpenedState((byte)chest.State, (byte)chest.Flags));
        }
        if (_normalActivity.InCombat) Pulls.Engaged();
        _coordPipeline.Tick(Floor, RoomGraph.GetLocalPlayerRoomIndex(dd), DateTime.UtcNow, localPlayer.Position, _normalActivity.InCombat, localPlayer.IsDead, _normalActivity.PassageOpen, _navigation.NeedsSafetyPlan, passageDestination, passageRoomCenter, num, current, coordReal, passageActorPosition);
		Pulls.Observe(_coordPipeline.ActiveChestOp, _coordPipeline.SelectedObjective, _ctx?.ClearingTargetId, DateTime.UtcNow);
        if (_ctx != null && _coordPipeline.PassageProblem is string problem)
		{
			RecordReplayEvent("party-passage-timeout", new { floor = Floor, problem,
				passage = _coordPipeline.PassageOperation?.WaitEvidence, waitingForUnlock = _siteDriver?.WaitingForUnlock == true });
			_ctx.StatusLine = problem;
			_ctx.StatusIsError = true;
			_setStatus(problem);
			CancelActiveMovement();
			return;
		}
		if (flag)
		{
			RecordReplayEvent("coord-takeover", new
			{
				floor = Floor,
				active = true,
				op = _coordPipeline.CurrentObjective.ToString(),
				nav = _navBackend
			});
		}
		string text = _navigation?.Failure;
		if (text != null && text.Length > 0 && text.StartsWith("no-progress", StringComparison.Ordinal) && _navFailureReported.Add($"{Floor}|{_siteDriver?.HeadToken.FloorGeneration}|{_siteDriver?.HeadToken.Key}|{_siteDriver?.HeadToken.Attempt}"))
		{
			IReadOnlyList<Vector3> rawPath = _navigation.RawPath;
			IReadOnlyList<Vector3> smoothedPath = _navigation.SmoothedPath;
			DirectMovementController.TryReadNativeMotion(out var motion);
			RecordReplayEvent("coord-nav-no-progress", new
			{
				floor = Floor,
				reason = text,
				headToken = _siteDriver?.HeadToken,
				movementOwner = _coordPipeline?.MovementOwner,
				leg = _navigation.LegIndex,
				legs = smoothedPath.Count,
				player = V(localPlayer.Position),
				desired = V(_navigation.CommandedTarget),
				final = V(_navigation.FinalDestination),
				radius = _navigation.ArrivalRadius,
				inputEnabled = _navigation.InputEnabled,
				nativeInput = new { motion.HasInput, motion.Speed },
				rawCount = rawPath.Count,
				rawTruncated = (rawPath.Count > 4096),
				rawPath = (from p in rawPath.Take(4096)
					select V(p)).ToArray(),
				smoothedCount = smoothedPath.Count,
				smoothedTruncated = (smoothedPath.Count > 4096),
				smoothedPath = (from p in smoothedPath.Take(4096)
					select V(p)).ToArray(),
				bitmap = BitmapWindow(_navigation.CurrentBitmap, localPlayer.Position, 10f)
			});
		}
		UpdateFloorNoProgressWatchdog(dd, localPlayer);
	}

	private unsafe void UpdateFloorNoProgressWatchdog(InstanceContentDeepDungeon* dd, IPlayerCharacter localPlayer)
	{
		RunContext context = _ctx;
		if (context == null)
		{
			_floorNoProgressWatchdog.Reset();
			return;
		}
		FloorKnowledge? floor = context.Knowledge.Floor;
		bool floorActive = Kind == FloorRuntimeKind.Normal && _phase == FloorPhase.FloorActive;
		bool objectiveNone = _coordPipeline?.CurrentObjective == FloorObjectiveKind.None;
		bool operationAbsent = _coordPipeline?.HasObjectiveOperation != true
			&& _coordPipeline?.CurrentEncounterOp == null;
		bool navigating = _navigation?.InputEnabled == true
			|| _navigation?.PlanningPending == true
			|| _navigation?.NeedsSafetyPlan == true;
		bool activeChestOperation = _coordPipeline?.ChestInteractionProtected == true
			|| _coordPipeline?.ActiveChestAttempt != null;
		bool waitingForIntuition = floor?.EvidenceState is HoardEvidenceState.IntuitionPending or HoardEvidenceState.IntuitionWaitingForIndicator;
		bool evidenceValid = ObjectEvidence.Current?.Available == true;
		int roomIndex = RoomGraph.GetLocalPlayerRoomIndex(dd);
		FloorNoProgressConditions conditions = new FloorNoProgressConditions(
			FloorActive: floorActive,
			ObjectiveNone: objectiveNone,
			OperationAbsent: operationAbsent,
			InCombat: _normalActivity.InCombat,
			PlayerAlive: localPlayer != null && !localPlayer.IsDead,
			Transitioning: context.Duty.IsTransitioning || DutyState.IsClientTransitioning,
			WaitingForIntuition: waitingForIntuition,
			Navigating: navigating,
			ActiveChestOperation: activeChestOperation,
			EvidenceValid: evidenceValid,
			RoomIndex: roomIndex,
			WaitingForUnlock: _siteDriver?.WaitingForUnlock == true,
			WaitingForLamp: _siteDriver?.PartyLampWaitReason != null,
            Recovering: context.Revival.Applies(DungeonId,Floor));
		FloorNoProgressAction action = _floorNoProgressWatchdog.Observe(in conditions, DateTime.UtcNow);
		_lastFloorNoProgressAction = action;
		if (action == FloorNoProgressAction.None)
		{
			return;
		}
		double idleSeconds = _floorNoProgressWatchdog.IdleSeconds(DateTime.UtcNow);
		// A leader waiting for teammates still replans and keeps the 180s timeout.
		RecordReplayEvent(conditions.WaitingForLamp
			? (action == FloorNoProgressAction.Stop ? "party-passage-timeout" : "party-passage-recheck")
			: conditions.WaitingForUnlock && action == FloorNoProgressAction.Recalculate
			? "treasure-leader-wait-recheck" : "floor-no-progress", new
		{
			floor = Floor,
			action = action.ToString(),
			idleSeconds,
			room = roomIndex,
			objective = _coordPipeline?.CurrentObjective.ToString(),
			op = _coordPipeline?.HasObjectiveOperation,
			inCombat = _normalActivity.InCombat,
			navigating,
			activeChestOperation,
			waitingForIntuition,
			waitingForUnlock = conditions.WaitingForUnlock,
			waitingForLamp = conditions.WaitingForLamp,
			lampReason = _siteDriver?.PartyLampWaitReason,
			lamps = ObjectEvidence.Current?.PassageActors.Select(a => new { baseId = a.BaseId, actorId = a.GameObjectId, state = a.SharedTimelineState }).ToArray(),
			evidenceValid
		});
		if (action == FloorNoProgressAction.Recalculate)
		{
			_siteSearch?.MarkRouteDirty();
			return;
		}
		string text2 = conditions.WaitingForLamp
			? _siteDriver?.PartyLampWaitReason + " 等待出口已超过 60 秒，请检查传送点后接管。"
			: conditions.WaitingForUnlock
			? "等待队员激活传送点已超过 3 分钟，请检查队员的清怪进度。"
			: "检测到连续 60 秒无目标、无操作、非战斗且非过图，已停止，等待人工接管。";
		context.StatusLine = text2;
		context.StatusIsError = true;
		_setStatus(text2);
		CancelActiveMovement();
	}

	internal void CancelCoordMovement()
	{
		_coordRecoveryController?.ResetPullRecovery("manual-cancel");
		_navigation?.Cancel();
		if (UsesEncounterCoordination || _coordPipeline?.CurrentEncounterOp != null)
		{
			_coordPipeline?.SuspendEncounter();
		}
	}

	internal unsafe void IngestKnowledge(InstanceContentDeepDungeon* dd)
	{
		RunKnowledge runKnowledge = _ctx?.Knowledge;
		FloorKnowledge floorKnowledge = runKnowledge?.Floor;
		if (runKnowledge == null || floorKnowledge == null || dd == null)
		{
			return;
		}
		floorKnowledge.SealFloor(RoomGraph.GetLocalPlayerRoomIndex(dd), dd->HoardCount);
		for (int i = 0; i < 16; i++)
		{
			_pomanderStock[i] = _pomanderManager.GetCount((uint)i);
			_pomanderActive[i] = _pomanderManager.IsActive((uint)i);
		}
		runKnowledge.SetPomanderSnapshot(_pomanderStock, _pomanderActive);
		floorKnowledge.ObserveNativeIntuition(_nativeIntuitionActive);
		floorKnowledge.ObserveSightState(_chatWatchers?.SightState ?? SightUseState.None);
		ObserveIntuitionUse(floorKnowledge, dd->Floor);
		ObserveHoardCount(dd, "coord-ingest");
		FloorObjectEvidenceSnapshot current = ObjectEvidence.Current;
		if ((object)current == null || !current.Available)
		{
			return;
		}
		foreach (FloorObjectEvidence sightTrapIndicator in current.SightTrapIndicators)
		{
			floorKnowledge.ObserveSightPosition(new RawWorldPosition(sightTrapIndicator.Position.X, sightTrapIndicator.Position.Y, sightTrapIndicator.Position.Z));
		}
		foreach (FloorChestEvidence chest in current.Chests)
		{
			floorKnowledge.ObserveChest(chest.Object.EntityId, (int)chest.Kind, chest.Object.Position, RoomIndexOf(dd, chest.Object.Position) ?? (-1));
			if (chest.Kind == FloorChestKind.Banded)
			{
				floorKnowledge.ObserveBanded(chest.Object.Position);
				if (floorKnowledge.HoardChestRetry.Observe(chest, DateTime.UtcNow, dd->HoardCount))
				{
					floorKnowledge.MarkChestCompleted(chest.Object.EntityId);
				}
			}
		}
		if (BandedChestLocator.TryFindHoardIndicatorMatch(current, out var indicator) && indicator.HasValue && !floorKnowledge.HoardAcquired && HoardIndicatorLifecyclePlanner.Decide(new HoardIndicatorLifecycleSnapshot(floorKnowledge.HoardAcquired, floorKnowledge.HoardBaseline, floorKnowledge.LatestHoardCount)).AcceptIndicator)
		{
			Vector3? exactHoardPosition = floorKnowledge.ExactHoardPosition;
			floorKnowledge.SetExactHoard(indicator.Value.Position, RoomIndexOf(dd, indicator.Value.Position));
			if (!exactHoardPosition.HasValue && floorKnowledge.ExactHoardPosition.HasValue)
			{
				RecordReplayEvent("cached-hoard-indicator-updated", new
				{
					x = indicator.Value.Position.X,
					y = indicator.Value.Position.Y,
					z = indicator.Value.Position.Z
				});
			}
		}
	}

	private unsafe int? RoomIndexOf(InstanceContentDeepDungeon* dd, Vector3 pos)
	{
		int num = -1;
		float num2 = 900f;
		for (int i = 0; i < 25; i++)
		{
			if (MapPos.TryGetRoomCenter(dd, i, out var center))
			{
				float num3 = center.X - pos.X;
				float num4 = center.Z - pos.Z;
				float num5 = num3 * num3 + num4 * num4;
				if (num5 < num2)
				{
					num2 = num5;
					num = i;
				}
			}
		}
		if (num >= 0)
		{
			return num;
		}
		return null;
	}

	internal static bool CanSupportOnExit(FarmingPlan? plan, bool boss, bool passageOpen, bool inCombat, FloorObjectiveKind objective) =>
		plan is { IsTeam: true, Mode: FarmingMode.DeepProgression } && !boss && passageOpen && !inCombat
		&& objective is FloorObjectiveKind.EnterPassage or FloorObjectiveKind.FindPassage or FloorObjectiveKind.None;

	private void RefreshCoordObjectiveDecision()
	{
		FloorObjectiveKind floorObjectiveKind = _coordPipeline?.SelectedObjective ?? FloorObjectiveKind.None;
		bool passageOpen = _normalActivity.PassageOpen;
		bool inCombat = _normalActivity.InCombat;
		CommandChannelPermission combat = ((floorObjectiveKind == FloorObjectiveKind.FinishCombatBeforePassage) ? CommandChannelPermission.PrimaryObjective : ((inCombat || !passageOpen) ? CommandChannelPermission.CompatibleSidecar : CommandChannelPermission.Blocked));
		// Only use the combat channel. Never replace the route with a new chase.
		if (Kind == FloorRuntimeKind.Normal && CanSupportOnExit(_ctx?.FarmingPlan, _ctx?.Duty.IsBossFloor != false, passageOpen, inCombat, floorObjectiveKind))
			combat = CommandChannelPermission.CompatibleSidecar;
		ObjectiveChannelPermissions channels = new ObjectiveChannelPermissions((floorObjectiveKind != FloorObjectiveKind.None) ? CommandChannelPermission.PrimaryObjective : CommandChannelPermission.Blocked, combat, CommandChannelPermission.Blocked, (floorObjectiveKind == FloorObjectiveKind.EnterPassage) ? CommandChannelPermission.PrimaryObjective : CommandChannelPermission.Blocked);
		Objectives.SetObjectiveDecision(new ObjectiveArbiterDecision(floorObjectiveKind, channels));
	}

	private void RecordPermissionBlock(ref string blockedOperation, string channel, string operation, FloorObjectiveKind? requiredObjective)
	{
		if (!string.Equals(blockedOperation, operation, StringComparison.Ordinal))
		{
			blockedOperation = operation;
			_navigation?.Cancel();
			ObjectiveArbiterDecision objectiveDecision = Objectives.ObjectiveDecision;
			RecordReplayEvent("objective-permission-blocked", new
			{
				floor = Floor,
				floorGeneration = Generation,
				phase = _phase.ToString(),
				channel = channel,
				operation = operation,
				requiredObjective = requiredObjective?.ToString(),
				primaryObjective = objectiveDecision.PrimaryObjective.ToString(),
				movement = objectiveDecision.Channels.Movement.ToString(),
				combat = objectiveDecision.Channels.Combat.ToString(),
				transition = objectiveDecision.Channels.Transition.ToString()
			});
		}
	}

	private void ClearPermissionBlock(ref string blockedOperation, string channel)
	{
		if (!string.IsNullOrEmpty(blockedOperation))
		{
			string operation = blockedOperation;
			blockedOperation = string.Empty;
			ObjectiveArbiterDecision objectiveDecision = Objectives.ObjectiveDecision;
			RecordReplayEvent("objective-permission-restored", new
			{
				floor = Floor,
				floorGeneration = Generation,
				phase = _phase.ToString(),
				channel = channel,
				operation = operation,
				primaryObjective = objectiveDecision.PrimaryObjective.ToString()
			});
		}
	}

	internal void ResetPermissionBlocks()
	{
		_blockedMovementOperation = string.Empty;
	}

	internal unsafe void RefreshObjectiveDecision(InstanceContentDeepDungeon* dd)
	{
		if (!IsDisposed && Floor == dd->Floor && DungeonId == dd->DeepDungeonId)
		{
			if (UsesSiteCoordination)
			{
				RefreshCoordObjectiveDecision();
				return;
			}
			ObjectiveArbiterSnapshot snapshot = new ObjectiveArbiterSnapshot(BossObjective: true, VisibleBandedChest: false, KnownOrConfirmedHoard: false, RequiredHoardDiscovery: false, MandatoryHoardTerminal: true, _ctx.Duty.PassageOpen, PassageActivationRequired: false, Service.Condition[ConditionFlag.InCombat], RoutineCombatAllowed: true, ActiveChestInteraction: false, RequiredChestWork: false, _ctx.FarmingPlan?.ReusesSave ?? false);
			Objectives.SetObjectiveDecision(ObjectiveArbiter.Decide(in snapshot));
		}
	}

	internal void RequestPlanRefresh(string reason)
	{
		if (Kind == FloorRuntimeKind.Normal && !IsDisposed && UsesSiteCoordination)
		{
			_siteDriver?.MarkRouteDirty();
		}
	}

	internal void ObserveFloorRuntimeNativeIntuitionEdge()
	{
		if (Kind != FloorRuntimeKind.Normal || IsDisposed)
		{
			return;
		}
		if (!NativeIntuitionActive.HasValue)
		{
			NativeIntuitionActive = _nativeIntuitionActive;
			return;
		}
		bool value = NativeIntuitionActive.Value;
		if (value != _nativeIntuitionActive)
		{
			NativeIntuitionActive = _nativeIntuitionActive;
			string reason = (_nativeIntuitionActive ? "native-intuition-activated" : "native-intuition-deactivated");
			RequestPlanRefresh(reason);
			RecordReplayEvent("native-intuition-edge", new
			{
				floor = Floor,
				floorGeneration = Generation,
				previous = value,
				current = _nativeIntuitionActive,
				reason = reason
			});
		}
	}

	internal unsafe void UpdateFloorSetup(InstanceContentDeepDungeon* dd)
	{
		if (Service.LocalPlayer == null)
		{
			_status = "Waiting for player position";
			return;
		}
		if (_ctx.Duty.IsBossFloor)
		{
			_phase = FloorPhase.BossFloor;
			_status = "Boss floor";
			Service.Log.Info("[FloorPhase] Boss floor detected -> BossFloor");
			return;
		}
		if (NormalGraph == null)
		{
			_status = "Waiting for room graph...";
			return;
		}
		bool flag;
		switch (_ctx?.FarmingPlan?.Mode)
		{
		case FarmingMode.Hoard:
		case FarmingMode.HoardDiscovery:
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (flag && _ctx?.FarmingPlan?.TeamMember != true)
		{
			FloorKnowledge floor = _ctx.Knowledge.Floor;
			if (floor != null && !floor.ChatSaysHoard && !floor.ChatSaysNoHoard && !floor.ExactHoardPosition.HasValue && Survey.AwaitingInheritedIntuition)
			{
				_status = "Waiting for inherited Intuition result";
				return;
			}
		}
		if (!ShouldRunGeneralTick())
		{
			return;
		}
        // An entry incense locks items for three seconds. Give a usable
        // Intuition the first slot before committing to a passage shortcut.
        if (Items.Smart && DungeonId==4 && _ctx.FarmingPlan is {Mode:FarmingMode.Hoard,TeamMember:false,BandedEnabled:true} &&
            !_nativeIntuitionActive && !FloorItemExecutor.HoardAlreadyKnown(_ctx.Knowledge?.Floor) &&
            dd->DeepDungeonBanId!=1 && CanAttemptPomanderUse() && IsPomanderAvailableForFloorUse(13) &&
            FloorsetHoardDistributionPolicy.AllowsHoardPomander(DeepDungeonFloorsetTracker.GetCurrentOpportunity(DungeonId,Floor)))
        {
            if (TryUsePomander(13,dd,"entry intuition")) return;
        }
		if (!_ctx.PartyRecovery && _ctx.FarmingPlan?.TeamMember != true && !(Items.Smart && _ctx.FarmingPlan?.Mode == FarmingMode.DeepProgression) && EntryIncenseWindowOpen() && !_ctx.Duty.PassageOpen && !Survey.NaturalPoisonfruitAttempted && !Survey.NaturalMazerootAttemptedOrAdopted && DeepDungeonFloorItemUsePolicy.CanUsePtIncense(dd->DeepDungeonBanId) && (GetStoneCountAvailableForFloorUse(1) > 0 || GetStoneCountAvailableForFloorUse(2) > 0))
		{
			if (ItemUse.Pending != null || !CanAttemptPomanderUse())
			{
				_status = "Preparing entry incense before exploration";
				return;
			}
			if (Items.TryConfigured(dd, stonesOnly: true, survey: Survey) || Survey.TryUseNaturalPassageAcceleration(dd))
			{
				return;
			}
		}
		if (_ctx.FarmingPlan?.TeamMember != true)
		{
            if (_ctx.PartyRecovery) TryUseImmediateIntuition(dd);
            else if (!Items.TrySmartNormal(dd,Survey,emergencyOnly:false))
            {
                TryUseImmediateIntuition(dd);
                TryUseFloorInitPomander(dd);
            }
		}
		PendingFloorItemUse pending = ItemUse.Pending;
		if (pending != null && pending.BlocksFloorSetup)
		{
			_status = $"Waiting for {pending.Key.Kind} {pending.Key.ItemId} use confirmation";
		}
		else
		{
			RecordNativeIntuitionSnapshot("first-floor-plan-generated", force: true, nativeStateAvailable: true, _nativeIntuitionActive);
			RecordReplayEvent("floor-plan-generated", new
			{
				floor = dd->Floor,
				reason = "floor-setup-generated",
				coordination = "site-work"
			});
			_phase = FloorPhase.FloorActive;
			_status = "Starting floor objective";
			RecordReplayEvent("floor-lifecycle-transition", new
			{
				from = FloorPhase.FloorSetup.ToString(),
				to = FloorPhase.FloorActive.ToString(),
				reason = "floor-ready-plan-available"
			});
		}
	}

	private void ObserveIntuitionUse(FloorKnowledge knowledge, byte floor)
	{
		bool flag = _chatWatchers?.UsedIntuitionThisFloor ?? false;
		bool flag2 = PendingIntuition.TryGetCurrentFloorUseElapsedMilliseconds(floor, DateTime.UtcNow, out var elapsedMilliseconds) && !knowledge.ChatSaysHoard && !knowledge.ChatSaysNoHoard;
		int num = PendingIntuitionState.ResultWindowMilliseconds;
		bool flag3 = flag2 && elapsedMilliseconds < num;
		knowledge.ObserveIntuitionUse(flag, flag3);
		if ((flag & flag2) && !flag3 && PendingIntuition.TryMarkOverdueRecorded())
		{
			RecordReplayEvent("current-intuition-evidence-overdue", new
			{
				floor = floor,
				windowMilliseconds = num,
				reason = "result-window-elapsed-without-authoritative-evidence"
			});
		}
	}

	internal unsafe void ObserveCurrentRoom(InstanceContentDeepDungeon* dd)
	{
		if (dd == null || IsDisposed || Floor != dd->Floor || DungeonId != dd->DeepDungeonId)
		{
			return;
		}
		int localPlayerRoomIndex = RoomGraph.GetLocalPlayerRoomIndex(dd);
		if (localPlayerRoomIndex >= 0)
		{
			Survey.EvidenceSession?.ObserveRoomVisit(localPlayerRoomIndex);
			if (localPlayerRoomIndex != LastObservedRoomIndex)
			{
				LastObservedRoomIndex = localPlayerRoomIndex;
				RecordReplayEvent("room-entered", new
				{
					floor = dd->Floor,
					floorGeneration = Generation,
					roomIndex = localPlayerRoomIndex,
					phase = _phase.ToString(),
					status = _status
				});
			}
		}
	}

	internal void ObserveGold(NativeDeepDungeonLogMessage message)
    {
        var monitor=_ctx?.ChestInteraction?.Gold;
        if (monitor==null || IsDisposed || _ctx.Duty.IsTransitioning || _ctx.Duty.DungeonId!=DungeonId || _ctx.Duty.Floor!=Floor)
        {
            TwTrace.Emit("tw-chest-result",new {stage="rejected",why="inactive-floor",message.Sequence},"gold-reject","inactive");
            return;
        }
        monitor.Observe(CurrentInteractionAttempt,DungeonId,Floor,Generation,message,Environment.TickCount64);
    }

    internal void HandleGoldChestOvercapObserved(uint? slotIndex)
	{
		ChestInteractionAttempt currentInteractionAttempt = CurrentInteractionAttempt;
		if (!slotIndex.HasValue || IsDisposed || currentInteractionAttempt == null || currentInteractionAttempt.EntityId == 0 || currentInteractionAttempt.Waypoint.Kind != FloorChestKind.Gold)
		{
			RecordReplayEvent("gold-chest-overcap-rejected", new
			{
				floor = Floor,
				floorGeneration = Generation,
				slotIndex = slotIndex,
				reason = "no-active-gold-interaction-attempt"
			});
			return;
		}
		if (currentInteractionAttempt.NativeDispatchCount==0 || currentInteractionAttempt.AcceptanceRecorded) return;
        if ((currentInteractionAttempt.GoldSource!=0 && currentInteractionAttempt.GoldSource!=currentInteractionAttempt.EntityId) ||
            (currentInteractionAttempt.PendingGoldOvercapSlotIndex is { } previous && previous!=slotIndex.Value))
        {
            currentInteractionAttempt.GoldCapacityDeferred=true;
            return;
        }
        currentInteractionAttempt.GoldSource=currentInteractionAttempt.EntityId;
        currentInteractionAttempt.PendingGoldOvercapSlotIndex = slotIndex.Value;
		RecordReplayEvent("gold-chest-overcap-correlated", new
		{
			floor = Floor,
			floorGeneration = Generation,
			waypoint = currentInteractionAttempt.Waypoint.Position,
			entityId = currentInteractionAttempt.EntityId,
			slotIndex = slotIndex.Value
		});
	}

	internal unsafe void HandleSilverChestOvercapObserved(uint? stoneRowId, uint noticeDungeon)
	{
		var attempt = CurrentInteractionAttempt;
		if (IsDisposed || noticeDungeon != DungeonId || attempt == null || !stoneRowId.HasValue ||
			attempt.Waypoint.Kind != FloorChestKind.Silver || attempt.SilverEntity == 0) return;
		var framework = EventFramework.Instance();
		var dd = framework == null ? null : framework->GetInstanceContentDeepDungeon();
		if (dd == null || dd->DeepDungeonId != noticeDungeon || dd->Floor != Floor ||
			!attempt.ObserveSilver(stoneRowId.Value)) return;
		RecordReplayEvent("silver-chest-overcap-correlated", new
		{
			floor = Floor, floorGeneration = Generation, dungeon = noticeDungeon,
			entityId = attempt.SilverEntity, stoneRowId, early = attempt.EntityId == 0
		});
	}

	private unsafe bool CanClearChestOvercap(ChestInteractionAttempt attempt)
	{
		if (_ctx?.FarmingPlan?.TeamMember == true || _scopeDd == null)
		{
			return false;
		}
		uint? pendingGoldOvercapSlotIndex = attempt.PendingGoldOvercapSlotIndex;
		if (pendingGoldOvercapSlotIndex.HasValue)
		{
			uint valueOrDefault = pendingGoldOvercapSlotIndex.GetValueOrDefault();
			// A skipped TW attempt may only be reopened after actual space
            // appears. Do not reuse its receipt as authorisation to spend.
            return attempt.Gold == null && CanUseGoldOvercapRelief(valueOrDefault,_scopeDd,out bool refresh) &&
                (!refresh || attempt.OwnsGold(valueOrDefault,attempt.GoldEntity) && !Items.HasSpentOnChest(attempt.GoldEntity,valueOrDefault));
		}
		if (attempt.PendingSilverOvercapStoneRowId.HasValue)
		{
			return !attempt.SilverCapacityDeferred && !attempt.SilverReliefIssued &&
				!Items.HasSpentOnChest(attempt.EntityId, StrategyBook.StoneBase) && SelectSilverOvercapStone(_scopeDd) != 0;
		}
		return false;
	}

	private unsafe bool OvercapSlotAllowed(uint slot, InstanceContentDeepDungeon* dd) =>
        EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(dd->DeepDungeonId,slot,_ctx?.FarmingPlan?.Mode) ||
        (dd->DeepDungeonId==3 && slot==11 && _ctx?.FarmingPlan?.Mode==FarmingMode.DeepProgression &&
            Items!=null && Items.FullGoldAllowed(dd,slot));

    private unsafe bool CanUseGoldOvercapRelief(uint slot, InstanceContentDeepDungeon* dd,out bool refresh)
    {
        refresh=false;
        if (dd==null || slot>=dd->Items.Length || !OvercapSlotAllowed(slot,dd)) return false;
        if (Items.GoldRefreshAllowed(dd,slot,false,out _) is { } allow)
        {
            refresh=true;
            return allow;
        }
        if (!IsPomanderAvailableForFloorUse(slot)) return false;
        // Legacy AtCapacity keeps its original status guard. It has no V9
        // permission to overwrite the current buff just because stock is full.
        if (_ctx?.FarmingPlan?.Mode==FarmingMode.DeepProgression && dd->Items[(int)slot].Count==3 &&
            Items.IsCapacityRule(slot) &&
            (slot==2 && HasLocalPlayerStatus(687) || slot==3 && HasLocalPlayerStatus(1100) ||
             slot==11 && dd->DeepDungeonId==4 && HasLocalPlayerStatus(4718))) return false;
        if (slot==10 && _ctx?.FarmingPlan?.Mode==FarmingMode.DeepProgression)
            return HasHarmfulFloorEffect(dd) && Items.CanCleanse(dd);
        // The generic item planner has no Petrification / Enfeebling / Lethargy
        // slots. Permit only confirmed surplus, still through the normal dispatcher.
        if ((slot==11 || slot==15) && Items.FullGoldAllowed(dd,slot))
            return FloorItemExecutor.CanUsePomanderOnFloor(slot,dd,_ctx?.FarmingPlan?.Mode,configured:true);
        return FloorItemExecutor.CanUsePomanderOnFloor(slot,dd,_ctx?.FarmingPlan?.Mode)
            && ShouldUseGoldChestOvercapPomander(slot);
	}

    private unsafe bool LiveGoldSource(ChestInteractionAttempt attempt, uint slot,InstanceContentDeepDungeon* dd)
    {
        if (IsDisposed || dd==null || dd->DeepDungeonId!=DungeonId || dd->Floor!=Floor ||
            attempt!=CurrentInteractionAttempt || !attempt.OwnsGold(slot,attempt.GoldEntity) ||
            Items.HasSpentOnChest(attempt.GoldEntity,slot)) return false;
        var current=ObjectEvidence.Current;
        return current.Available && current.Chests.Any(ch=>ch.Kind==FloorChestKind.Gold &&
            ch.Object.EntityId==attempt.GoldEntity && ch.Object.IsTargetable &&
            Vector3.DistanceSquared(ch.Object.Position,attempt.Waypoint.Position)<.25f);
    }

    private unsafe ChestOvercapProgress ResolveTrackedGold(ChestInteractionAttempt attempt,GoldReceipt receipt)
    {
        var dd=_scopeDd;
        if (dd==null || IsDisposed || _ctx==null || _ctx.Duty.IsTransitioning ||
            _ctx.Duty.DungeonId!=DungeonId || _ctx.Duty.Floor!=Floor ||
            dd->DeepDungeonId!=DungeonId || dd->Floor!=Floor || attempt!=CurrentInteractionAttempt ||
            attempt.Waypoint.Kind!=FloorChestKind.Gold || !receipt.Matches(attempt,DungeonId,Floor,Generation) ||
            !FixedPartyItemPolicy.AllowsAutomaticFloorItems(_ctx.FarmingPlan?.FixedParty??FixedPartyOptions.Disabled))
        {
            receipt.Report("scope-mismatch");
            return ChestOvercapProgress.PolicySkipped;
        }
        if (receipt.AwaitingReopen)return ChestOvercapProgress.Ready;
        bool busy=ItemUse.Pending!=null || Service.Condition[ConditionFlag.InCombat] || _ctx.Duty.StateReadFailed;
        uint? observed=receipt.Slot;
        int count=observed.HasValue ? FloorItemExecutor.CountStock(dd,(int)observed.Value) : -1;
        bool refresh=false;
        bool usable=!busy && !receipt.Spent && count==3 && observed is { } candidate &&
            !Items.HasSpentOnChest(attempt.EntityId,candidate) && CanUseGoldOvercapRelief(candidate,dd,out refresh);
        var step=receipt.Decide(count,busy,usable);
        switch(step)
        {
            case GoldStep.Skip:
                if(observed==null || receipt.Reopened || receipt.Spent || count!=3)
                    attempt.GoldCapacityDeferred=true;
                receipt.Report("policy-skipped",count);
                return ChestOvercapProgress.PolicySkipped;
            case GoldStep.Reopen:
                receipt.PrepareReopen(attempt);
                return receipt.AwaitingReopen ? ChestOvercapProgress.Ready : ChestOvercapProgress.Waiting;
            case GoldStep.Spend:
                var current=ObjectEvidence.Current;
                if (!current.Available || !current.Chests.Any(ch=>ch.Kind==FloorChestKind.Gold &&
                    ch.Object.EntityId==attempt.EntityId && receipt.SameObject(ch.Object.GameObjectId) && ch.Object.IsTargetable &&
                    Vector3.DistanceSquared(ch.Object.Position,attempt.Waypoint.Position)<.25f))
                {
                    receipt.Report("wait-same-entity",count);
                    return ChestOvercapProgress.Waiting;
                }
                if (observed is { } slot && !ItemUse.DispatchedThisUpdate && CanAttemptPomanderUse() &&
                    (refresh ? attempt.OwnsGold(slot,attempt.EntityId) && Items.RefreshFromGold(dd,slot,attempt.EntityId)
                        : TryUsePomander(slot,dd,"gold overcap relief ("+DescribePomanderSlot(slot)+")",FloorItemUsePurpose.GoldChestOvercap)))
                {
                    receipt.MarkSpent();
                    Items.RecordChestSpend(attempt.EntityId,slot);
                }
                else receipt.Report("dispatch-deferred",count);
                break;
            default:receipt.Report(busy?"protected":"wait-inventory",count);break;
        }
        return ChestOvercapProgress.Waiting;
    }

    private ChestOvercapProgress DeferSilver(ChestInteractionAttempt attempt, string reason)
    {
        attempt.SilverCapacityDeferred = true;
        if (_ctx != null) RecordReplayEvent("silver-overcap-deferred",new { dungeon= DungeonId, floor=Floor, attempt.EntityId,
            row=attempt.PendingSilverOvercapStoneRowId, reason, attempt.NativeDispatchCount });
        return ChestOvercapProgress.PolicySkipped;
    }

    private unsafe ChestOvercapProgress ResolveCoordChestOvercap(ChestInteractionAttempt attempt)
	{
        if(attempt.NeedsGoldRetry)return ResolveTrackedGold(attempt,attempt.Gold!);
        if(TwTrace.Enabled && attempt.Waypoint.Kind==FloorChestKind.Gold)
        {
            // No capped slot means slow confirmation is not a capacity failure.
            // Leave ordinary distance/offset recovery alone in that case.
            var live=_scopeDd;
            attempt.GoldSlotsKnownFree=live!=null && live->DeepDungeonId==DungeonId &&
                live->Floor==Floor && live->Items.Length>=16;
            for(int i=0;attempt.GoldSlotsKnownFree && i<16;i++)
                if(live->Items[i].Count>=3)attempt.GoldSlotsKnownFree=false;
        }
        if(TwTrace.Enabled && attempt.PendingGoldOvercapSlotIndex.HasValue)
        {
            TwTrace.Emit("tw-chest-result",new { stage="unbound-overflow",attempt.EntityId },"unbound-gold","rejected");
            return ChestOvercapProgress.PolicySkipped;
        }
		if (!attempt.PendingGoldOvercapSlotIndex.HasValue && !attempt.PendingSilverOvercapStoneRowId.HasValue)
		{
			// Even aggressive interaction must allow a real inventory reply before
			// another dispatch. A missing notice is never permission to spend.
			if (attempt.Waypoint.Kind == FloorChestKind.Silver && attempt.EntityId != 0 &&
				attempt.NativeDispatchCount > 0 && !attempt.AwaitingSilverReopen && _scopeDd != null &&
				_scopeDd->DeepDungeonId is 2 or 3 or 4 && SiteSearchBoundary.ReadStoneCount(_scopeDd) == 3)
			{
				if (DateTime.UtcNow - attempt.InteractionStartedAtUtc < TimeSpan.FromMilliseconds(800))
					return ChestOvercapProgress.Waiting;
				if (SilverChestOvercapPolicy.DeferWithoutReceipt(DungeonId,3,attempt.NativeDispatchCount,
					attempt.AwaitingSilverReopen,attempt.AcceptanceRecorded))
					return DeferSilver(attempt,"full-without-receipt");
			}
			return ChestOvercapProgress.Ready;
		}
		if (_ctx?.FarmingPlan?.TeamMember == true) return ChestOvercapProgress.PolicySkipped;
		InstanceContentDeepDungeon* scopeDd = _scopeDd;
		if (scopeDd == null)
		{
			return ChestOvercapProgress.Waiting;
		}
		if (attempt.PendingGoldOvercapSlotIndex.HasValue)
		{
            if(!OvercapSlotAllowed(attempt.PendingGoldOvercapSlotIndex.Value,scopeDd))
                return ChestOvercapProgress.PolicySkipped;
			uint? pendingGoldOvercapSlotIndex = attempt.PendingGoldOvercapSlotIndex;
			uint valueOrDefault = pendingGoldOvercapSlotIndex.GetValueOrDefault();
			if (_pomanderManager.GetCount(valueOrDefault) < 3)
			{
				attempt.PendingGoldOvercapSlotIndex = null;
				attempt.NextInteractAt = DateTime.MinValue;
				return ChestOvercapProgress.Ready;
			}
			if (ItemUse.Pending != null)
			{
				return ChestOvercapProgress.Waiting;
			}
			if (!CanUseGoldOvercapRelief(valueOrDefault,scopeDd,out bool refresh))
			{
				return ChestOvercapProgress.PolicySkipped;
			}
            if (refresh)
            {
                if (!LiveGoldSource(attempt,valueOrDefault,scopeDd)) return ChestOvercapProgress.PolicySkipped;
                if (Items.RefreshFromGold(scopeDd,valueOrDefault,attempt.GoldEntity))
                    Items.RecordChestSpend(attempt.GoldEntity,valueOrDefault);
                return ChestOvercapProgress.Waiting;
            }
            if (!Items.MayRetryChest(attempt.EntityId,valueOrDefault)) return ChestOvercapProgress.PolicySkipped;
            if (!ItemUse.DispatchedThisUpdate && CanAttemptPomanderUse() && !Service.Condition[ConditionFlag.InCombat] &&
                TryUsePomander(valueOrDefault, scopeDd, "gold overcap relief (" + DescribePomanderSlot(valueOrDefault) + ")", FloorItemUsePurpose.GoldChestOvercap))
                Items.RecordChestSpend(attempt.EntityId,valueOrDefault);
		}
		else
		{
			if (attempt.SilverReliefIssued && ItemUse.Pending != null) return ChestOvercapProgress.Waiting;
			if (SiteSearchBoundary.ReadStoneCount(scopeDd) < 3)
			{
				attempt.PrepareSilverReopen();
				return ChestOvercapProgress.Ready;
			}
			if (!DeepDungeonFloorItemUsePolicy.CanUseStones(scopeDd->DeepDungeonId, scopeDd->DeepDungeonBanId))
				return DeferSilver(attempt,"floor-sealed");
			if (IsDisposed || CurrentInteractionAttempt != attempt || scopeDd->Floor != Floor ||
				scopeDd->DeepDungeonId != DungeonId || _ctx == null || _ctx.Duty.IsTransitioning ||
				_ctx.Duty.StateReadFailed) return ChestOvercapProgress.Waiting;
			if (ItemUse.Pending != null || attempt.SilverReliefIssued || Service.Condition[ConditionFlag.InCombat])
				return ChestOvercapProgress.Waiting;
			if (attempt.EntityId == 0 || Items.HasSpentOnChest(attempt.EntityId, StrategyBook.StoneBase))
				return DeferSilver(attempt,"no-new-spend");
			byte b = SelectSilverOvercapStone(scopeDd);
			if (b==0 && DungeonId!=4) return DeferSilver(attempt,"no-eligible-relief");
            // Recheck the actual chest before attempting any shared inventory relief.
			var current = ObjectEvidence.Current;
			if (!current.Available || !current.Chests.Any(ch => ch.Kind == FloorChestKind.Silver &&
				ch.Object.EntityId == attempt.EntityId && ch.Object.IsTargetable &&
				Vector3.DistanceSquared(ch.Object.Position,attempt.Waypoint.Position)<.25f))
				return ChestOvercapProgress.Waiting;
			string reason = DungeonId switch { 2 => "silver overcap relief (HoH magicite)",
				3 => "silver overcap relief (EO demiclone)", _ => "silver overcap relief (serenity incense)" };
			if (ItemUse.DispatchedThisUpdate || !CanAttemptPomanderUse()) return ChestOvercapProgress.Waiting;
			if (b==0)
        {
            if (DungeonId!=4 || !Items.TryFullIncense(scopeDd,Survey))
                return DeferSilver(attempt,"no-eligible-relief");
        }
        else if (!TryDispatchFloorStone(b,scopeDd,reason,FloorItemUsePurpose.SilverChestOvercap))
            return DeferSilver(attempt,"relief-rejected");
			Items.RecordChestSpend(attempt.EntityId, StrategyBook.StoneBase);
			attempt.SilverReliefIssued = true;
			if (scopeDd->DeepDungeonId == 2) _magiciteAwaitingRelease = true;
		}
		return ChestOvercapProgress.Waiting;
	}

	private bool IsSightUseBlocked()
	{
		return SightUseStateMachine.PreventsAutomaticUse(_chatWatchers?.SightState ?? SightUseState.None);
	}

	private unsafe void TryUseImmediateIntuition(InstanceContentDeepDungeon* dd)
	{
		if (dd == null)
		{
			return;
		}
		if (!EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(dd->DeepDungeonId, HoardIntuitionImmediatePolicy.SlotIndex, _ctx?.FarmingPlan?.Mode))
		{
			return;
		}
		HoardIntuitionImmediateSnapshot snapshot = BuildImmediateIntuitionSnapshot(dd);
		HoardIntuitionImmediateDecision decision = HoardIntuitionImmediatePolicy.Decide(in snapshot);
		if (decision.ShouldUse)
		{
			if (TryUsePomander(HoardIntuitionImmediatePolicy.SlotIndex, dd, "immediate intuition"))
			{
				_lastImmediateIntuitionSkipReason = null;
				_lastImmediateIntuitionSkipLogAtUtc = DateTime.MinValue;
				return;
			}
			LogImmediateIntuitionSkip(dd, "dispatch-failed", in snapshot);
			return;
		}
		LogImmediateIntuitionSkip(dd, decision.SkipReason, in snapshot);
	}

	internal static bool UseImmediateIntuition(FarmingPlan? plan, bool configured) =>
		plan?.IsTeam == true ? plan.Mode == FarmingMode.Hoard && !plan.TeamMember : configured;

	private unsafe HoardIntuitionImmediateSnapshot BuildImmediateIntuitionSnapshot(InstanceContentDeepDungeon* dd)
	{
		FloorKnowledge? floor = _ctx?.Knowledge.Floor;
		FarmingPlan? plan = _ctx?.FarmingPlan;
		return new HoardIntuitionImmediateSnapshot(
			Mode: plan?.Mode ?? FarmingMode.DeepProgression,
			BandedEnabled: plan?.BandedEnabled == true || (plan is { Mode:FarmingMode.Hoard, TeamMember:false }
                && _ctx?.Configuration.SearchHoardWithIntuitionOnly==true),
			IsBossFloor: _ctx?.Duty.IsBossFloor ?? false,
			IsInDuty: _ctx?.Duty.IsInDuty ?? false,
			HasChatWatchers: _chatWatchers != null,
			HasFloor: floor != null,
			CanAttemptPomanderUse: CanAttemptPomanderUse(),
			IntuitionUsable: IsPomanderAvailableForFloorUse(HoardIntuitionImmediatePolicy.SlotIndex),
			NativeIntuitionActive: _nativeIntuitionActive,
			IntuitionActive: _pomanderManager.IsActive(HoardIntuitionImmediatePolicy.SlotIndex),
			AwaitingInheritedIntuition: Survey.AwaitingInheritedIntuition,
			HasCurrentFloorIntuitionUse: floor?.HasCurrentFloorIntuitionUse ?? false,
			HoardOpportunity: DeepDungeonFloorsetTracker.GetCurrentOpportunity(dd->DeepDungeonId, dd->Floor),
			HoardAcquired: floor?.HoardAcquired ?? false,
			HasPendingHoardChest: floor?.HasPendingHoardChest ?? false,
			HoardRetryResolvedOrExhausted: floor?.HoardChestRetry.HasResolvedOrExhausted ?? false,
			ChatSaysHoard: floor?.ChatSaysHoard ?? false,
			ChatSaysNoHoard: floor?.ChatSaysNoHoard ?? false,
			InheritedNoHoardInferred: floor?.InheritedNoHoardInferred ?? false,
			ExactHoardPositionKnown: floor?.ExactHoardPosition.HasValue ?? false,
			ObservedBandedCount: floor?.ObservedBandedPositions.Count ?? 0,
			EvidenceState: floor?.EvidenceState ?? HoardEvidenceState.Disabled,
			ImmediateIntuitionEnabled: UseImmediateIntuition(plan, _ctx?.Configuration.PreferSightOverIntuition ?? true));
	}

	private unsafe void LogImmediateIntuitionSkip(InstanceContentDeepDungeon* dd, string skipReason, in HoardIntuitionImmediateSnapshot snapshot)
	{
		if (string.Equals(skipReason, "immediate-intuition-disabled", StringComparison.Ordinal))
		{
			return;
		}
		if (snapshot.Mode != FarmingMode.Hoard || snapshot.IsBossFloor)
		{
			return;
		}
		int count13 = _pomanderManager.GetCount(HoardIntuitionImmediatePolicy.SlotIndex);
		if (count13 <= 0)
		{
			return;
		}
		DateTime utcNow = DateTime.UtcNow;
		if (string.Equals(_lastImmediateIntuitionSkipReason, skipReason, StringComparison.Ordinal) && utcNow - _lastImmediateIntuitionSkipLogAtUtc < ImmediateIntuitionSkipLogInterval)
		{
			return;
		}
		_lastImmediateIntuitionSkipReason = skipReason;
		_lastImmediateIntuitionSkipLogAtUtc = utcNow;
		Service.Log.Info($"[HoardIntuition] floor={dd->Floor} skipReason={skipReason} count13={count13} nativeIntuitionActive={snapshot.NativeIntuitionActive} isActive13={snapshot.IntuitionActive} awaitingInherited={snapshot.AwaitingInheritedIntuition} hasCurrentFloorUse={snapshot.HasCurrentFloorIntuitionUse} opportunity={snapshot.HoardOpportunity} evidenceState={snapshot.EvidenceState} hoardAcquired={snapshot.HoardAcquired} hasPendingChest={snapshot.HasPendingHoardChest} observedBanded={snapshot.ObservedBandedCount} canAttempt={snapshot.CanAttemptPomanderUse}");
	}

	private unsafe void TryUseFloorInitPomander(InstanceContentDeepDungeon* dd)
	{
		if (dd == null)
		{
			return;
		}
		if (_chatWatchers == null)
		{
			return;
		}
		if (Items.TryConfigured(dd, survey: Survey)) return;
		if (_ctx?.FarmingPlan?.Mode == FarmingMode.HoardDiscovery)
		{
			TryUseHoardDiscoveryPomander(dd);
			return;
		}
		FloorInitSnapshot snapshot = BuildFloorInitSnapshot(dd, HasHarmfulFloorEffect(dd));
		if (!DungeonCatalog.SupportsNaturalPtStones(dd->DeepDungeonId) || !EurekaOrthosPolicy.AllowsAutomaticStone(dd->DeepDungeonId, 2, FloorItemExecutor.ToOrthosStonePurpose(FloorItemUsePurpose.NaturalPassageMazeroot)) || !ShouldUseNaturalMazerootForHoardExploration(in snapshot) || !Survey.TryUseNaturalMazeroot(dd, "S1 Sight fallback with 敏慧"))
		{
			FloorInitDecision floorInitDecision = FloorInitPlanner.Decide(in snapshot);
			if (floorInitDecision.ShouldUse && floorInitDecision.SlotIndex.HasValue && EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(dd->DeepDungeonId, floorInitDecision.SlotIndex.Value, _ctx?.FarmingPlan?.Mode))
			{
				TryUsePomander(floorInitDecision.SlotIndex.Value, dd, floorInitDecision.Reason);
			}
		}
	}

	private bool ShouldUseNaturalMazerootForHoardExploration(in FloorInitSnapshot snapshot)
	{
		bool flag = _ctx?.Duty.PassageOpen ?? false;
		if (snapshot.CanAttemptPomanderUse && snapshot.BandedEnabled && !snapshot.HasOpenedHoardThisFloor && FloorsetHoardDistributionPolicy.AllowsHoardPomander(snapshot.HoardOpportunity) && !snapshot.IntuitionActive && !snapshot.IntuitionUsable && !snapshot.SightUseBlocked && !snapshot.SightActive && (!flag || !snapshot.SightUsable))
		{
			return GetStoneCountAvailableForFloorUse(2) > 0;
		}
		return false;
	}

	private unsafe bool TryUseHoardDiscoveryPomander(InstanceContentDeepDungeon* dd)
	{
		if (dd == null || _chatWatchers == null)
		{
			return false;
		}
		FloorKnowledge? floorKnowledge = _ctx?.Knowledge?.Floor;
		bool canUsePomanders = DeepDungeonFloorItemUsePolicy.CanUsePomanders(dd->DeepDungeonBanId);
		HoardDiscoveryPomanderSnapshot discoverySnapshot = new HoardDiscoveryPomanderSnapshot(
			CanAttemptPomanderUse: CanAttemptPomanderUse(),
			CanUsePomandersOnFloor: canUsePomanders,
			HasHarmfulFloorEffect: HasHarmfulFloorEffect(dd),
			HasFoundHoardThisFloor: HasFoundHoardThisFloor(floorKnowledge),
			IntuitionActive: _nativeIntuitionActive || _pomanderManager.IsActive(FloorInitPlanner.IntuitionPomanderSlotIndex),
			UsedIntuitionThisFloor: floorKnowledge?.HasCurrentFloorIntuitionUse ?? false,
			ChatSaysHoard: floorKnowledge?.ChatSaysHoard ?? false,
			ChatSaysNoHoard: floorKnowledge?.ChatSaysNoHoard ?? false,
			ExactHoardPositionKnown: floorKnowledge?.ExactHoardPosition.HasValue ?? false,
			IntuitionUsable: canUsePomanders && IsPomanderAvailableForFloorUse(FloorInitPlanner.IntuitionPomanderSlotIndex),
			SerenityUsable: (!canUsePomanders || !Items.Smart) && Items.CanCleanse(dd),
			SightUsable: canUsePomanders && IsPomanderAvailableForFloorUse(FloorInitPlanner.SightPomanderSlotIndex),
			SightActive: _pomanderManager.IsActive(FloorInitPlanner.SightPomanderSlotIndex),
			SightUseBlocked: IsSightUseBlocked());
		FloorInitDecision decision = HoardDiscoveryPomanderPolicy.Decide(in discoverySnapshot);
		if (decision.ShouldUse && decision.SlotIndex.HasValue)
		{
			return TryUsePomander(decision.SlotIndex.Value, dd, decision.Reason);
		}
		return false;
	}

	private unsafe void TryUseGeneralAutoPomander(InstanceContentDeepDungeon* dd)
	{
		if (dd == null)
		{
			return;
		}
        var attempt = CurrentInteractionAttempt;
        bool overflow = attempt?.PendingGoldOvercapSlotIndex.HasValue == true ||
            attempt?.PendingSilverOvercapStoneRowId.HasValue == true;
        if (overflow && !SmartItemPolicy.OvercapCanYield(ItemUse.Pending != null,Service.Condition[ConditionFlag.InCombat],
            EnemyChaseHelper.CountAggroedHostiles(),Items.Smart && Items.Policy.Urgent)) return;
        if (ItemUse.Pending != null) return;

        // Combat interrupts an unissued relief request. Keep the original chest
        // and do not issue a second item while waiting for confirmation.
        if (EurekaOrthosPolicy.IsEurekaOrthos(dd->DeepDungeonId) && Items.DefaultStormsTiming() &&
            TryUsePomander(EurekaOrthosPolicy.StormsPomanderSlotIndex,dd,"EO storms (3+ aggroed mobs)",
                FloorItemUsePurpose.EurekaOrthosStormsEmergency)) return;
        if (Items.TrySmartNormal(dd,Survey,emergencyOnly:overflow)) return;
        if (overflow)
        {
            if (Items.TryConfigured(dd,survey:Survey,emergencyOnly:true)) return;
            if (HasLocalPlayerStatus(1087)) TryUsePomander(7,dd,"combat purity during chest relief");
            return;
        }
        TryUseImmediateIntuition(dd);
        if (Items.TryConfigured(dd, survey: Survey)) return;
		if (_ctx?.FarmingPlan?.Mode == FarmingMode.HoardDiscovery)
		{
			TryUseHoardDiscoveryPomander(dd);
			return;
		}
		GeneralAutoPomanderDecision generalAutoPomanderDecision = GeneralAutoPomanderPlanner.Decide(BuildGeneralAutoPomanderSnapshot(allowStatusOverlap: false, HasHarmfulFloorEffect(dd)));
		if (generalAutoPomanderDecision.ShouldUse && generalAutoPomanderDecision.SlotIndex.HasValue && EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(dd->DeepDungeonId, generalAutoPomanderDecision.SlotIndex.Value, _ctx?.FarmingPlan?.Mode) && TryUsePomander(generalAutoPomanderDecision.SlotIndex.Value, dd, generalAutoPomanderDecision.Reason))
		{
			return;
		}
		FloorKnowledge floorKnowledge = _ctx?.Knowledge?.Floor;
		bool flag = floorKnowledge == null || HasFoundHoardThisFloor(floorKnowledge) || floorKnowledge.ChatSaysNoHoard || floorKnowledge.InheritedNoHoardInferred;
		if (!flag)
		{
			HoardEvidenceState evidenceState = floorKnowledge.EvidenceState;
			bool flag2 = (((uint)evidenceState <= 3u || (uint)(evidenceState - 5) <= 4u) ? true : false);
			flag = flag2;
		}
		if (!flag)
		{
			RoomFinishPomanderDecision roomFinishPomanderDecision = RoomFinishPomanderPlanner.Decide(BuildRoomFinishPomanderSnapshot(dd));
			if (roomFinishPomanderDecision.Kind == RoomFinishPomanderDecisionKind.Use && roomFinishPomanderDecision.SlotIndex.HasValue)
			{
				TryUsePomander(roomFinishPomanderDecision.SlotIndex.Value, dd, roomFinishPomanderDecision.Reason);
			}
		}
	}

	private static bool HasFoundHoardThisFloor(FloorKnowledge? floorKnowledge)
	{
		return floorKnowledge != null
			&& (floorKnowledge.HoardAcquired
				|| floorKnowledge.HasPendingHoardChest
				|| floorKnowledge.HoardChestRetry.HasResolvedOrExhausted
				|| floorKnowledge.ObservedBandedPositions.Count > 0);
	}

	private unsafe FloorInitSnapshot BuildFloorInitSnapshot(InstanceContentDeepDungeon* dd, bool hasHarmfulFloorEffect)
	{
		bool flag = DeepDungeonFloorItemUsePolicy.CanUsePomanders(dd->DeepDungeonBanId);
		FloorKnowledge floorKnowledge = _ctx?.Knowledge?.Floor;
		return new FloorInitSnapshot
		{
			CanAttemptPomanderUse = CanAttemptPomanderUse(),
			BandedEnabled = SnapshotRunOptions().BandedEnabled,
			HasOpenedHoardThisFloor = HasFoundHoardThisFloor(floorKnowledge),
			HoardOpportunity = DeepDungeonFloorsetTracker.GetCurrentOpportunity(dd->DeepDungeonId, dd->Floor),
			IntuitionActive = _nativeIntuitionActive,
			UsedIntuitionThisFloor = (floorKnowledge?.HasCurrentFloorIntuitionUse ?? false),
			SightUseBlocked = IsSightUseBlocked(),
			IntuitionUsable = (flag && IsPomanderAvailableForFloorUse(13u)),
			SightUsable = (flag && IsPomanderAvailableForFloorUse(1u)),
			SightActive = _pomanderManager.IsActive(1u),
			AffluenceUsable = (flag && IsPomanderAvailableForFloorUse(4u)),
			StrengthUsable = (flag && CombatBuffUsable(2u)),
			SteelUsable = (flag && CombatBuffUsable(3u)),
			PurityUsable = (flag && IsPomanderAvailableForFloorUse(7u)),
			SerenityUsable = hasHarmfulFloorEffect && Items.CanCleanse(dd),
			RaisingUsable = (flag && IsPomanderAvailableForFloorUse(14u)),
			AffluenceActive = _pomanderManager.IsActive(4u),
			RaisingActive = _pomanderManager.IsActive(14u),
			HasStrengthStatus = HasLocalPlayerStatus(687u),
			HasSteelStatus = HasLocalPlayerStatus(1100u),
			HasCurseStatus = HasLocalPlayerStatus(1087u),
			HasHarmfulFloorEffect = hasHarmfulFloorEffect,
			NextFloorIsMob = SmartItemPolicy.HasNextMob(dd->DeepDungeonId,dd->Floor,_ctx?.FarmingPlan?.Mode),
			SpeedLeveling = _ctx?.FarmingPlan?.Mode == FarmingMode.SpeedLeveling,
			SafetyUsable = (flag && IsPomanderAvailableForFloorUse(0u)),
			SafetyActive = _pomanderManager.IsActive(0u),
			FlightUsable = (flag && _ctx?.FarmingPlan?.Mode != FarmingMode.DeepProgression && IsPomanderAvailableForFloorUse(5u)),
			FortuneUsable = (flag && IsPomanderAvailableForFloorUse(8u)),
			HasteUsable = (flag && dd->DeepDungeonId == 4 && CombatBuffUsable(11u)),
			FlightActive = _pomanderManager.IsActive(5u),
			FortuneActive = _pomanderManager.IsActive(8u),
			HasHasteStatus = (_pomanderManager.IsActive(11u) || HasLocalPlayerStatus(4718u))
		};
	}

	private unsafe GeneralAutoPomanderSnapshot BuildGeneralAutoPomanderSnapshot(bool allowStatusOverlap, bool hasHarmfulFloorEffect = false)
	{
		EventFramework* ptr = EventFramework.Instance();
		InstanceContentDeepDungeon* ptr2 = ((ptr != null) ? ptr->GetInstanceContentDeepDungeon() : null);
		return new GeneralAutoPomanderSnapshot
		{
			CanAttemptPomanderUse = CanAttemptPomanderUse(),
			AffluenceUsable = IsPomanderAvailableForFloorUse(4u),
			StrengthUsable = CombatBuffUsable(2u, allowStatusOverlap),
			SteelUsable = CombatBuffUsable(3u, allowStatusOverlap),
			PurityUsable = IsPomanderAvailableForFloorUse(7u),
			SerenityUsable = hasHarmfulFloorEffect && ptr2!=null && Items.CanCleanse(ptr2),
			RaisingUsable = IsPomanderAvailableForFloorUse(14u),
			AffluenceActive = _pomanderManager.IsActive(4u),
			RaisingActive = _pomanderManager.IsActive(14u),
			HasStrengthStatus = HasLocalPlayerStatus(687u),
			HasSteelStatus = HasLocalPlayerStatus(1100u),
			HasCurseStatus = HasLocalPlayerStatus(1087u),
			HasHarmfulFloorEffect = hasHarmfulFloorEffect,
			AllowStatusOverlap = allowStatusOverlap,
			FlightUsable = _ctx?.FarmingPlan?.Mode != FarmingMode.DeepProgression && IsPomanderAvailableForFloorUse(5u),
			FortuneUsable = IsPomanderAvailableForFloorUse(8u),
			HasteUsable = (ptr2 != null && ptr2->DeepDungeonId == 4 && CombatBuffUsable(11u, allowStatusOverlap)),
			FlightActive = _pomanderManager.IsActive(5u),
			FortuneActive = _pomanderManager.IsActive(8u),
			HasHasteStatus = (_pomanderManager.IsActive(11u) || HasLocalPlayerStatus(4718u)),
			NextFloorIsMob = ptr2 != null && SmartItemPolicy.HasNextMob(ptr2->DeepDungeonId,ptr2->Floor,_ctx?.FarmingPlan?.Mode),
			PassageOpen = (_ctx?.Duty.PassageOpen ?? false),
			SpeedLeveling = _ctx?.FarmingPlan?.Mode == FarmingMode.SpeedLeveling,
			SafetyUsable = IsPomanderAvailableForFloorUse(0u),
			SafetyActive = _pomanderManager.IsActive(0u),
			SightUsable = IsPomanderAvailableForFloorUse(1u),
			SightActive = _pomanderManager.IsActive(1u),
			SightUseBlocked = IsSightUseBlocked()
		};
	}

	private bool ShouldUseGoldChestOvercapPomander(uint slotIndex)
	{
		if (_chatWatchers == null)
		{
			return false;
		}
		if (!GeneralAutoPomanderPlanner.ShouldUseSlot(BuildGeneralAutoPomanderSnapshot(allowStatusOverlap: true), slotIndex))
		{
			return slotIndex switch
			{
				13u => ShouldUseGoldChestOvercapHoardPomander(slotIndex), 
				1u => ShouldUseGoldChestOvercapHoardPomander(slotIndex), 
				_ => false, 
			};
		}
		return true;
	}

	private bool ShouldUseGoldChestOvercapHoardPomander(uint slotIndex)
	{
		if (_chatWatchers != null && !IsPomanderBlockedForFloor(slotIndex) && SnapshotRunOptions().BandedEnabled)
		{
			FloorKnowledge? floor = _ctx.Knowledge.Floor;
			if (!FloorItemExecutor.HoardAlreadyKnown(floor, sight:slotIndex==1) && FloorsetHoardDistributionPolicy.AllowsHoardPomander(DeepDungeonFloorsetTracker.GetCurrentOpportunity(_ctx?.Duty.DungeonId ?? 4u, _ctx?.Duty.Floor ?? 0)))
			{
				return slotIndex switch
				{
					13u => !_nativeIntuitionActive, 
					1u => !_nativeIntuitionActive && !IsSightUseBlocked() && !_pomanderManager.IsActive(1u), 
					_ => false, 
				};
			}
		}
		return false;
	}

	private unsafe RoomFinishPomanderSnapshot BuildRoomFinishPomanderSnapshot(InstanceContentDeepDungeon* dd)
	{
		bool flag = DeepDungeonFloorItemUsePolicy.CanUsePomanders(dd->DeepDungeonBanId);
		DeepDungeonFloorsetTracker.TryGetCurrentFloorsetState(dd->Floor, out var state);
		FloorKnowledge floorKnowledge = _ctx?.Knowledge?.Floor;
		return new RoomFinishPomanderSnapshot
		{
			CanAttemptPomanderUse = CanAttemptPomanderUse(),
			BandedEnabled = SnapshotRunOptions().BandedEnabled,
			HasOpenedHoardThisFloor = HasFoundHoardThisFloor(floorKnowledge),
			FloorsetBandedCount = (dd->DeepDungeonId == 4u ? state.TotalHoardCount : 0),
			HoardOpportunity = FloorsetHoardDistributionPolicy.DecideForDungeon(dd->DeepDungeonId, in state, dd->Floor),
			IntuitionActive = _nativeIntuitionActive,
			UsedIntuitionThisFloor = (floorKnowledge?.HasCurrentFloorIntuitionUse ?? false),
			SightUseBlocked = IsSightUseBlocked(),
			IntuitionUsable = (flag && IsPomanderAvailableForFloorUse(13u)),
			SightUsable = (flag && IsPomanderAvailableForFloorUse(1u)),
			SightActive = _pomanderManager.IsActive(1u),
			IntuitionCount = _pomanderManager.GetCount(13u),
			RemainingMobFloors = GetRemainingMobFloorCount(dd)
		};
	}

	private unsafe static bool HasHarmfulFloorEffect(InstanceContentDeepDungeon* dd)
	{
		if (dd == null)
		{
			return false;
		}
		return DeepDungeonFloorEffectPolicy.HasHarmfulSerenityRemovableEffect(dd->DeepDungeonStatusId, dd->DeepDungeonBanId, dd->DeepDungeonDangerId);
	}

	internal static bool HasLocalPlayerStatus(uint statusId)
	{
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null)
		{
			return false;
		}
		foreach (IStatus status in localPlayer.StatusList)
		{
			if (status.StatusId == statusId)
			{
				return true;
			}
		}
		return false;
	}

	private bool CanAttemptPomanderUse()
	{
		return FloorItemExecutor.CanAttemptPomanderUse(Items);
	}

	private bool IsPomanderAvailableForFloorUse(uint slotIndex)
	{
		return Items.IsPomanderAvailableForFloorUse(slotIndex);
	}

	private bool IsPomanderBlockedForFloor(uint slotIndex)
	{
		return Items.IsPomanderBlockedForFloor(slotIndex);
	}

	private bool IsStoneBlockedForFloor(byte stoneId)
	{
		return Items.IsStoneBlockedForFloor(stoneId);
	}

	private int GetStoneCountAvailableForFloorUse(byte stoneId)
	{
		return Items.GetStoneCountAvailableForFloorUse(stoneId);
	}

	private unsafe bool TryUsePomander(uint slotIndex, InstanceContentDeepDungeon* dd, string reason, FloorItemUsePurpose purpose = FloorItemUsePurpose.Automatic)
	{
		return Items.TryUsePomander(slotIndex, dd, reason, purpose);
	}

	private unsafe bool TryDispatchFloorStone(byte stoneId, InstanceContentDeepDungeon* dd, string reason, FloorItemUsePurpose purpose)
	{
		if (dd == null || !EurekaOrthosPolicy.AllowsAutomaticStone(dd->DeepDungeonId, stoneId, FloorItemExecutor.ToOrthosStonePurpose(purpose), _ctx?.FarmingPlan?.Mode))
		{
			return false;
		}
		return Items.TryDispatchFloorStone(stoneId, dd, reason, purpose);
	}

	internal unsafe void ResolvePendingFloorItemUse(InstanceContentDeepDungeon* dd)
	{
		FloorItemUseResolution? floorItemUseResolution = Items.ResolvePending(dd);
		if (floorItemUseResolution.HasValue)
		{
			FloorItemUseResolution valueOrDefault = floorItemUseResolution.GetValueOrDefault();
			if (valueOrDefault.Decision == FloorItemUseConfirmationDecisionKind.Confirmed)
			{
				ApplyConfirmedFloorItemUse(dd, valueOrDefault.Pending, valueOrDefault.CurrentCount);
			}
			else if (valueOrDefault.Decision == FloorItemUseConfirmationDecisionKind.Exhausted)
			{
				ApplyExhaustedFloorItemUse(valueOrDefault.Pending);
			}
		}
	}

	private unsafe void ApplyConfirmedFloorItemUse(InstanceContentDeepDungeon* dd, PendingFloorItemUse pending, int currentCount)
	{
		if (pending.Key.Kind == FloorItemUseKind.Pomander)
		{
			uint itemId = pending.Key.ItemId;
			_ctx?.Knowledge.Floor?.RecordConfirmedPomanderUse(itemId);
			switch (itemId)
			{
			case 13u:
				_chatWatchers?.MarkIntuitionUsedThisFloor();
				RecordNativeIntuitionState("after-intuition-use:" + pending.Reason + ":confirmed", force: true);
				break;
			case 1u:
				_chatWatchers?.MarkSightAttemptedThisFloor();
				Survey.ApplyConfirmedNaturalReveal(pending, SightResearchRevealResource.Sight);
				break;
			}
			Service.Log.Info($"[FloorPhase] Confirmed pomander slot {itemId} use ({pending.Reason}) on floor {dd->Floor}");
			RecordReplayEvent("pomander-used", new
			{
				floor = dd->Floor,
				slotIndex = itemId,
				reason = pending.Reason,
				attempt = pending.AttemptNumber,
				countBeforeDispatch = pending.CountBeforeDispatch,
				currentCount = currentCount,
				intuitionAttemptId = pending.IntuitionAttemptId
			});
		}
		else
		{
			_ctx?.Knowledge.Floor?.RecordConfirmedStoneUse(pending.Key.ItemId);
			byte b = (byte)pending.Key.ItemId;
			if (dd->DeepDungeonId == 4 && (b == 1 || b == 2))
			{
				FarmingPassageItemConfirmed = true;
			}
			if (dd->DeepDungeonId == 4 && b == 2)
			{
				_chatWatchers?.ConfirmSightThisFloor("MazerootUseConfirmed");
			}
			switch (pending.Purpose)
			{
			case FloorItemUsePurpose.NaturalReveal:
				_chatWatchers?.MarkSightAttemptedThisFloor();
				Survey.ApplyConfirmedNaturalReveal(pending, SightResearchRevealResource.Mazeroot);
				break;
			case FloorItemUsePurpose.NaturalPoisonfruit:
				Survey.ObserveConfirmedStone(pending.Purpose);
				break;
			case FloorItemUsePurpose.NaturalPassageMazeroot:
				Survey.ObserveConfirmedStone(pending.Purpose);
				Survey.ApplyConfirmedNaturalReveal(pending, SightResearchRevealResource.Mazeroot);
				break;
			}
			string arg = ((dd->DeepDungeonId == 2) ? "magicite-used" : (EurekaOrthosPolicy.IsEurekaOrthos(dd->DeepDungeonId) ? "demiclone-used" : "incense-used"));
			Service.Log.Info($"[FloorPhase] Confirmed stone {b} use ({pending.Reason}) in dungeon {dd->DeepDungeonId} floor {dd->Floor}");
			RecordReplayEvent(arg, new
			{
				floor = dd->Floor,
				stoneId = b,
				reason = pending.Reason,
				attempt = pending.AttemptNumber,
				countBeforeDispatch = pending.CountBeforeDispatch,
				currentCount = currentCount
			});
		}
		RecordReplayEvent("floor-item-use-confirmed", new
		{
			floor = dd->Floor,
            explanation = FsdEngine.ItemConfirmationLine(dd->DeepDungeonId,dd->Floor,
                (int)pending.Key.ItemId+(pending.Key.Kind==FloorItemUseKind.Stone ? 100 : 0),
                pending.CountBeforeDispatch,currentCount),
			kind = pending.Key.Kind.ToString(),
			itemId = pending.Key.ItemId,
			purpose = pending.Purpose.ToString(),
			attempt = pending.AttemptNumber,
			countBeforeDispatch = pending.CountBeforeDispatch,
			currentCount = currentCount
		});
	}

	private void ApplyExhaustedFloorItemUse(PendingFloorItemUse pending)
	{
		FloorItemUseKey key = pending.Key;
		bool flag;
		if (key.Kind == FloorItemUseKind.Pomander)
		{
			uint itemId = key.ItemId;
			if (itemId == 1 || itemId == 13)
			{
				flag = true;
				goto IL_0027;
			}
		}
		flag = false;
		goto IL_0027;
		IL_0027:
		if (flag || pending.Purpose == FloorItemUsePurpose.NaturalReveal)
		{
			RequestPlanRefresh("floor-item-use-exhausted");
		}
		Survey.ObserveExhaustedItem(pending.Purpose);
	}

	private unsafe void ObserveHoardCount(InstanceContentDeepDungeon* dd, string checkpoint)
	{
		int hoardCount = dd->HoardCount;
		FloorKnowledge? floor = _ctx.Knowledge.Floor;
		int num = floor?.LatestHoardCount ?? hoardCount;
		bool flag = floor?.HoardAcquired ?? false;
		_ctx.Knowledge.ObserveHoardCount(hoardCount);
		bool flag2 = _ctx.Knowledge.Floor?.HoardAcquired ?? false;
		if (flag != flag2 && flag2)
		{
			RecordReplayEvent("hoard-acquired", new
			{
				floor = dd->Floor,
				hoardCount,
				previousHoardCount = num,
				checkpoint
			});
		}
		if (hoardCount != num || flag != flag2)
		{
			FloorChestEvidence? banded = null;
			FloorObjectEvidenceSnapshot current = ObjectEvidence.Current;
			if ((object)current != null && current.Available)
			{
				foreach (FloorChestEvidence chest in current.Chests)
				{
					if (chest.Kind == FloorChestKind.Banded)
					{
						banded = chest;
						break;
					}
				}
			}
			string bandedInfo = (banded.HasValue ? $"bandedEntity={banded.Value.Object.EntityId} bandedTargetable={banded.Value.Object.IsTargetable} bandedNativeState={(byte)banded.Value.State} bandedNativeFlags={(byte)banded.Value.Flags} bandedLifecycle={floor?.HoardChestRetry.Find(banded.Value.Object.Position)?.State}" : "banded=none");
			Service.Log.Info($"[HoardCountProbe] floor={dd->Floor} checkpoint={checkpoint} previous={num} current={hoardCount} acquiredBefore={flag} acquiredAfter={flag2} activeBandedPending={_ctx.Knowledge.Floor?.HoardChestRetry.HasPending} {bandedInfo}");
		}
		if (hoardCount > num)
		{
			RecordNativeIntuitionState("hoard-completed:" + checkpoint, force: true);
		}
	}

	private static string DescribePomanderSlot(uint slotIndex)
	{
		return slotIndex switch
		{
			0u => "safety", 
			1u => "sight", 
			2u => "strength", 
			3u => "steel", 
			4u => "affluence", 
			5u => "flight", 
			6u => "alteration", 
			7u => "purity", 
			8u => "fortune", 
			9u => "witching", 
			10u => "serenity", 
			11u => "unique-1", 
			12u => "unique-2", 
			13u => "intuition", 
			14u => "raising", 
			15u => "unique-3", 
			_ => $"slot {slotIndex}", 
		};
	}

	private unsafe int GetRemainingMobFloorCount(InstanceContentDeepDungeon* dd)
	{
		if (dd == null || !DungeonCatalog.TryGetByDungeonId(dd->DeepDungeonId, out DungeonData dungeon))
		{
			return 0;
		}
		int num = ((dungeon.TerritoryFloorRanges.Count > 0) ? dungeon.TerritoryFloorRanges.Values.Max(((int startFloor, int endFloor) x) => x.endFloor) : 0);
		int num2 = 0;
		for (int num3 = dd->Floor + 1; num3 <= num; num3++)
		{
			if (DeepDungeonFloorClassifier.Classify(dd->DeepDungeonId,num3)==DeepDungeonFloorKind.Mob)
			{
				num2++;
			}
		}
		return num2;
	}

	private unsafe void SyncLiveRunOptions(InstanceContentDeepDungeon* dd)
	{
		long version = _ctx.RunOptions.Version;
		if (_seenRunOptionsVersion != version)
		{
			_seenRunOptionsVersion = version;
			RunOptions runOptions = SnapshotRunOptions();
			RecordReplayEvent("run-options-synchronized", new
			{
				floor = dd->Floor,
				phase = _phase.ToString(),
				openGold = runOptions.OpenGold,
				openSilver = runOptions.OpenSilver,
				openBronze = runOptions.OpenBronze,
				bandedEnabled = runOptions.BandedEnabled,
                intuitionOnly = _ctx.FarmingPlan?.Mode==FarmingMode.Hoard && _ctx.Configuration.SearchHoardWithIntuitionOnly,
                onPickup = UseImmediateIntuition(_ctx.FarmingPlan,_ctx.Configuration.PreferSightOverIntuition)
			});
			_siteDriver?.MarkRouteDirty();
		}
	}

	private bool ShouldRunGeneralTick()
	{
		DateTime utcNow = DateTime.UtcNow;
		if (utcNow - _lastGeneralTickAt < GeneralTickInterval)
		{
			return false;
		}
		_lastGeneralTickAt = utcNow;
		return true;
	}

	internal void ResetEngagedTargetProgress()
	{
		_coordRecoveryController = null;
		_ctx.ClearingTargetId = null;
	}

	internal FloorActivityProjection GetActivityProjection(FloorPhase phase)
	{
		ObjectiveSite? head = _siteDriver?.Head;
		OpenChestActivityProjection? activeChest = _coordPipeline?.ActiveChestOp?.GetActivityProjection();
		FloorKnowledge? floorKnowledge = _ctx.Knowledge.Floor;
		HoardEvidenceState evidenceState = floorKnowledge?.EvidenceState ?? HoardEvidenceState.Disabled;
		double idle = _floorNoProgressWatchdog.IdleSeconds(DateTime.UtcNow);
		return new FloorActivityProjection(
			Available: !IsDisposed,
			Phase: phase,
			InCombat: _normalActivity.InCombat || Service.Condition[ConditionFlag.InCombat],
			BossFloor: _ctx.Duty.IsBossFloor,
			PassageOpen: _normalActivity.PassageOpen,
			HasObjectiveOperation: _coordPipeline?.HasObjectiveOperation ?? false,
			CurrentObjective: _coordPipeline?.CurrentObjective ?? FloorObjectiveKind.None,
			SelectedObjective: _coordPipeline?.SelectedObjective ?? FloorObjectiveKind.None,
			PlannedSiteKind: head.HasValue ? head.Value.Kind : null,
			PlannedSiteChest: head.HasValue ? head.Value.Chest : null,
			PlannedSiteHoardTarget: head.HasValue && (_siteDriver?.IsHoardTarget(head.Value) ?? false),
			BlockedWorkReason: _siteDriver?.BlockedWorkReason,
			HoardAcquired: floorKnowledge?.HoardAcquired ?? false,
			HoardEvidenceState: evidenceState,
			WaitingForIntuition: evidenceState == HoardEvidenceState.IntuitionPending || evidenceState == HoardEvidenceState.IntuitionWaitingForIndicator,
			ActiveChest: activeChest,
			BossEncounterActive: _coordPipeline?.CurrentEncounterOp != null,
			IsReplanning: _lastFloorNoProgressAction == FloorNoProgressAction.Recalculate,
			NoProgressIdleSeconds: idle > 0 ? idle : null,
			WaitingForLamp: _coordPipeline?.PassageOperation?.WaitingForLamp == true || _siteDriver?.PartyLampWaitReason != null,
			WaitingForParty: _coordPipeline?.PassageOperation?.WaitingForParty == true,
			WaitingForUnlock: _siteDriver?.WaitingForUnlock == true,
            WaitingForRecovery: Boss?.Reentry.WaitingForWeakness==true ||
                Kind==FloorRuntimeKind.Boss && _ctx.PartyBoss.Holding && _ctx.PartyBoss.ObservedWeak &&
                _ctx.PartyBoss.Applies(DungeonId,Floor) ||
                _ctx.Revival.Applies(DungeonId,Floor) && _ctx.Revival.Weak && _ctx.Revival.PauseOutput && activeChest==null &&
                (!_ctx.Revival.Traveling || (head==null && _coordPipeline?.HasObjectiveOperation!=true && !_ctx.Rescue.Active)));
	}

	internal FloorWorkDebugSnapshot GetDebugSnapshot()
	{
		FloorKnowledge floor = _ctx.Knowledge.Floor;
		List<ObjectiveSite> list = new List<ObjectiveSite>();
		ObjectiveSite? objectiveSite = _siteDriver?.Head;
		if (objectiveSite.HasValue)
		{
			ObjectiveSite valueOrDefault = objectiveSite.GetValueOrDefault();
			list.Add(valueOrDefault);
		}
		ObjectiveSiteDriver siteDriver = _siteDriver;
		if (siteDriver != null)
		{
			foreach (RoomSitePlanner.RouteWorkItem item in siteDriver.RouteWork)
			{
				if (list.Count == 0 || item.Site.Key != list[0].Key)
				{
					list.Add(item.Site);
				}
			}
		}
		List<int> list2 = new List<int>();
		foreach (ObjectiveSite item2 in list)
		{
			if (item2.RoomIndex < 0)
			{
				continue;
			}
			if (list2.Count != 0)
			{
				if (list2[list2.Count - 1] == item2.RoomIndex)
				{
					continue;
				}
			}
			list2.Add(item2.RoomIndex);
		}
		HashSet<int> hashSet = new HashSet<int>();
		if (_coverage != null && NormalGraph != null)
		{
			foreach (int reachableRoom in NormalGraph.ReachableRooms)
			{
				if (_coverage.IsRoomCovered(reachableRoom))
				{
					hashSet.Add(reachableRoom);
				}
			}
		}
		return new FloorWorkDebugSnapshot(_phase, _coordPipeline?.CurrentObjective.ToString() ?? "None", _status, floor?.LatestHoardCount ?? 0, floor?.EvidenceState ?? HoardEvidenceState.Disabled, floor?.ExactHoardPosition, list2, hashSet, list);
	}

	private bool _sawHoardDiscoveredLog;

	internal void ObserveHoardDiscoveredLog()
	{
		_sawHoardDiscoveredLog = true;
	}

	internal unsafe bool TryFinishHarvest(InstanceContentDeepDungeon* dd)
	{
		RunContext ctx = _ctx;
		if (ctx == null || ctx.FarmingPlan?.ReusesSave != true || Kind != FloorRuntimeKind.Normal || _phase != FloorPhase.FloorActive)
		{
			return false;
		}
		if (ctx.HarvestComplete || ctx.AttemptAborted)
		{
			return true;
		}
		if (ctx.FarmingPlan.Mode == FarmingMode.HoardDiscovery)
		{
			FloorObjectEvidenceSnapshot current = ObjectEvidence.Current;
			FloorKnowledge? floor = ctx.Knowledge.Floor;
			bool liveBandedVisible = (object)current != null && current.Available && BandedChestLocator.TryFindNearestToPlayer(current, out var position) && position.HasValue;
			if (HoardDiscoveryPomanderPolicy.IsHoardDiscoveryConfirmed(
				liveBandedVisible,
				floor?.HoardAcquired ?? false,
				floor?.ObservedBandedPositions.Count ?? 0,
				_sawHoardDiscoveredLog))
			{
				ctx.HoardDiscoveries++;
				ctx.HarvestComplete = true;
			}
			else
			{
				if (floor != null && floor.ChatSaysNoHoard && !floor.ChatSaysHoard && !floor.ExactHoardPosition.HasValue)
				{
					ctx.HarvestComplete = true;
				}
				else if (HarvestWorkResolved(ctx))
				{
					bool canUsePomanders = dd != null && DeepDungeonFloorItemUsePolicy.CanUsePomanders(dd->DeepDungeonBanId);
					bool intuitionActive = _nativeIntuitionActive || _pomanderManager.IsActive(FloorInitPlanner.IntuitionPomanderSlotIndex);
					bool usedIntuition = floor?.HasCurrentFloorIntuitionUse ?? false;
					bool canStillUseIntuition = canUsePomanders && !intuitionActive && !usedIntuition && IsPomanderAvailableForFloorUse(FloorInitPlanner.IntuitionPomanderSlotIndex);
					bool canStillClearBan = !canUsePomanders && !intuitionActive && !usedIntuition &&
                        Items.WaitForDiscoveryCleanse(Items.CanCleanse(dd),Environment.TickCount64);
					bool deferAbort = HoardDiscoveryPomanderPolicy.ShouldDeferUnreliableAbort(
						hasPendingItemUse: ItemUse.Pending != null,
						awaitingInheritedIntuition: Survey.AwaitingInheritedIntuition,
						intuitionPending: floor?.EvidenceState == HoardEvidenceState.IntuitionPending,
						canStillUseIntuition: canStillUseIntuition,
						canStillClearBanWithSerenity: canStillClearBan,
						evidenceUnavailable: (object)current == null || !current.Available);
					if (deferAbort)
					{
						return false;
					}
					if (!canUsePomanders && !intuitionActive && !usedIntuition)
					{
						// Floor has Item Penalty and no Serenity available: leave cleanly and retry next run instead of hard-stopping the session.
						ctx.HarvestComplete = true;
					}
					else
					{
						ctx.AttemptAborted = true;
						ctx.AttemptAbortReason = "宝藏检查没有取得可靠结果。";
						ctx.StatusLine = "宝藏检查没有取得可靠结果；停止并保留准备存档。";
					}
				}
			}
			goto IL_01ce;
		}
		bool chestWorkComplete = HarvestWorkResolved(ctx);
		bool canUsePassageItem = DungeonCatalog.SupportsNaturalPtStones(dd->DeepDungeonId) && !ctx.Duty.PassageOpen && EntryIncenseWindowOpen() && DeepDungeonFloorItemUsePolicy.CanUsePtIncense(dd->DeepDungeonBanId) && !Survey.NaturalPoisonfruitAttempted && !Survey.NaturalMazerootAttemptedOrAdopted && (GetStoneCountAvailableForFloorUse(1) > 0 || GetStoneCountAvailableForFloorUse(2) > 0);
		PendingFloorItemUse pending = ItemUse.Pending;
		bool flag;
		if (pending != null)
		{
			FloorItemUseKey key = pending.Key;
			if (key.Kind == FloorItemUseKind.Stone)
			{
				uint itemId = key.ItemId;
				if (itemId - 1 <= 1)
				{
					flag = true;
					goto IL_01b0;
				}
			}
		}
		flag = false;
		goto IL_01b0;
		IL_01ce:
		if (!ctx.HarvestComplete && !ctx.AttemptAborted)
		{
			return false;
		}
		CancelActiveMovement();
		Objectives.ClearObjectiveDecision();
		ctx.RunOptions.Update((RunOptions o) =>
		{
			o.LeaveMode = LeaveMode.Immediate;
		});
		_status = (ctx.AttemptAborted ? ctx.StatusLine : "本次采集完成；退本并验证准备存档。");
		return true;
		IL_01b0:
		bool passageItemPending = flag;
		if (FarmingHarvestPolicy.ShouldLeave(chestWorkComplete, canUsePassageItem, passageItemPending, FarmingPassageItemConfirmed))
		{
			ctx.HarvestComplete = true;
		}
		goto IL_01ce;
	}

	private static bool HarvestWorkResolved(RunContext ctx)
	{
		FloorKnowledge floor = ctx.Knowledge.Floor;
		if (floor != null && floor.WorkDecisionInitialized && floor.SearchObligationsResolved && floor.RequiredWorkRemaining == 0)
		{
			return floor.PendingWorkCount == 0;
		}
		return false;
	}

	internal void ObserveMagiciteUse(byte typeId)
	{
		if (EurekaOrthosPolicy.IsEurekaOrthos(DungeonId) && EurekaOrthosPolicy.IsDemicloneTypeId(typeId) && !IsDisposed)
		{
			_ctx?.Knowledge.Floor?.RecordConfirmedStoneUse(typeId);
			PendingFloorItemUse pending = ItemUse.Pending;
			if (pending != null && pending.Key.Kind == FloorItemUseKind.Stone && pending.Key.ItemId == typeId)
			{
				pending.ObserveAuthoritativeConfirmation();
			}
			RecordReplayEvent("eureka-demiclone-use-observed", new
			{
				floor = Floor,
				typeId = typeId
			});
			return;
		}
		if (DungeonId == 2 && !IsDisposed && typeId >= 1 && typeId <= 4)
		{
			_ctx?.Knowledge.Floor?.RecordConfirmedStoneUse(typeId);
			PendingFloorItemUse pending = ItemUse.Pending;
			if (pending != null && pending.Key.Kind == FloorItemUseKind.Stone && pending.Key.ItemId == typeId)
			{
				pending.ObserveAuthoritativeConfirmation();
			}
			_magiciteAwaitingRelease = true;
			RecordReplayEvent("magicite-use-observed", new
			{
				floor = Floor,
				typeId = typeId
			});
		}
	}

	internal unsafe bool TryUseHohMagicite(InstanceContentDeepDungeon* dd)
	{
		if (dd->DeepDungeonId != 2 || Kind != FloorRuntimeKind.Normal)
		{
			return false;
		}
		PendingFloorItemUse pending;
		if (_magiciteAwaitingRelease)
		{
			ActionManager* ptr = ActionManager.Instance();
			pending = ItemUse.Pending;
			if (pending == null || pending.Key.Kind != FloorItemUseKind.Stone)
			{
				IPlayerCharacter? localPlayer = Service.LocalPlayer;
				if ((localPlayer == null || !localPlayer.IsCasting) && (ptr == null || !(ptr->AnimationLock > 0f)))
				{
					_magiciteAwaitingRelease = false;
					goto IL_0073;
				}
			}
			return true;
		}
		goto IL_0073;
		IL_00b3:
		bool flag;
		if (flag)
		{
			return true;
		}
		if (_ctx?.PartyRecovery==true || Items.Smart || _ctx?.FarmingPlan?.Mode == FarmingMode.HoardDiscovery ||
            _ctx?.Duty.PassageOpen == true || DeepDungeonHelper.IsPassageOpen(dd))
		{
			return false;
		}
		if (Items.TryConfigured(dd, stonesOnly: true))
        {
            _magiciteAwaitingRelease = true;
            return true;
        }
        if (_ctx?.FarmingPlan?.Mode != FarmingMode.SpeedLeveling && dd->Floor <= 90)
		{
			return false;
		}
		FloorKnowledge floorKnowledge = _ctx?.Knowledge.Floor;
		bool alreadyUsedThisFloor = floorKnowledge != null && (floorKnowledge.WasStoneUseConfirmed(1u) || floorKnowledge.WasStoneUseConfirmed(2u) || floorKnowledge.WasStoneUseConfirmed(3u) || floorKnowledge.WasStoneUseConfirmed(4u));
		if (!HohMagicitePolicy.ShouldUse(dd->Floor, overflow: false, alreadyUsedThisFloor, _ctx?.FarmingPlan?.Mode))
		{
			return false;
		}
		byte b = FindAvailableHohMagicite(dd);
		if (b == 0)
		{
			return false;
		}
		if (!TryDispatchFloorStone(b, dd, "HoH floor clear after 90", FloorItemUsePurpose.FloorClear))
		{
			return false;
		}
		_magiciteAwaitingRelease = true;
		return true;
		IL_0073:
		pending = ItemUse.Pending;
		if (pending != null && pending.Key.Kind == FloorItemUseKind.Stone)
		{
			FloorItemUsePurpose purpose = pending.Purpose;
			if (purpose == FloorItemUsePurpose.SilverChestOvercap || purpose == FloorItemUsePurpose.FloorClear)
			{
				flag = true;
				goto IL_00b3;
			}
		}
		flag = false;
		goto IL_00b3;
	}

	internal static bool IsSpeedLevelingDemiclonePending(PendingFloorItemUse? pending)
	{
		return pending != null && pending.Key.Kind == FloorItemUseKind.Stone && pending.Purpose == FloorItemUsePurpose.SpeedLevelingDemiclone;
	}

	private unsafe byte FindAvailableHohMagicite(InstanceContentDeepDungeon* dd)
	{
		if (!DeepDungeonFloorItemUsePolicy.CanUseStones(dd->DeepDungeonId, dd->DeepDungeonBanId))
		{
			return 0;
		}
		Span<byte> magicite = dd->Magicite;
		for (int i = 0; i < magicite.Length; i++)
		{
			byte b = magicite[i];
			if (b >= 1 && b <= 4 && !Items.IsStoneUnavailable(b))
			{
				return b;
			}
		}
		return 0;
	}

	private unsafe byte SelectSilverOvercapStone(InstanceContentDeepDungeon* dd)
	{
		if (EurekaOrthosPolicy.IsEurekaOrthos(dd->DeepDungeonId))
		{
            if (_ctx.FarmingPlan?.Mode == FarmingMode.SpeedLeveling) return 0;
			FloorKnowledge? floor = _ctx?.Knowledge.Floor;
			bool anyConfirmed = floor != null && (floor.WasStoneUseConfirmed((uint)EurekaOrthosPolicy.DemicloneUno) || floor.WasStoneUseConfirmed((uint)EurekaOrthosPolicy.DemicloneDoga) || floor.WasStoneUseConfirmed((uint)EurekaOrthosPolicy.DemicloneOnion));
			FloorItemExecutor? items = Items;
            int[] stock = [0, FloorItemExecutor.CountStock(dd,101), FloorItemExecutor.CountStock(dd,102), FloorItemExecutor.CountStock(dd,103)];
			return EurekaOrthosPolicy.SelectSilverOvercapDemiclone(dd->DeepDungeonId, dd->Magicite, dd->DeepDungeonBanId, SiteSearchBoundary.ReadStoneCount(dd), anyConfirmed, FloorItemExecutor.IsFriendlyDemiclonePresent(), HasLocalPlayerStatus(3489u), id => items != null && (items.IsStoneUnavailable(id) || items.Smart &&
                items.Policy.Climb && stock[id] <= items.Policy.StoneKeep(id,stock[id],stock[1]+stock[2]+stock[3],stock[3])));
		}
		if (dd->DeepDungeonId == 2)
		{
			if (!HohMagicitePolicy.ShouldUse(dd->Floor, overflow: true, alreadyUsedThisFloor: false, _ctx?.FarmingPlan?.Mode))
			{
				return 0;
			}
			if (Items.Smart && Items.ClearedHoH) return 0;
            if (Items.Smart)
                return SmartItemPolicy.Magicite(dd->Magicite, Items.Policy.Climb && dd->Floor < 90, false, Items.IsStoneUnavailable);
            byte preferred = Items.PreferredFullMagicite(dd);
            return preferred != 0 ? preferred : FindAvailableHohMagicite(dd);
		}
		if (dd->DeepDungeonId != 4)
		{
			return 0;
		}
		if (HasLocalPlayerStatus(4584) ||
            Items.Smart && Items.Policy.Climb && FloorItemExecutor.CountStock(dd,103)<=1) return 0;
        if (SilverChestOvercapPolicy.Decide(SiteSearchBoundary.ReadStoneCount(dd), GetStoneCountAvailableForFloorUse(3) > 0, DeepDungeonFloorItemUsePolicy.CanUsePtIncense(dd->DeepDungeonBanId)) != SilverChestOvercapDecision.UseSerenityIncense)
		{
			return 0;
		}
		return 3;
	}

	private bool AllowsLanternStep(Vector2 player, NavigationCommand command)
	{
		if (_lanterns == null || _normalActivity.InCombat) return true;
        // Also guard room searches, smoothed segments and watchdog corrections.
        if (_normalActivity.PassageOpen && !_lanterns.ClearStep(player,command))
        {
            _siteDriver?.MarkRouteDirty();
            return false;
        }
        if (_siteDriver?.Head is not { Kind: ObjectiveSiteKind.Passage } goal ||
			_siteDriver.CommitProtected || _siteDriver.LanternWaiting || _lanterns.AllowsStep(player,command,goal.ActorId))
			return true;
		_siteDriver.MarkRouteDirty();
		return false;
	}

	internal void ObserveFalsePassage()
	{
		if (IsDisposed || DungeonId != 2)
		{
			return;
		}
		RunContext ctx = _ctx;
		if (ctx == null || ctx.Duty.IsTransitioning || _ctx.Duty.Floor != Floor)
		{
			return;
		}
		ObjectEvidence.Invalidate();
		FloorObjectEvidenceSnapshot current = ObjectEvidence.Current;
		if ((object)current == null || !current.Available)
		{
			return;
		}
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null)
		{
			return;
		}
		ulong num = 0uL;
		NavigationRange navigationRange = new NavigationRange(1.5f);
		foreach (FloorObjectEvidence passageActor in current.PassageActors)
		{
			if (navigationRange.Contains(localPlayer.Position, passageActor.Position))
			{
				if (num != 0L)
				{
					return;
				}
				num = passageActor.GameObjectId;
			}
		}
		if (_lanterns != null)
		{
			uint? arg = null;
			foreach (var lamp in current.PassageActors)
				if (lamp.GameObjectId == num && lamp.BaseId == HohLanternPolicy.Lamp) arg = lamp.LanternArg;
			_lanterns.False(num, arg);
			_siteDriver?.MarkRouteDirty();
		}
		RecordReplayEvent("false-passage-observed", new
		{
			floor = Floor,
			actorId = num,
			logMessageId = 9217,
			Position = localPlayer.Position,
			sceneObservation = DeepDungeonSceneObservation.CaptureCurrent()
		});
	}

	private unsafe void PublishInitialRunFloorState(InstanceContentDeepDungeon* dd, Vector3 origin)
	{
		if (_runTelemetryObserver != null && !IsDisposed && Kind == FloorRuntimeKind.Normal && RunFloorStatePublisher == null && !(NormalGraph == null))
		{
			FloorObjectEvidenceSnapshot? current = ObjectEvidence.Current;
			if ((object)current != null && current.Available)
			{
				RunFloorStateTelemetry initial = BuildRunFloorState(dd, origin);
				RunFloorStatePublisher = new RunFloorStateCumulativePublisher(initial);
				NotifyRunFloorState(RunFloorStatePublisher.LastPublished);
			}
		}
	}

	internal unsafe void PublishAuthoritativeRunFloorStateIfChanged(InstanceContentDeepDungeon* dd)
	{
		RunFloorStateCumulativePublisher runFloorStatePublisher = RunFloorStatePublisher;
		if (_runTelemetryObserver == null || runFloorStatePublisher == null || IsDisposed || Kind != FloorRuntimeKind.Normal)
		{
			return;
		}
		FloorObjectEvidenceSnapshot? current = ObjectEvidence.Current;
		if ((object)current != null && current.Available)
		{
			ResolveAuthoritativeHoardFacts(out var exact, out var banded);
			RawWorldPosition[] observedSightTraps = ObservedSightTrapPositions.Select(ToRawPosition).ToArray();
			FloorsetHoardOpportunity currentOpportunity = DeepDungeonFloorsetTracker.GetCurrentOpportunity(Floor);
			RunFloorStateTelemetry runFloorStateTelemetry = runFloorStatePublisher.PublishFactual(DateTime.UtcNow, currentOpportunity, HoardAcquired, exact, banded, observedSightTraps, (RunFloorStateTelemetry lastPublished, RawWorldPosition[] currentSight) =>
			{
				DetailedMapRunSnapshot detailedMapRunSnapshot = _ctx?.DetailedMap ?? throw new InvalidOperationException("A factual floor update requires its run map snapshot.");
				return BuildCandidateFacts(lastPublished.ActiveLayoutIndex, lastPublished.Floor, lastPublished.Rooms, currentSight, detailedMapRunSnapshot.Catalog, detailedMapRunSnapshot.HoardYield);
			});
			if (runFloorStateTelemetry != null)
			{
				NotifyRunFloorState(runFloorStateTelemetry);
			}
		}
	}

	private unsafe RunFloorStateTelemetry BuildRunFloorState(InstanceContentDeepDungeon* dd, Vector3 origin)
	{
		NormalFloorGraphSnapshot normalFloorGraphSnapshot = NormalGraph ?? throw new InvalidOperationException("Normal floor state requires a room graph.");
		RunFloorRoomFact[] rooms = (from binding in FloorEvidenceSession.BuildRoomBindings(dd, normalFloorGraphSnapshot.ReachableRooms)
			orderby binding.RoomIndex
			select new RunFloorRoomFact(binding.RoomIndex, binding.ConnectionFlags, binding.RoomCenter)).ToArray();
		List<RunFloorRoomEdge> list = new List<RunFloorRoomEdge>();
		for (int num = 0; num < normalFloorGraphSnapshot.ReachableRooms.Count; num++)
		{
			for (int num2 = num + 1; num2 < normalFloorGraphSnapshot.ReachableRooms.Count; num2++)
			{
				int num3 = normalFloorGraphSnapshot.ReachableRooms[num];
				int num4 = normalFloorGraphSnapshot.ReachableRooms[num2];
				if (normalFloorGraphSnapshot.RoomDistances[num3, num4] == 1)
				{
					list.Add(new RunFloorRoomEdge(num3, num4));
				}
			}
		}
		DetailedMapRunSnapshot detailedMapRunSnapshot = _ctx?.DetailedMap ?? throw new InvalidOperationException("Normal floor state requires its run map snapshot.");
		DetailedMapCatalog catalog = detailedMapRunSnapshot.Catalog;
		HoardYieldCatalog hoardYield = detailedMapRunSnapshot.HoardYield;
		FloorsetHoardOpportunity currentOpportunity = DeepDungeonFloorsetTracker.GetCurrentOpportunity(Floor);
		RawWorldPosition[] observedSightTraps = ObservedSightTrapPositions.Select(ToRawPosition).ToArray();
		RunFloorCandidateFact[] candidates = BuildCandidateFacts(dd->ActiveLayoutIndex, Floor, rooms, observedSightTraps, catalog, hoardYield);
		double? hoardExistsProbability = hoardYield?.FloorEstimates.SingleOrDefault((HoardYieldFloorEstimate estimate) => estimate.Floor == Floor)?.EstimatedHoardProbability;
		ResolveAuthoritativeHoardFacts(out var exact, out var banded);
		RunFloorVisibleChestFact[] visibleChests = BuildVisibleChestFacts(rooms);
		RunFloorRoutePointFact[] retainedRoute;
		string retainedRouteUnavailableReason;
		if (_siteDriver != null)
		{
			(retainedRoute, retainedRouteUnavailableReason) = _siteDriver.BuildNonHoardRoute(origin, RoomGraph.GetLocalPlayerRoomIndex(dd));
		}
		else
		{
			RunFloorRoutePointFact[] array = Array.Empty<RunFloorRoutePointFact>();
			retainedRouteUnavailableReason = "floor route is not available";
			retainedRoute = array;
		}
		return new RunFloorStateTelemetry
		{
			TimestampUtc = DateTime.UtcNow,
			Trigger = RunFloorStateTrigger.StableSetup,
			JobId = (Service.LocalPlayer?.ClassJob.RowId ?? 0),
			DungeonId = DungeonId,
			TerritoryId = Service.ClientState.TerritoryType,
			FloorsetStart = (Floor - 1) / 10 * 10 + 1,
			Floor = Floor,
			FloorGeneration = Generation,
			ControlledSurvey = false,
			ActiveLayoutIndex = dd->ActiveLayoutIndex,
			DetailedMapActive = (detailedMapRunSnapshot.Policy == DetailedMapRuntimePolicy.DetailedMap),
			YieldAvailable = (hoardYield != null),
			FloorsetHoardOpportunity = currentOpportunity,
			HoardOpenedThisFloor = HoardAcquired,
			CatalogReleaseId = catalog?.ReleaseId,
			CatalogModelSha256 = catalog?.ModelSha256,
			HoardYieldSha256 = catalog?.HoardYieldSha256,
			HoardExistsProbability = hoardExistsProbability,
			OriginRoomIndex = RoomGraph.GetLocalPlayerRoomIndex(dd),
			Origin = ToRawPosition(origin),
			Rooms = rooms,
			RoomEdges = list.ToArray(),
			Candidates = candidates,
			ObservedSightTraps = observedSightTraps,
			ExactHoardIndicator = exact,
			VisibleBanded = banded,
			VisibleChests = visibleChests,
			RetainedRoute = retainedRoute,
			RetainedRouteUnavailableReason = retainedRouteUnavailableReason
		};
	}

	internal static RunFloorCandidateFact[] BuildCandidateFacts(int layoutIndex, byte floor, IReadOnlyList<RunFloorRoomFact> rooms, IReadOnlyList<RawWorldPosition> observedSightTraps, DetailedMapCatalog? catalog, HoardYieldCatalog? yield)
	{
		if (catalog == null || yield == null)
		{
			return Array.Empty<RunFloorCandidateFact>();
		}
		int num = Array.IndexOf(yield.Floors, floor);
		if (num < 0)
		{
			return Array.Empty<RunFloorCandidateFact>();
		}
		List<RunFloorCandidateFact> list = new List<RunFloorCandidateFact>();
		for (int i = 0; i < rooms.Count; i++)
		{
			RunFloorRoomFact room = rooms[i];
			if (!yield.TryGetRoom(layoutIndex, room.RoomIndex, out HoardYieldRoom room2))
			{
				continue;
			}
			catalog.TryGetRoom(layoutIndex, room.RoomIndex, out DetailedMapCatalogRoom room3);
			RawWorldPosition[] array = BuildDirectSuccessorTargets(room3, observedSightTraps);
			bool flag = array.Length != 0;
			for (int j = 0; j < room2.Candidates.Length; j++)
			{
				HoardYieldCandidate candidate = room2.Candidates[j];
				bool flag2 = array.Any((RawWorldPosition target) => RawWorldPosition.CanonicallyEquals(in target, candidate.Position));
				if ((!flag || flag2) && !list.Any((RunFloorCandidateFact existing) => existing.RoomIndex == room.RoomIndex && RawWorldPosition.CanonicallyEquals(existing.Position, candidate.Position)))
				{
					list.Add(new RunFloorCandidateFact(room.RoomIndex, candidate.Position, candidate.Floors[num].PosteriorWeight, flag2));
				}
			}
		}
		return list.ToArray();
	}

	private static RawWorldPosition[] BuildDirectSuccessorTargets(DetailedMapCatalogRoom? room, IReadOnlyList<RawWorldPosition> observedSightTraps)
	{
		if (room == null)
		{
			return Array.Empty<RawWorldPosition>();
		}
		List<RawWorldPosition> list = new List<RawWorldPosition>();
		for (int i = 0; i < observedSightTraps.Count; i++)
		{
			int num = DetailedMapRoomCandidatePlanner.FindUniqueCandidate(room.Candidates, observedSightTraps[i]);
			if (num >= 0)
			{
				DetailedMapCatalogSuccessor successor = room.Candidates[num].Successor;
				if (successor.State == DetailedMapSuccessorState.ObservedUnique && successor.Target.HasValue && !list.Any((RawWorldPosition existing) => RawWorldPosition.CanonicallyEquals(in existing, successor.Target.Value)))
				{
					list.Add(successor.Target.Value);
				}
			}
		}
		return list.ToArray();
	}

	private RunFloorVisibleChestFact[] BuildVisibleChestFacts(IReadOnlyList<RunFloorRoomFact> rooms)
	{
		FloorObjectEvidenceSnapshot current = ObjectEvidence.Current;
		if ((object)current == null || !current.Available)
		{
			return Array.Empty<RunFloorVisibleChestFact>();
		}
		List<RunFloorVisibleChestFact> list = new List<RunFloorVisibleChestFact>();
		for (int i = 0; i < current.Chests.Count; i++)
		{
			FloorChestEvidence floorChestEvidence = current.Chests[i];
			if (floorChestEvidence.Object.IsTargetable && floorChestEvidence.Kind != FloorChestKind.Banded)
			{
				RunFloorVisibleChestKind kind = floorChestEvidence.Kind switch
				{
					FloorChestKind.Bronze => RunFloorVisibleChestKind.Bronze, 
					FloorChestKind.Silver => RunFloorVisibleChestKind.Silver, 
					FloorChestKind.Gold => RunFloorVisibleChestKind.Gold, 
					_ => throw new InvalidOperationException("Unsupported visible chest kind."), 
				};
				RawWorldPosition position = ToRawPosition(floorChestEvidence.Object.Position);
				list.Add(new RunFloorVisibleChestFact(FindContainingRoom(rooms, in position), position, kind));
			}
		}
		return list.ToArray();
	}

	private static int FindContainingRoom(IReadOnlyList<RunFloorRoomFact> rooms, in RawWorldPosition position)
	{
		int result = -1;
		double num = double.MaxValue;
		for (int i = 0; i < rooms.Count; i++)
		{
			RawWorldPosition center = rooms[i].Center;
			double num2 = center.X - position.X;
			double num3 = center.Z - position.Z;
			double num4 = num2 * num2 + num3 * num3;
			if (num4 <= 900.0 && num4 < num)
			{
				num = num4;
				result = rooms[i].RoomIndex;
			}
		}
		return result;
	}

	private void ResolveAuthoritativeHoardFacts(out RawWorldPosition? exact, out RawWorldPosition? banded)
	{
		FloorObjectEvidenceSnapshot current = ObjectEvidence.Current;
		Vector3? vector = _ctx.Knowledge.Floor?.ExactHoardPosition;
		if (!vector.HasValue && (object)current != null && current.HoardIndicators.Count > 0)
		{
			vector = current.HoardIndicators[0].Object.Position;
		}
		Vector3? position = null;
		if (current != null)
		{
			BandedChestLocator.TryFindNearestToPlayer(current, out position);
		}
		exact = (vector.HasValue ? new RawWorldPosition?(ToRawPosition(vector.Value)) : ((RawWorldPosition?)null));
		banded = (position.HasValue ? new RawWorldPosition?(ToRawPosition(position.Value)) : ((RawWorldPosition?)null));
	}

	private void NotifyRunFloorState(RunFloorStateTelemetry state)
	{
		try
		{
			_runTelemetryObserver?.ObserveFloorState(state);
		}
		catch (Exception value)
		{
			Service.Log.Error($"[RunTelemetry] Host floor-state observer failed: {value}");
		}
	}

	private static RawWorldPosition ToRawPosition(Vector3 position)
	{
		return new RawWorldPosition(position.X, position.Y, position.Z);
	}

	internal static bool CanonicalPositionSetsEqual(IReadOnlyList<RawWorldPosition> left, IReadOnlyList<RawWorldPosition> right)
	{
		if (left.Count != right.Count)
		{
			return false;
		}
		for (int i = 0; i < left.Count; i++)
		{
			bool flag = false;
			for (int j = 0; j < right.Count; j++)
			{
				if (RawWorldPosition.CanonicallyEquals(left[i], right[j]))
				{
					flag = true;
					break;
				}
			}
			if (!flag)
			{
				return false;
			}
		}
		return true;
	}
}
