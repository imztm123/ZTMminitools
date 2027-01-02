using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;
using BossMod;
using BossMod.Network.ServerIPC;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.GameState;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using GameActionType = FFXIVClientStructs.FFXIV.Client.Game.ActionType;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using Lumina.Data;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Encounter;

public sealed class EncounterMechanicHost : IEncounterSource, IDisposable
{
	private bool _wideLocalArena;
    private readonly DeepDungeonGaze _gaze = new();
    internal DeepDungeonGaze Gaze => _gaze;
    internal void ObserveGazeAfterControls() => _execution?.AfterControls(DateTime.UtcNow);
    internal UpperFloorHazards UpperFloors { get; } = new();
    private long _serenityPauseUntil;
    // A short renewable gap in spell submissions; never cancel a cast or disable the provider.
    internal void PauseForSerenity(long now) => Interlocked.Exchange(ref _serenityPauseUntil,now+180);
    internal bool WaitingForSerenity => Environment.TickCount64 < Interlocked.Read(ref _serenityPauseUntil);
    internal DeepDungeonGaze.Turn? GazeTurn => _gaze.Current;
    internal MechanicExecutionController.FacingSample? GazeFacing => _execution?.Facing;
    internal object? SwordDiagnostic => ExcaliburBlades.Snapshot(_hintModule);
    internal ulong GazeSource => _gaze.Source;
    internal DateTime? FearReceiptUtc => _gaze.FearReceiptUtc;
    internal float? FacingAtReceipt => _gaze.FacingAtReceipt;
    private MechanicSession? _session;

	private MechanicWorldFeed? _feed;

	private AIHintsBuilder? _hintsBuilder;

	private readonly ChimeraChargeHints _chargeHints = new();
    private IDisposable? _chargeEvents;
    private readonly Pt99ArenaGuard _pt99 = new();
    internal Eo30HeadTracker DragonHeads { get; } = new();
    internal BossCastWindows BossWindows { get; } = new();
    private DateTime _windowErrorAt;
    private DateTime _headRetry;
    private IDisposable? _pt99MapEffects;
    private readonly AIHints _aiHints = new AIHints();

	private DateTime _nextHintsRebuildUtc = DateTime.MinValue;

	private static readonly TimeSpan HintsRebuildInterval = TimeSpan.FromMilliseconds(100L);

	private BossModule? _hintModule;

	private bool _hasBossHints;

	private ushort _hintTerritory;
    private (uint Dungeon, byte Floor) _floorHints;

	private MechanicCastLocationCache? _castLocations;

	private MechanicMapEffectCapture? _mapEffects;

	private bool _initFailed;

	private bool _disposed;

	private string? _lastLoggedError;

	private string? _lastHostError;

	private ulong _lastActiveModuleInstance;

	private string? _eventFailure;

	private ushort _healthTerritory = ushort.MaxValue;

	private (uint Dungeon, byte Floor) _healthFloor;

	private EncounterPlanningSnapshot? _localHazards;

	private DateTime _hintsCapturedAt;

	private ulong _lastActiveZoneModuleInstance;

	private ushort _lastLoggedTerritory = ushort.MaxValue;

	private int _lastLoggedLoadedCount = -1;

	private int _lastLoggedActorCount = -1;

	private DateTime _nextActorDiag;

	private NativeEncounterEvents? _events;

	private readonly Dictionary<(uint Caster, uint Sequence), (DateTime At, Vector2? Feet)> _effectReceipts = new Dictionary<(uint, uint), (DateTime, Vector2?)>();

	private CombatActionEvidence? _combatActionEvidence;

	private readonly HashSet<(ulong, uint)> _seenActionEffects = new HashSet<(ulong, uint)>();

	private const int MaxLoggedActionEffects = 64;

	private MechanicExecutionController? _execution;

	private object? _sprintHookOwner;

	private long _sprintUseSequence;

	private Func<GameActionType, uint, ulong, long, bool>? _sprintPrepare;

	private Action<GameActionType, uint, long, bool, bool, string?>? _sprintUseCompleted;

	private Func<long, bool>? _sprintUseDirect;

	private EncounterHintSnapshotBuilder? _planningBuilder;

	private EncounterPlanningSnapshot? _encounterSnapshot;

	private const int CircleSegments = 128;

	private static readonly Vector2[] CircleDirections = BuildCircleDirections();

	public bool IsAvailable { get; private set; }

	public string? LastError { get; private set; }

	public string? ActiveModuleName { get; private set; }

	public int LastActorCount { get; private set; }

	public int LastDrawCommandCount { get; private set; }

	public IReadOnlyList<MechanicDrawCommand> LastDrawCommands { get; private set; } = Array.Empty<MechanicDrawCommand>();

	public string? ActiveZoneModuleName { get; private set; }

	public int LastForbiddenZoneCount { get; private set; }

	public int LastBossForbiddenZoneCount { get; private set; }

	public int MobForbiddenZoneCount => LastForbiddenZoneCount;

	public int TotalForbiddenZoneCount => LastForbiddenZoneCount;

	internal CombatActionEvidence? CombatActionEvidence => Volatile.Read(in _combatActionEvidence);

	internal bool CapturesActionCalls => _execution?.CapturesActionCalls ?? false;

	internal void SetSprintUseHooks(object owner, Func<GameActionType, uint, ulong, long, bool> prepare, Action<GameActionType, uint, long, bool, bool, string?> completed, Func<long, bool>? direct = null)
	{
		_sprintHookOwner = owner;
		_sprintPrepare = prepare;
		_sprintUseCompleted = completed;
		_sprintUseDirect = direct;
	}

	internal void ClearSprintUseHooks(object owner)
	{
		if (ReferenceEquals(_sprintHookOwner, owner))
		{
			_sprintHookOwner = null;
			_sprintPrepare = null;
			_sprintUseCompleted = null;
			_sprintUseDirect = null;
		}
	}

	internal bool IsSprintUseDirect(long callId)
	{
		Func<long, bool>? handler = _sprintUseDirect;
		if (handler == null)
		{
			return false;
		}
		try
		{
			return handler(callId);
		}
		catch
		{
			return false;
		}
	}

	internal long PrepareSprintUse(GameActionType actionType, uint actionId, ulong targetId)
	{
		Func<GameActionType, uint, ulong, long, bool>? handler = _sprintPrepare;
		if (handler == null)
		{
			return 0L;
		}
		long callId = Interlocked.Increment(ref _sprintUseSequence);
		try
		{
			return handler(actionType, actionId, targetId, callId) ? callId : 0L;
		}
		catch
		{
			return 0L;
		}
	}

	internal void NotifySprintUseCompleted(long callId, GameActionType actionType, uint actionId, bool result, bool exceptional, string? error)
	{
		if (callId == 0L)
		{
			return;
		}
		try
		{
			_sprintUseCompleted?.Invoke(actionType, actionId, callId, result, exceptional, error);
		}
		catch
		{
		}
	}

	internal bool CapturesActionEffects => _events?.CapturesActionEffects ?? false;

	public EncounterMechanicHost(IDalamudPluginInterface pluginInterface)
	{
		ArgumentNullException.ThrowIfNull(pluginInterface, "pluginInterface");
		pluginInterface.Create<Service>(Array.Empty<object>());
	}

	internal string? OptionalWarning { get; private set; }
    private bool _firstFrameObserved;
    private long _nextOptionalWarning, _showWarningUntil;
    internal string InputStatus => $"session={(_initFailed ? "failed" : _session == null ? "pending" : "created")} coreEvents={_events?.IsAvailable.ToString() ?? "pending"} actorCast={_castLocations?.HookActive.ToString() ?? "pending"} mapEffect={_mapEffects?.HookActive.ToString() ?? "pending"} firstFrame={_firstFrameObserved} available={IsAvailable} error={LastError ?? OptionalWarning ?? "none"}";
    private void ReportOptional(string? cast, string? map)
    {
        string? warning = cast == null ? map : map == null ? cast : cast + " / " + map;
        if (warning == null && Environment.TickCount64 < _showWarningUntil) return;
        if (warning != null) _showWarningUntil = Environment.TickCount64 + 10000;
        if (warning == OptionalWarning) return;
        OptionalWarning = warning;
        if (warning == null || Environment.TickCount64 < _nextOptionalWarning) return;
        _nextOptionalWarning = Environment.TickCount64 + 30000;
        Service.Log.Warning("[Encounter] Partial input, manual supervision required: " + warning);
    }

	private void EnsureSession()
	{
		if (_session != null || _initFailed)
		{
			return;
		}
		try
		{
			MechanicRuntimeEnvironment.Initialize(Service.DataManager.GameData, Service.Log);
			_events = new NativeEncounterEvents(this);
			BossModuleManager.Config.MinMaturity = BossModuleInfo.Maturity.WIP;
			ZoneModuleManager.Config.MinMaturity = BossModuleInfo.Maturity.WIP;
			_session = new MechanicSession(ResolveGameVersion());
            var world = _session.World;
            _pt99MapEffects = world.MapEffect.Subscribe(op =>
            {
                if (Pt99ArenaGuard.Active(_encounterSnapshot)) _pt99.MapEffect(op.Index, op.State);
            });
            _chargeEvents = world.Actors.CastEvent.Subscribe((actor, ev) =>
            {
                if (world.CurrentZone == 1101) DragonHeads.Effect(actor,ev,world);
                if (world.CurrentZone is 1102 or 1289 && ev.Action.Type==BossMod.ActionType.Spell)
                    BossWindows.Effect(actor.InstanceID,ev.Action.ID,world.CurrentTime);
                _chargeHints.Effect(actor.InstanceID,actor.OID,ev.Action.ID,world.CurrentTime);
                if (ev.Action.Type == BossMod.ActionType.Spell && actor.Type is ActorType.Enemy or ActorType.Helper &&
                    world.Party.Player() is { IsDead:false } me && world.CurrentZone == _healthTerritory)
                {
                    bool inTargets = false;
                    foreach (var t in ev.Targets)
                        if (t.ID == me.InstanceID) { inTargets = true; break; }
                    bool? containsPlayer = ev.Targets.Count == 0 ? null : inTargets;
                    var delta = actor.Position - me.Position;
                    _gaze.ObserveEffect(actor.InstanceID, ev.Action.ID, world.CurrentTime,
                        Service.LocalPlayer?.Rotation, containsPlayer, delta.LengthSq() > .0001f ? Angle.FromDirection(delta).Rad : null);
                    UpperFloors.Effect(actor, ev.Action.ID, ev.GlobalSequence, world.CurrentTime, me.Position, containsPlayer);
                }
            });
			_feed = new MechanicWorldFeed(_session);
			_castLocations = new MechanicCastLocationCache();
			_hintsBuilder = new AIHintsBuilder(_session.World, _session.BossModules, _session.ZoneModules, null);
			_mapEffects = new MechanicMapEffectCapture();
			Service.Log.Info("[Encounter] mechanic host initialized");
		}
		catch (Exception ex)
		{
			_initFailed = true;
			IsAvailable = false;
			LastError = "Encounter initialization failed: " + ex.Message;
			Service.Log.Error(ex, "[Encounter] mechanic runtime init failed; host disabled");
			Detach();
			DisposeSessionResources();
		}
	}

	public void Update(IFramework _) => UpdateFrame(false);

	internal bool ManualMovementLocked { get; private set; }
	internal void UpdateMovementOnly(IFramework _) => UpdateFrame(true);

	internal void UpdateForRun(IFramework framework,bool observeOnly)
    {
        if (!observeOnly) { Update(framework); return; }
        _execution?.Update(ExecutionRestrictions.None,DateTime.UtcNow);
        _gaze.Reset();
        UpdateFrame(false,true);
    }

    private void UpdateFrame(bool movementOnly,bool observeOnly=false)
	{
		ManualMovementLocked = true;
		ObjectDisposedException.ThrowIf(_disposed, this);
		EnsureSession();
		if (_initFailed || _session == null || _feed == null)
		{
			return;
		}
		try
		{
			DateTime utcNow = DateTime.UtcNow;
			ushort num = (ushort)Service.ClientState.TerritoryType;
			if (_healthTerritory != num)
			{
				_healthTerritory = num;
				_healthFloor = default;
				_eventFailure = null;
			}
			(uint, byte) tuple = ReadStableDeepDungeonFloor();
			if (tuple.Item2 != 0 && _healthFloor.Floor != 0)
			{
				var (num2, b) = tuple;
				var (num3, b2) = _healthFloor;
				if ((num2 != num3 || b != b2) && _eventFailure != null)
				{
					Service.Log.Information($"[Encounter] Rebuilding faulted input session on floor {_healthFloor.Floor} -> {tuple.Item2}.");
					Reset();
					EnsureSession();
					if (_initFailed || _session == null || _feed == null)
					{
						return;
					}
					_healthTerritory = num;
				}
			}
			if (tuple.Item2 != 0)
			{
				_healthFloor = tuple;
			}
			NativeEncounterEvents? events = _events;
			if (events == null || !events.IsAvailable)
			{
				throw new InvalidOperationException("Required ActionEffect/ActorControl capture is not enabled.");
			}
			if (_eventFailure != null)
			{
				throw new InvalidOperationException(_eventFailure);
			}
			string? castError = null;
            try
            {
                _castLocations?.BeginFrame((ushort)Service.ClientState.TerritoryType, utcNow, Service.LocalPlayer != null);
                castError = _castLocations?.Failure ?? (_castLocations?.HookActive == true ? null : "ActorCast inactive");
            }
            catch (Exception ex) { castError = "ActorCast: " + ex.Message; }
            MechanicWorldFrame mechanicWorldFrame = MechanicWorldSampler.Capture(castError == null ? _castLocations : null, utcNow, _session.Displacements);
            _session.BeginFrame(utcNow);
			_feed.ApplyFrame(mechanicWorldFrame);
			string? mapError = null;
            try
            {
                _mapEffects?.Drain(_feed, mechanicWorldFrame.Territory, Service.LocalPlayer != null);
                mapError = _mapEffects?.Failure ?? (_mapEffects?.HookActive == true ? null : "MapEffect inactive");
            }
            catch (Exception ex) { mapError = "MapEffect: " + ex.Message; }
            ReportOptional(castError, mapError);
            if (_floorHints != tuple)
            {
                _floorHints = tuple;
                _nextHintsRebuildUtc = DateTime.MinValue;
            }
            UpperFloors.Begin(num, tuple.Item1, tuple.Item2);
            if (_feed.Flush() != 0)
			{
				_nextHintsRebuildUtc = DateTime.MinValue;
			}
			_session.Update();
			UpdateZoneModuleCapture();
			UpdateForbiddenZones(tuple.Item1, tuple.Item2);
			if (!observeOnly) UpdateExecutionRestrictions(tuple.Item1, tuple.Item2, movementOnly);
			IsAvailable = true;
            if (!_firstFrameObserved)
            {
                _firstFrameObserved = true;
                Service.Log.Info("[Encounter] first completed frame: " + InputStatus);
            }
			LastError = null;
			_lastHostError = null;
			LastActorCount = mechanicWorldFrame.Actors.Length;
			LogZoneAndModuleState(mechanicWorldFrame);
			UpdateDrawCapture();
		}
		catch (Exception ex)
		{
			ResetPlanningSnapshot();
			_aiHints.Clear();
			_gaze.Reset();
            UpperFloors.Reset();
			_execution?.Update(ExecutionRestrictions.None, DateTime.UtcNow);
			_localHazards = null;
			int lastForbiddenZoneCount = (LastBossForbiddenZoneCount = 0);
			LastForbiddenZoneCount = lastForbiddenZoneCount;
			_nextHintsRebuildUtc = DateTime.MinValue;
			LastError = ex.Message;
			IsAvailable = false;
			if (ex.Message != _lastHostError)
			{
				_lastHostError = ex.Message;
				Service.Log.Error(ex, "[Encounter] mechanic host frame update failed");
			}
		}
	}

	private unsafe static (uint Dungeon, byte Floor) ReadStableDeepDungeonFloor()
	{
		if (DutyState.IsClientTransitioning || Service.LocalPlayer == null)
		{
			return default;
		}
		EventFramework* ptr = EventFramework.Instance();
		InstanceContentDeepDungeon* ptr2 = ((ptr == null) ? null : ptr->GetInstanceContentDeepDungeon());
		(byte, byte) tuple = ((ptr2 == null) ? default((byte, byte)) : (ptr2->DeepDungeonId, ptr2->Floor));
		return (Dungeon: tuple.Item1, Floor: tuple.Item2);
	}

	public EncounterPlanningSnapshot? GetLocalHazards()
	{
		if (_localHazards != null)
		{
			return _localHazards;
		}
		if (_aiHints.ForbiddenZones.Count != 0)
		{
			Actor actor = _session?.World.Party.Player();
			if (actor != null)
			{
				return _localHazards = EoHighFloorHints.Capture(_hintTerritory, _hintsCapturedAt, actor.Position, _aiHints, _wideLocalArena, _session.World);
			}
		}
		return null;
	}

	private void LogZoneAndModuleState(MechanicWorldFrame frame)
	{
		if (frame.Territory != _lastLoggedTerritory)
		{
			_lastLoggedTerritory = frame.Territory;
			_lastLoggedActorCount = -1;
			Service.Log.Info($"[Encounter] territory={frame.Territory} cfc={frame.ContentFinderConditionId}");
		}
		int num = _session?.BossModules.LoadedModules.Count ?? 0;
		if (num != _lastLoggedLoadedCount)
		{
			int lastLoggedLoadedCount = _lastLoggedLoadedCount;
			_lastLoggedLoadedCount = num;
			IPluginLog log = Service.Log;
			string text = $"[Encounter] loaded boss modules: {lastLoggedLoadedCount} -> {num}";
			string text2;
			if (num <= 0)
			{
				text2 = "";
			}
			else
			{
				DefaultInterpolatedStringHandler defaultInterpolatedStringHandler = new DefaultInterpolatedStringHandler(11, 2);
				defaultInterpolatedStringHandler.AppendLiteral(" (");
				List<BossModule> loadedModules = _session.BossModules.LoadedModules;
				defaultInterpolatedStringHandler.AppendFormatted(loadedModules[loadedModules.Count - 1].GetType().Name);
				defaultInterpolatedStringHandler.AppendLiteral(", party=");
				defaultInterpolatedStringHandler.AppendFormatted(frame.Party.Length);
				defaultInterpolatedStringHandler.AppendLiteral(")");
				text2 = defaultInterpolatedStringHandler.ToStringAndClear();
			}
			log.Info(text + text2);
		}
		DateTime utcNow = DateTime.UtcNow;
		if (frame.Actors.Length == _lastLoggedActorCount || !(utcNow >= _nextActorDiag))
		{
			return;
		}
		_nextActorDiag = utcNow.AddSeconds(5.0);
		_lastLoggedActorCount = frame.Actors.Length;
		int num2 = 0;
		uint num3 = 0u;
		MechanicActorSnapshot[] actors = frame.Actors;
		foreach (MechanicActorSnapshot mechanicActorSnapshot in actors)
		{
			if (mechanicActorSnapshot.ObjectKind == 2 && mechanicActorSnapshot.SubKind == 5 && !mechanicActorSnapshot.IsDead)
			{
				num2++;
				if (num3 == 0)
				{
					num3 = mechanicActorSnapshot.OID;
				}
			}
		}
		Service.Log.Debug($"[Encounter] actors={frame.Actors.Length} liveEnemies={num2} sampleOid=0x{num3:X}");
	}

	private void UpdateZoneModuleCapture()
	{
		ZoneModule zoneModule = _session?.ZoneModules.ActiveModule;
		if (zoneModule == null)
		{
			if (ActiveZoneModuleName != null)
			{
				Service.Log.Info("[Encounter] zone module deactivated: " + ActiveZoneModuleName);
				ActiveZoneModuleName = null;
			}
			return;
		}
		string text = zoneModule.GetType().FullName ?? "unknown";
		if ((ulong)zoneModule.GetHashCode() != _lastActiveZoneModuleInstance || ActiveZoneModuleName != text)
		{
			_lastActiveZoneModuleInstance = (ulong)zoneModule.GetHashCode();
			ActiveZoneModuleName = text;
			Service.Log.Info("[Encounter] zone module activated: " + text);
		}
	}

	private static float CurrentSpeed()
    {
        if (!Utilities.DirectMovementController.TryReadNativeMotion(out var motion)) return 6;
        return motion.TargetSpeed > 0 ? motion.TargetSpeed : motion.BaseSpeed > 0 ? motion.BaseSpeed : 6;
    }

    // Use above-ground probes for actual walls. Underground offset by itself
    // must never be counted as cover. This runs on the framework thread only.
    private static bool BehindCover(Actor caster, Actor player)
    {
        var from = new Vector3(caster.PosRot.X, caster.PosRot.Y, caster.PosRot.Z);
        var to = new Vector3(player.PosRot.X, player.PosRot.Y, player.PosRot.Z);
        if (MathF.Abs(from.Y-to.Y) > 3) return false;
        for (int height = 1; height <= 2; ++height)
        {
            var offset = Vector3.UnitY * height;
            if (Runtime.Navigation.CombatPositionNavigation.SightBetween(from+offset, to+offset, out var hit)
                != Runtime.Navigation.CombatSight.Blocked ||
                Vector3.DistanceSquared(hit, from+offset) < 1 || Vector3.DistanceSquared(hit, to+offset) < 1)
                return false;
        }
        return true;
    }

    private void UpdateForbiddenZones(uint dungeon, byte floor)
	{
		try
		{
			if (_session?.World.Party.Player() == null)
			{
				_aiHints.Clear();
				_localHazards = null;
				int lastForbiddenZoneCount = (LastBossForbiddenZoneCount = 0);
				LastForbiddenZoneCount = lastForbiddenZoneCount;
				ResetPlanningSnapshot();
				_nextHintsRebuildUtc = DateTime.MinValue;
				_hintModule = null;
				return;
			}
			DateTime currentTime = _session.World.CurrentTime;
			BossModule activeModule = _session.BossModules.ActiveModule;
			ushort currentZone = _session.World.CurrentZone;
			bool flag = activeModule?.StateMachine.ActivePhase != null;
			if (!(currentTime < _nextHintsRebuildUtc) || activeModule != _hintModule || currentZone != _hintTerritory || flag != _hasBossHints)
			{
				_hintModule = activeModule;
				_hasBossHints = flag;
				_hintTerritory = currentZone;
				_nextHintsRebuildUtc = currentTime + HintsRebuildInterval;
				Potd180EncounterAdapter.BeforeHints(activeModule);
                if (currentZone == 1108 && flag) ExcaliburBlades.Install(activeModule);
				_session.UpdateHints(_hintsBuilder, _aiHints, 0, moveImminent: false);
                if (currentZone == 1290 && flag && activeModule.PrimaryActor.OID is 18666 or 18667 &&
                    _session.World.Party.Player() is { IsDead: false } local)
                    Pt99ArenaGuard.OrderHints(_aiHints, activeModule, local, currentTime);
                _wideLocalArena = false;
                if (!flag && dungeon is 2 or 3 or 4 &&
                    DeepDungeon.Fsd.Runtime.DeepDungeonFloorClassifier.Classify(dungeon,floor)==DeepDungeon.Fsd.Runtime.DeepDungeonFloorKind.Mob)
                {
                    _wideLocalArena=EoHighFloorHints.InjectFloor(_aiHints,_session.World,dungeon,
                        EoHighFloorHints.Applies(currentZone,dungeon,floor,flag));
                }
                if (!flag && _session.World.Party.Player() is { IsDead:false } member)
                    _wideLocalArena |= UpperFloors.Inject(_aiHints, _session.World, member, CurrentSpeed, BehindCover);
                else UpperFloors.Reset();
				_localHazards = null;
				_hintsCapturedAt = currentTime;
				int count = _aiHints.ForbiddenZones.Count;
				if (count != LastForbiddenZoneCount)
				{
					LastForbiddenZoneCount = count;
					Service.Log.Debug($"[Encounter] forbidden zones: {count}");
				}
				LastBossForbiddenZoneCount = ((activeModule?.StateMachine.ActivePhase != null) ? count : 0);
				UpdatePlanningSnapshot(dungeon,floor);
			}
		}
		catch (Exception ex)
		{
			ResetPlanningSnapshot();
			_aiHints.Clear();
			_localHazards = null;
			int lastForbiddenZoneCount = (LastBossForbiddenZoneCount = 0);
			LastForbiddenZoneCount = lastForbiddenZoneCount;
			throw new InvalidOperationException("Encounter hint build failed: " + ex.Message, ex);
		}
	}

	public EncounterReadiness GetReadiness(ulong actorId, uint oid, DateTime now)
	{
		if (LastError != null)
		{
			return new EncounterReadiness(EncounterReadinessKind.Faulted, LastError);
		}
		if (!IsAvailable || _session == null)
		{
			return new EncounterReadiness(EncounterReadinessKind.Waiting, "Waiting for encounter host initialization.");
		}
		EncounterReadiness readiness = _session.GetReadiness(actorId, oid, _hintsCapturedAt, now);
		if (readiness.Kind == EncounterReadinessKind.Ready)
		{
			EncounterPlanningSnapshot? encounterSnapshot = _encounterSnapshot;
			if ((object)encounterSnapshot == null || encounterSnapshot.EncounterId != actorId || _encounterSnapshot.Hints == null)
			{
				return new EncounterReadiness(EncounterReadinessKind.Faulted, "The active module has not published its planning snapshot.", _hintsCapturedAt);
			}
		}
		return readiness;
	}

	public EncounterFrame Read(ulong actorId = 0uL, uint oid = 0u)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (actorId == 0L)
		{
			EncounterPlanningSnapshot encounterSnapshot = _encounterSnapshot;
			if ((object)encounterSnapshot != null)
			{
				actorId = encounterSnapshot.EncounterId;
				oid = encounterSnapshot.BossOID;
			}
		}
		EncounterReadiness readiness = GetReadiness(actorId, oid, DateTime.UtcNow);
		return new EncounterFrame(_encounterSnapshot, GetLocalHazards(), readiness, MechanicExecutionState.Restrictions, _session?.World.CurrentTime ?? default(DateTime));
	}

	public void Reset()
	{
        Interlocked.Exchange(ref _serenityPauseUntil,0);
		Detach();
		try
		{
			_execution?.Dispose();
		}
		finally
		{
			_execution = null;
			DisposeSessionResources();
		}
		_initFailed = false;
		LastError = null;
		_eventFailure = null;
		_healthTerritory = ushort.MaxValue;
		_healthFloor = default;
	}

	private void UpdateDrawCapture()
	{
		BossModule bossModule = _session?.BossModules.ActiveModule;
		if (bossModule == null)
		{
			if (ActiveModuleName != null)
			{
				Service.Log.Info("[Encounter] mechanic module deactivated: " + ActiveModuleName);
				ActiveModuleName = null;
				LastDrawCommands = Array.Empty<MechanicDrawCommand>();
				LastDrawCommandCount = 0;
				LastBossForbiddenZoneCount = 0;
			}
			return;
		}
		string text = bossModule.GetType().FullName ?? "unknown";
		if ((ulong)bossModule.GetHashCode() != _lastActiveModuleInstance || ActiveModuleName != text)
		{
			_lastActiveModuleInstance = (ulong)bossModule.GetHashCode();
			ActiveModuleName = text;
			Service.Log.Info("[Encounter] mechanic module activated: " + text);
		}
		try
		{
			MechanicDrawCaptureResult mechanicDrawCaptureResult = MechanicModuleDrawCapture.Capture(bossModule, 0, new Angle(0f));
			LastDrawCommands = mechanicDrawCaptureResult.Commands;
			if (mechanicDrawCaptureResult.Commands.Count != LastDrawCommandCount)
			{
				Service.Log.Debug($"[Encounter] boss draw commands: {mechanicDrawCaptureResult.Commands.Count}");
			}
			LastDrawCommandCount = mechanicDrawCaptureResult.Commands.Count;
			if (mechanicDrawCaptureResult.Errors.Count > 0 && mechanicDrawCaptureResult.Errors[0].Exception.Message != _lastLoggedError)
			{
				_lastLoggedError = mechanicDrawCaptureResult.Errors[0].Exception.Message;
				Service.Log.Warning("[Encounter] draw capture error stage=" + mechanicDrawCaptureResult.Errors[0].Stage + ": " + mechanicDrawCaptureResult.Errors[0].Exception.Message);
			}
		}
		catch (Exception ex)
		{
			Service.Log.Warning("[Encounter] draw capture failed: " + ex.Message);
		}
	}

	private static string ResolveGameVersion()
	{
		try
		{
			if (Service.DataManager.GameData.Repositories.TryGetValue("ffxiv", out Repository value) && !string.IsNullOrEmpty(value.Version))
			{
				return value.Version;
			}
		}
		catch
		{
		}
		return "live";
	}

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}
		try
		{
			Reset();
		}
		finally
		{
			_disposed = true;
		}
	}

	private void DisposeSessionResources()
    {
        _firstFrameObserved = false;
        OptionalWarning = null;
		try
		{
			_castLocations?.Dispose();
		}
		catch (Exception ex)
		{
			Service.Log.Warning("[Encounter] cast capture dispose error: " + ex.Message);
		}
		_castLocations = null;
		try
		{
			_mapEffects?.Dispose();
		}
		catch (Exception ex2)
		{
			Service.Log.Warning("[Encounter] map capture dispose error: " + ex2.Message);
		}
		_mapEffects = null;
		try
		{
			_hintsBuilder?.Dispose();
		}
		catch (Exception ex3)
		{
			Service.Log.Warning("[Encounter] hints builder dispose error: " + ex3.Message);
		}
		_hintsBuilder = null;
		try
		{
			_pt99MapEffects?.Dispose();
            _pt99MapEffects = null;
            _pt99.Reset();
            _chargeEvents?.Dispose();
            _chargeEvents = null;
            _session?.Dispose();
		}
		catch (Exception ex4)
		{
			Service.Log.Warning("[Encounter] session dispose error: " + ex4.Message);
		}
		_gaze.EndSession();
        UpperFloors.EndSession();
		_session = null;
		_feed = null;
		ResetPlanningSnapshot();
		_localHazards = null;
		_aiHints.Clear();
		_hintModule = null;
		_hintsCapturedAt = default;
		_nextHintsRebuildUtc = DateTime.MinValue;
		LastDrawCommands = Array.Empty<MechanicDrawCommand>();
		int num = (LastBossForbiddenZoneCount = 0);
		int lastDrawCommandCount = (LastForbiddenZoneCount = num);
		LastDrawCommandCount = lastDrawCommandCount;
		string activeModuleName = (ActiveZoneModuleName = null);
		ActiveModuleName = activeModuleName;
		IsAvailable = false;
	}

	internal void AttachCombatActionEvidence(CombatActionEvidence evidence)
	{
		Volatile.Write(ref _combatActionEvidence, evidence);
	}

	internal void DetachCombatActionEvidence(CombatActionEvidence evidence)
	{
		Interlocked.CompareExchange(ref _combatActionEvidence, null, evidence);
	}

	internal void ReportInputFailure(string stage, Exception error)
	{
		_eventFailure = stage + " failed: " + error.Message;
		Service.Log.Error(error, "[Encounter] " + _eventFailure);
	}

	private void Detach()
	{
		_events?.Dispose();
		_events = null;
		_effectReceipts.Clear();
	}

	internal unsafe void OnRawActionEffectReceiving(uint actorId, Character* casterPtr, Vector3* targetPos, ActionEffectHandler.Header* header, ActionEffectHandler.TargetEffects* effects, GameObjectId* targetEntityIds)
	{
		if (_feed != null && header != null)
		{
			DateTime utcNow = DateTime.UtcNow;
			IPlayerCharacter localPlayer = Service.LocalPlayer;
			Vector2? item = ((localPlayer != null) ? new Vector2?(new Vector2(localPlayer.Position.X, localPlayer.Position.Z)) : ((Vector2?)null));
			if (_effectReceipts.Count >= 128)
			{
				_effectReceipts.Clear();
			}
			_effectReceipts[(actorId, header->GlobalSequence)] = (utcNow, item);
		}
	}

	internal readonly Runtime.DeathEvidence DamageEvidence = new();

#if DDH_TW
    private void ObserveDamage(uint source, byte type, uint action, uint player, ulong[] effects, uint sequence)
#else
    private void ObserveDamage(uint source, byte type, uint action, uint player, ulong[] effects)
#endif
    {
        try
        {
            int amount = 0;
            foreach (ulong effect in effects) amount += Runtime.DeathEvidence.Damage(effect);
            if (amount == 0) return;
            var caster = _session?.World.Actors.Find(source);
            bool hostile = source != player && type == (byte)GameActionType.Action &&
                caster is { Type: ActorType.Enemy, IsAlly:false };
            DamageEvidence.Hit(player, hostile, caster?.NameID ?? 0, action, amount, Environment.TickCount64);
#if DDH_TW
            if (source!=player && caster is { Type:ActorType.Enemy, IsAlly:false })
                TwTrace.Incoming(source,caster.NameID,type,action,sequence,amount,Environment.TickCount64);
#endif
        }
        catch { DamageEvidence.Reset(); } // Optional attribution must not fault the mechanic host.
    }

    internal unsafe void OnRawActionEffect(uint actorId, Character* casterPtr, Vector3* targetPos, ActionEffectHandler.Header* header, ActionEffectHandler.TargetEffects* effects, GameObjectId* targetEntityIds)
	{
		if (_feed == null || header == null)
		{
			return;
		}
		try
		{
			bool flag = _effectReceipts.Remove((actorId, header->GlobalSequence), out (DateTime, Vector2?) value);
			byte numTargets = header->NumTargets;
			MechanicActionEffectTarget[] array = Array.Empty<MechanicActionEffectTarget>();
			if (numTargets > 0 && targetEntityIds != null && effects != null)
			{
				array = new MechanicActionEffectTarget[numTargets];
				for (int i = 0; i < numTargets; i++)
				{
					ulong[] array2 = new ulong[8];
					ulong* ptr = (ulong*)(effects + i);
					for (int j = 0; j < 8; j++)
					{
						array2[j] = ptr[j];
					}
					array[i] = new MechanicActionEffectTarget(targetEntityIds[i].Id, array2);
				}
			}
			ulong num;
			if (header->AnimationTargetId.Id != 0L)
			{
				num = header->AnimationTargetId.Id;
			}
			else
			{
				num = ((numTargets > 0 && targetEntityIds != null) ? targetEntityIds->Id : 0);
			}
			bool flag2 = _seenActionEffects.Count < 64 && !_seenActionEffects.Contains((actorId, header->ActionId));
			uint num2 = Service.LocalPlayer?.EntityId ?? 0;
			if (num2 != 0 && actorId == num2)
			{
				CombatActionEvidence combatActionEvidence = CombatActionEvidence;
				if (combatActionEvidence != null)
				{
					DateTime at;
					if (flag)
					{
						(at, _) = value;
					}
					else
					{
						at = DateTime.UtcNow;
					}
					combatActionEvidence.Observe(new CombatActionEvidence.EffectReceipt(at, actorId, (byte)header->ActionType, header->ActionId, num, header->SourceSequence, header->GlobalSequence, array));
				}
			}
			bool flag3 = false;
			MechanicActionEffectTarget[] array3 = array;
			foreach (MechanicActionEffectTarget mechanicActionEffectTarget in array3)
			{
				if (mechanicActionEffectTarget.Id != num2)
				{
					continue;
				}
				ulong[] rawEffects = mechanicActionEffectTarget.RawEffects;
#if DDH_TW
                if (num2 != 0) ObserveDamage(actorId, (byte)header->ActionType, header->ActionId, num2, rawEffects,header->GlobalSequence);
#else
                if (num2 != 0) ObserveDamage(actorId, (byte)header->ActionType, header->ActionId, num2, rawEffects);
#endif
				for (int l = 0; l < rawEffects.Length; l++)
				{
					if ((byte)rawEffects[l] == 31)
					{
						flag3 = true;
						break;
					}
				}
			}
			MechanicTimelineObservation? timeline = ((flag2 | flag3) ? MechanicTimelineReader.Capture(casterPtr, actorId, header->ActionId, header->GlobalSequence, DateTime.UtcNow) : ((MechanicTimelineObservation?)null));
			MechanicWorldFeed? feed = _feed;
			DateTime receivedAt;
			if (flag)
			{
				(receivedAt, _) = value;
			}
			else
			{
				receivedAt = default;
			}
			MechanicEventActionEffect mechanicEventActionEffect = new MechanicEventActionEffect(SanitizeId(actorId), (byte)header->ActionType, header->ActionId, SanitizeId(num), header->AnimationLock, (targetPos != null) ? (*targetPos) : Vector3.Zero, header->GlobalSequence, header->SourceSequence, header->RotationInt, array)
			{
				ReceivedAt = receivedAt,
				LocalPosition = value.Item2,
				Timeline = timeline
			};
			feed.Enqueue(mechanicEventActionEffect);
			MechanicTimelineObservation valueOrDefault = default;
			int num3;
			if (timeline.HasValue)
			{
				valueOrDefault = timeline.GetValueOrDefault();
				num3 = 1;
			}
			else
			{
				num3 = 0;
			}
			if (((uint)num3 & (flag2 ? 1u : 0u)) != 0)
			{
				Service.Log.Debug($"[Encounter] timeline-receipt action={header->ActionId} seq={header->GlobalSequence} received={value.Item1:O} observed={valueOrDefault.ObservedAt:O} timeline={valueOrDefault.TimelineId} tick={valueOrDefault.Timestamp:R} speed={valueOrDefault.Speed:R}");
			}
			LogFirstSeenActionEffect(actorId, (byte)header->ActionType, header->ActionId);
		}
		catch (Exception ex)
		{
			_eventFailure = "ActionEffect ingestion failed: " + ex.Message;
			Service.Log.Warning("[Encounter] action effect event failed: " + ex.Message);
		}
	}

	internal void OnActorControl(NativeEncounterEvents.ActorControlObservation observation)
	{
		try
		{
			ApplyActorControl(observation);
		}
		catch (Exception ex)
		{
			_eventFailure = "ActorControl ingestion failed: " + ex.Message;
			Service.Log.Error(ex, "[Encounter] actor control ingestion failed");
		}
	}

	private void ApplyActorControl(NativeEncounterEvents.ActorControlObservation observation)
	{
		MechanicWorldFeed feed = _feed;
		ulong num = SanitizeId(observation.ActorId);
		ActorControlCategory actorControlCategory = (ActorControlCategory)observation.Category;
		if (feed != null && actorControlCategory == ActorControlCategory.DirectorUpdate)
		{
			feed.Enqueue(new MechanicEventDirectorUpdate(observation.Param1, observation.Param2, observation.Param3, observation.Param4, observation.Param5, observation.Param6));
		}
		else if (feed != null && num != 0L)
		{
			switch (actorControlCategory)
			{
			case ActorControlCategory.EObjAnimation:
				feed.Enqueue(new MechanicEventEObjAnimation(num, (ushort)observation.Param1, (ushort)observation.Param2));
				break;
			case ActorControlCategory.EObjSetState:
				feed.Enqueue(new MechanicEventEObjSetState(num, (ushort)observation.Param1));
				break;
			case ActorControlCategory.TargetIcon:
				feed.Enqueue(new MechanicEventIcon(observation.Param1, SanitizeId(observation.Param2), num));
				break;
			case ActorControlCategory.PlayActionTimeline:
				feed.Enqueue(new MechanicEventPlayActionTimeline(num, (ushort)observation.Param1));
				break;
			}
		}
	}

	private static ulong SanitizeId(ulong id)
	{
		if (id != 0L && id != 3758096384u && id >> 56 != 255)
		{
			return id;
		}
		return 0uL;
	}

	private void LogFirstSeenActionEffect(uint casterId, byte actionType, uint actionId)
	{
		if (_seenActionEffects.Count < 64)
		{
			IPlayerCharacter localPlayer = Service.LocalPlayer;
			if ((localPlayer == null || casterId != (uint)localPlayer.GameObjectId) && _seenActionEffects.Add((casterId, actionId)))
			{
				Service.Log.Debug($"[Encounter] action-effect: caster=0x{casterId:X8} type={actionType} aid={actionId}");
			}
		}
	}

	private void UpdateExecutionRestrictions(uint dungeon, byte floor, bool movementOnly)
	{
		ExecutionRestrictions executionRestrictions = ExecutionRestrictions.None;
		DateTime utcNow = DateTime.UtcNow;
		Actor actor = _session?.World.Party.Player();
		if (actor != null && !actor.IsDead)
		{
			Span<ActorStatus> span = actor.Statuses.AsSpan();
			for (int i = 0; i < span.Length; i++)
			{
				executionRestrictions |= MechanicExecutionState.ForStatus(span[i].ID);
			}
			executionRestrictions |= _session.GetExecutionRestrictions(actor);
			executionRestrictions |= MechanicExecutionState.FromHints(_aiHints, utcNow);
		}
		// A manual fight observes the same restrictions but has no action interceptor.
		if (movementOnly)
		{
			ManualMovementLocked = actor == null || actor.IsDead || _session == null ||
				_session.World.CurrentZone != (ushort)Service.ClientState.TerritoryType ||
				(executionRestrictions & ExecutionRestrictions.Movement) != 0;
			return;
		}
        if (actor == null || actor.IsDead || _session == null || dungeon is < 1 or > 4 ||
            _session.World.CurrentZone != (ushort)Service.ClientState.TerritoryType ||
            (executionRestrictions & ExecutionRestrictions.Movement) != 0)
            _gaze.Reset(actor?.IsDead == true ? "death" :
                (executionRestrictions & ExecutionRestrictions.Movement) != 0 ? "motion-locked" : "transition");
        else
        {
            bool transformed = false;
            if (dungeon == 2)
                foreach (var status in actor.Statuses)
                    if (status.ID == 1546) { transformed = true; break; }
            _gaze.Update(_session.World, dungeon, floor, _hasBossHints, actor.Position, actor.Rotation.Rad,
                _session.World.CurrentTime, _aiHints, _hintsCapturedAt, actor.InstanceID, transformed);
        }
        _execution ??= new MechanicExecutionController(this);
        _execution.Update(executionRestrictions, utcNow, GazeTurn?.Heading);
        if (actor != null) _gaze.Trace(utcNow, actor.Statuses, GazeTurn != null ? GazeFacing : null);
	}

	public EncounterPlanningSnapshot? GetEncounterSnapshot()
	{
		return _encounterSnapshot;
	}

	private void UpdatePlanningSnapshot(uint dungeon, byte floor)
	{
		if (_session == null)
		{
			_chargeHints.Reset();
		_planningBuilder?.Reset();
			_encounterSnapshot = null;
            BossWindows.Reset();
			return;
		}
		if (_session.World.Party.Player() == null)
		{
			_planningBuilder?.Reset();
			_encounterSnapshot = null;
            BossWindows.Reset();
			return;
		}
		if (_planningBuilder == null)
		{
			_planningBuilder = new EncounterHintSnapshotBuilder();
		}
		_encounterSnapshot = _planningBuilder.Capture(_session, _aiHints);
        // Optional sampling must never disable the base encounter session.
        if (_session.World.CurrentTime >= _headRetry)
        {
            try { DragonHeads.Capture(_session.World, _encounterSnapshot, dungeon, floor); }
            catch (Exception error)
            {
                DragonHeads.Reset();
                _headRetry = _session.World.CurrentTime.AddSeconds(5);
                Service.Log.Warning($"[EO30] Head tracking unavailable. Keeping normal hints. {error.Message}");
            }
        }
        if (dungeon==4 && floor==70 && _encounterSnapshot is { } pt70)
            _encounterSnapshot=Pt70HintGuard.Apply(dungeon,floor,pt70,_aiHints);
        if (dungeon==4 && floor==50 && _encounterSnapshot is { } pt50)
            _encounterSnapshot=Pt50AmbushRadius.Apply(dungeon,floor,pt50);
        if ((dungeon==4 && floor is 30 or 90) || (dungeon==3 && floor==40))
        {
            try { BossWindows.Capture(_session.World,_encounterSnapshot,dungeon,floor); }
            catch (Exception ex)
            {
                BossWindows.Reset();
                if (DateTime.UtcNow>=_windowErrorAt)
                {
                    _windowErrorAt=DateTime.UtcNow.AddSeconds(5);
                    Service.Log.Warning($"[DDH] Cast observation unavailable: {ex.GetType().Name}");
                }
            }
        }
        else BossWindows.Reset();
        if (_encounterSnapshot is { Territory: 1290 } pt99)
            _encounterSnapshot = _pt99.Protect(pt99, dungeon==4 && floor==99 ?
                Pt99ArenaGuard.FinishHint(pt99,_session.BossModules.ActiveModule,_session.World.Party.Player()) : null);
        else if (_encounterSnapshot is { Territory: 1103, BossOID: 15772 } special &&
            _session.BossModules.ActiveModule?.PrimaryActor is { } primary && primary.InstanceID == special.EncounterId &&
            _session.World.Party.Player() is { } player)
        {
            _encounterSnapshot = _chargeHints.Adapt(special,primary,player,_aiHints,Service.PartyList.Length <= 1);
        }
        else if (_encounterSnapshot is { Territory: 1106, BossOID: 15640 } snapshot)
		{
			var boss = _session.BossModules.ActiveModule?.PrimaryActor;
			bool active = boss != null && boss.InstanceID == snapshot.EncounterId && boss.FindStatus(3420u).HasValue;
			_encounterSnapshot = OrthosArenaGuard.Protect(snapshot, active);
		}
		else if (_encounterSnapshot is { Territory: 1108, BossOID: 15612 } excalibur)
		{
			_encounterSnapshot = OrthosArenaGuard.ProtectExcalibur(excalibur, _session.BossModules.ActiveModule);
		}
	}

	private void ResetPlanningSnapshot()
	{
        DragonHeads.Reset();
        BossWindows.Reset();
        _headRetry = default;
		_planningBuilder?.Reset();
		_encounterSnapshot = null;
	}

	private static Vector2[] BuildCircleDirections()
	{
		Vector2[] array = new Vector2[128];
		for (int i = 0; i < array.Length; i++)
		{
			float x = (float)i * ((float)Math.PI * 2f) / 128f;
			array[i] = new Vector2(MathF.Sin(x), MathF.Cos(x));
		}
		return array;
	}

	public void DrawOverlay()
	{
		IReadOnlyList<MechanicDrawCommand> lastDrawCommands = LastDrawCommands;
		if (lastDrawCommands.Count == 0)
		{
			return;
		}
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null)
		{
			return;
		}
		float y = localPlayer.Position.Y + 0.15f;
		ImDrawListPtr backgroundDrawList = ImGui.GetBackgroundDrawList();
		foreach (MechanicDrawCommand item in lastDrawCommands)
		{
			try
			{
				EmitCommand(backgroundDrawList, item, y);
			}
			catch
			{
			}
		}
	}

	private static void EmitCommand(ImDrawListPtr draw, MechanicDrawCommand cmd, float y)
	{
		if (!(cmd is MechanicDrawZoneCircle mechanicDrawZoneCircle))
		{
			if (!(cmd is MechanicDrawZoneDonut mechanicDrawZoneDonut))
			{
				if (!(cmd is MechanicDrawZoneCone mechanicDrawZoneCone))
				{
					if (!(cmd is MechanicDrawZoneRect { Direction: var direction } mechanicDrawZoneRect))
					{
						if (!(cmd is MechanicDrawZoneCapsule { Direction: var direction2 } mechanicDrawZoneCapsule))
						{
							if (!(cmd is MechanicDrawPolyline mechanicDrawPolyline))
							{
								if (!(cmd is MechanicDrawTriangle mechanicDrawTriangle))
								{
									if (!(cmd is MechanicDrawQuad mechanicDrawQuad))
									{
										if (!(cmd is MechanicDrawLine mechanicDrawLine))
										{
											if (!(cmd is MechanicDrawZoneTriangles mechanicDrawZoneTriangles))
											{
												Vector2 screenPos;
												bool inView;
												if (cmd is MechanicDrawComplexPoly mechanicDrawComplexPoly)
												{
													if (!mechanicDrawComplexPoly.Outline)
													{
														return;
													}
													MechanicDrawPolygonPart[] parts = mechanicDrawComplexPoly.Parts;
													foreach (MechanicDrawPolygonPart mechanicDrawPolygonPart in parts)
													{
														EmitPoly(draw, mechanicDrawPolygonPart.Exterior, y, mechanicDrawComplexPoly.Color, fill: false, closed: true, mechanicDrawComplexPoly.Thickness);
														WPos[][] holes = mechanicDrawPolygonPart.Holes;
														foreach (WPos[] verts in holes)
														{
															EmitPoly(draw, verts, y, mechanicDrawComplexPoly.Color, fill: false, closed: true, mechanicDrawComplexPoly.Thickness);
														}
													}
												}
												else if (cmd is MechanicDrawTextWorld mechanicDrawTextWorld && Service.GameGui.WorldToScreen(ToV3(mechanicDrawTextWorld.Position, y), out screenPos, out inView) && float.IsFinite(screenPos.X) && float.IsFinite(screenPos.Y))
												{
													draw.AddText(screenPos, mechanicDrawTextWorld.Color, mechanicDrawTextWorld.Text);
												}
											}
											else
											{
												for (int k = 0; k + 2 < mechanicDrawZoneTriangles.Vertices.Length; k += 3)
												{
													FillTriangle(draw, ToV3(mechanicDrawZoneTriangles.Vertices[k], y), ToV3(mechanicDrawZoneTriangles.Vertices[k + 1], y), ToV3(mechanicDrawZoneTriangles.Vertices[k + 2], y), WithAlpha(mechanicDrawZoneTriangles.Color, 0.35f));
												}
											}
										}
										else
										{
											EmitPoly(draw, new WPos[2] { mechanicDrawLine.A, mechanicDrawLine.B }, y, mechanicDrawLine.Color, fill: false, closed: false, mechanicDrawLine.Thickness);
										}
									}
									else
									{
										EmitPoly(draw, new WPos[4] { mechanicDrawQuad.A, mechanicDrawQuad.B, mechanicDrawQuad.C, mechanicDrawQuad.D }, y, mechanicDrawQuad.Color, fill: true, closed: true, mechanicDrawQuad.Thickness);
									}
								}
								else
								{
									EmitPoly(draw, new WPos[3] { mechanicDrawTriangle.A, mechanicDrawTriangle.B, mechanicDrawTriangle.C }, y, mechanicDrawTriangle.Color, mechanicDrawTriangle.Filled, closed: true, mechanicDrawTriangle.Thickness);
								}
							}
							else
							{
								EmitPoly(draw, mechanicDrawPolyline.Vertices, y, mechanicDrawPolyline.Color, fill: false, mechanicDrawPolyline.Closed, mechanicDrawPolyline.Thickness);
							}
						}
						else
						{
							WDir wDir = direction2.Normalized();
							WDir wDir2 = new WDir(0f - wDir.Z, wDir.X);
							WPos wPos = mechanicDrawZoneCapsule.Start + wDir * mechanicDrawZoneCapsule.Length;
							EmitPoly(draw, new WPos[4]
							{
								mechanicDrawZoneCapsule.Start - wDir2 * mechanicDrawZoneCapsule.Radius,
								wPos - wDir2 * mechanicDrawZoneCapsule.Radius,
								wPos + wDir2 * mechanicDrawZoneCapsule.Radius,
								mechanicDrawZoneCapsule.Start + wDir2 * mechanicDrawZoneCapsule.Radius
							}, y, mechanicDrawZoneCapsule.Color, !mechanicDrawZoneCapsule.Outline, closed: true, mechanicDrawZoneCapsule.Thickness);
							EmitCircle(draw, mechanicDrawZoneCapsule.Start, mechanicDrawZoneCapsule.Radius, y, mechanicDrawZoneCapsule.Color, !mechanicDrawZoneCapsule.Outline, mechanicDrawZoneCapsule.Thickness);
							EmitCircle(draw, wPos, mechanicDrawZoneCapsule.Radius, y, mechanicDrawZoneCapsule.Color, !mechanicDrawZoneCapsule.Outline, mechanicDrawZoneCapsule.Thickness);
						}
					}
					else
					{
						WDir wDir3 = direction.Normalized();
						WDir wDir4 = new WDir(0f - wDir3.Z, wDir3.X);
						WPos wPos2 = mechanicDrawZoneRect.Origin - wDir3 * mechanicDrawZoneRect.LenBack - wDir4 * mechanicDrawZoneRect.HalfWidth;
						WPos wPos3 = mechanicDrawZoneRect.Origin + wDir3 * mechanicDrawZoneRect.LenFront - wDir4 * mechanicDrawZoneRect.HalfWidth;
						WPos wPos4 = mechanicDrawZoneRect.Origin + wDir3 * mechanicDrawZoneRect.LenFront + wDir4 * mechanicDrawZoneRect.HalfWidth;
						WPos wPos5 = mechanicDrawZoneRect.Origin - wDir3 * mechanicDrawZoneRect.LenBack + wDir4 * mechanicDrawZoneRect.HalfWidth;
						EmitPoly(draw, new WPos[4] { wPos2, wPos3, wPos4, wPos5 }, y, mechanicDrawZoneRect.Color, !mechanicDrawZoneRect.Outline, closed: true, mechanicDrawZoneRect.Thickness);
					}
				}
				else
				{
					EmitCone(draw, mechanicDrawZoneCone.Center, mechanicDrawZoneCone.InnerRadius, mechanicDrawZoneCone.OuterRadius, mechanicDrawZoneCone.Direction.Rad, mechanicDrawZoneCone.HalfAngle.Rad, y, mechanicDrawZoneCone.Color, !mechanicDrawZoneCone.Outline, mechanicDrawZoneCone.Thickness);
				}
			}
			else
			{
				EmitAnnulus(draw, mechanicDrawZoneDonut.Center, mechanicDrawZoneDonut.InnerRadius, mechanicDrawZoneDonut.OuterRadius, y, mechanicDrawZoneDonut.Color, !mechanicDrawZoneDonut.Outline, mechanicDrawZoneDonut.Thickness);
			}
		}
		else
		{
			EmitCircle(draw, mechanicDrawZoneCircle.Center, mechanicDrawZoneCircle.Radius, y, mechanicDrawZoneCircle.Color, !mechanicDrawZoneCircle.Outline, mechanicDrawZoneCircle.Thickness);
		}
	}

	private static void EmitCircle(ImDrawListPtr draw, WPos center, float radius, float y, uint color, bool fill, float thickness)
	{
		Vector3[] array = new Vector3[128];
		for (int i = 0; i < 128; i++)
		{
			Vector2 vector = CircleDirections[i];
			array[i] = new Vector3(center.X + radius * vector.X, y, center.Z + radius * vector.Y);
		}
		if (fill)
		{
			Vector3 a = ToV3(center, y);
			for (int j = 0; j < 128; j++)
			{
				FillTriangle(draw, a, array[j], array[(j + 1) % 128], WithAlpha(color, 0.35f));
			}
		}
		for (int k = 0; k < 128; k++)
		{
			EmitEdge(draw, array[k], array[(k + 1) % 128], WithAlpha(color, 0.9f), thickness);
		}
	}

	private static void EmitAnnulus(ImDrawListPtr draw, WPos center, float inner, float outer, float y, uint color, bool filled, float thickness)
	{
		Vector3[] array = new Vector3[128];
		Vector3[] array2 = new Vector3[128];
		for (int i = 0; i < 128; i++)
		{
			float x = CircleDirections[i].X;
			float y2 = CircleDirections[i].Y;
			array[i] = new Vector3(center.X + inner * x, y, center.Z + inner * y2);
			array2[i] = new Vector3(center.X + outer * x, y, center.Z + outer * y2);
		}
		for (int j = 0; j < 128; j++)
		{
			int num = (j + 1) % 128;
			if (filled)
			{
				uint color2 = WithAlpha(color, 0.35f);
				FillTriangle(draw, array[j], array2[j], array2[num], color2);
				FillTriangle(draw, array[j], array2[num], array[num], color2);
			}
			uint color3 = WithAlpha(color, 0.9f);
			EmitEdge(draw, array2[j], array2[num], color3, thickness);
			EmitEdge(draw, array[j], array[num], color3, thickness);
		}
	}

	private static void EmitCone(ImDrawListPtr draw, WPos center, float inner, float outer, float dirRad, float halfRad, float y, uint color, bool filled, float thickness)
	{
		Vector3[] array = new Vector3[129];
		for (int i = 0; i <= 128; i++)
		{
			float x = dirRad - halfRad + (float)i * (halfRad * 2f) / 128f;
			array[i] = new Vector3(center.X + outer * MathF.Sin(x), y, center.Z + outer * MathF.Cos(x));
		}
		uint color2 = WithAlpha(color, 0.35f);
		uint color3 = WithAlpha(color, 0.9f);
		if (inner > 0.01f)
		{
			Vector3[] array2 = new Vector3[129];
			for (int j = 0; j <= 128; j++)
			{
				float x2 = dirRad - halfRad + (float)j * (halfRad * 2f) / 128f;
				array2[j] = new Vector3(center.X + inner * MathF.Sin(x2), y, center.Z + inner * MathF.Cos(x2));
			}
			for (int k = 0; k < 128; k++)
			{
				if (filled)
				{
					FillTriangle(draw, array2[k], array[k], array[k + 1], color2);
					FillTriangle(draw, array2[k], array[k + 1], array2[k + 1], color2);
				}
				EmitEdge(draw, array[k], array[k + 1], color3, thickness);
				EmitEdge(draw, array2[k], array2[k + 1], color3, thickness);
			}
			EmitEdge(draw, array2[0], array[0], color3, thickness);
			EmitEdge(draw, array2[128], array[128], color3, thickness);
			return;
		}
		Vector3 a = ToV3(center, y);
		for (int l = 0; l < 128; l++)
		{
			if (filled)
			{
				FillTriangle(draw, a, array[l], array[l + 1], color2);
			}
			EmitEdge(draw, array[l], array[l + 1], color3, thickness);
		}
		EmitEdge(draw, a, array[0], color3, thickness);
		EmitEdge(draw, a, array[128], color3, thickness);
	}

	private static void EmitPoly(ImDrawListPtr draw, WPos[] verts, float y, uint color, bool fill, bool closed, float thickness)
	{
		Vector3[] array = new Vector3[verts.Length];
		for (int i = 0; i < verts.Length; i++)
		{
			array[i] = ToV3(verts[i], y);
		}
		if (fill && array.Length >= 3)
		{
			for (int j = 1; j < array.Length - 1; j++)
			{
				FillTriangle(draw, array[0], array[j], array[j + 1], WithAlpha(color, 0.35f));
			}
		}
		uint color2 = WithAlpha(color, 0.9f);
		for (int k = 1; k < array.Length; k++)
		{
			EmitEdge(draw, array[k - 1], array[k], color2, thickness);
		}
		if (closed && array.Length > 1)
		{
			EmitEdge(draw, array[^1], array[0], color2, thickness);
		}
	}

	private static void EmitEdge(ImDrawListPtr draw, Vector3 a, Vector3 b, uint color, float thickness)
	{
		if (WorldDrawHelper.TryClipWorldLineToScreen(Service.GameGui, a, b, out var screenA, out var screenB))
		{
			draw.AddLine(screenA, screenB, color, thickness);
		}
	}

	private static void FillTriangle(ImDrawListPtr draw, Vector3 a, Vector3 b, Vector3 c, uint color)
	{
		WorldDrawHelper.DrawWorldTriangleFilled(draw, Service.GameGui, a, b, c, color);
	}

	private static Vector3 ToV3(WPos p, float y)
	{
		return new Vector3(p.X, y, p.Z);
	}

	private static uint WithAlpha(uint color, float a)
	{
		uint num = (uint)(a * 255f) << 24;
		return (color & 0xFFFFFF) | num;
	}
}
