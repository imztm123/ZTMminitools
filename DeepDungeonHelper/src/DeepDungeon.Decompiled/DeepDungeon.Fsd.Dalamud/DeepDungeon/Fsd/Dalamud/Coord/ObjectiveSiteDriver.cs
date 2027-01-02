// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Map;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Dalamud.Runtime.Search;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal sealed class ObjectiveSiteDriver : IDisposable
{
	private readonly record struct WorkFailure(ObjectiveSiteKind Kind, FailureKind? Failure, FloorObjectEvidence? PassageObservation, NavigationRegionExhaustion? Exhaustion);

	private readonly List<ObjectiveSite> _sites = new List<ObjectiveSite>();

	private string _committedKey = "";
    private readonly HashSet<string> _interruptedGold = new(StringComparer.Ordinal);
    private long _goldGeneration = -1;

	private SiteWorkToken _committedToken;

	private long _lastRebuildMs;

	private ObjectiveSiteSource.ObjectiveSiteFilter _filter = new ObjectiveSiteSource.ObjectiveSiteFilter(OpenBronze: true, OpenSilver: true, OpenGold: true, Banded: true, HuntMobs: true, ProbeRooms: true, Exit: true);

	private DetailedMapRunSnapshot? _map;

	private RunKnowledge? _knowledge;

	private Func<FloorWorkPolicy>? _policy;

	private Action<string, object>? _record;

	private FloorWorkPolicy _workPolicy;

	private bool _routeDirty = true;

	private long _seenKnowledgeRevision = -1L;

	private long _seenInventoryRevision = -1L;

	private long _seenEvidenceVersion = -1L;

	private long _nextAttempt;

	private readonly Dictionary<string, long> _attempts = new Dictionary<string, long>();

	private readonly List<RoomSitePlanner.RouteWorkItem> _routeWork = new List<RoomSitePlanner.RouteWorkItem>();

	private readonly List<(int Room, Vector3 Pos)> _anchors = new List<(int, Vector3)>();

	private readonly List<int> _rooms = new List<int>();

	private int _blindCandidateCount;
	private int _palantirCandidateCount;
	private long? _missingMarkersSince;

	private readonly PalantirProvider _palantir = new PalantirProvider();

	private NormalFloorGraphSnapshot? _normalGraph;

	private FloorActivity _activity;

	private long _geometryGeneration = -1L;

	private RoomSitePlanner.RoomDistanceEstimator? _dist;

	private readonly Dictionary<(int From, int To), List<int>?> _roomPaths = new Dictionary<(int, int), List<int>>();

	private bool _routePassageOpen;

	private bool _routeRebuilt;

	private string _routeState = "";

	private string _routeSource = "";

	private double? _routeRate;

	private string _routeSkipped = "";
	private bool _keptOptionalChest;
    private int _detourRoom = -1;

	private int _routeProductive;

	private bool _routeResolved;

	private RoomSitePlanner.CandidateModel? _model;

	private FloorKnowledge? _modelFloor;

	private int _modelSightCount = -1;

	private int _modelProbeCount = -1;

	private RoomSitePlanner.FloorProbeProfile? _floorProfile;

	private DetailedMapCatalog? _profileCatalog;

	private int _profileFloor = -1;

	internal Func<Vector3?>? ChasePositionProvider;

	private Func<ChestInteractionAttempt, bool>? _canClearChestOvercap;

	private readonly Dictionary<string, (ChestInteractionAttempt Attempt, bool Blocked)> _chestCapacity = new Dictionary<string, (ChestInteractionAttempt, bool)>();

	private readonly Dictionary<string, WorkFailure> _failedWorkKeys = new Dictionary<string, WorkFailure>(StringComparer.Ordinal);

	private readonly HashSet<string> _observedPassageWork = new HashSet<string>(StringComparer.Ordinal);

	private NavBitmap? _navigationMap;

	private int _failureOriginRoom = -1;

	private string? _hoardObservationResult;

    private bool _partyRecovery;

    private readonly List<(Vector3 Position,float Radius)> _partyThreats=new();
    internal static bool RiskOnApproach(Vector3 player,Vector3 goal,Vector3 enemy,float radius)
    {
        var delta=new Vector2(goal.X-player.X,goal.Z-player.Z);
        var relative=new Vector2(enemy.X-player.X,enemy.Z-player.Z);
        float d=delta.LengthSquared();
        if (!float.IsFinite(d+relative.LengthSquared())) return true;
        // Stepping away from an already close mob must remain possible.
        float projection=Vector2.Dot(relative,delta);
        if (projection<=0 && d>0 && (relative-delta).LengthSquared()>radius*radius) return false;
        float t=d>0 ? Math.Clamp(projection/d,0,1) : 0;
        return (relative-delta*t).LengthSquared()<=radius*radius;
    }

    private void ReadPartyThreats(FloorKnowledge floor)
    {
        _partyThreats.Clear();
        if (Service.GameObjects==null) return;
        foreach(var obj in Service.GameObjects)
        {
            if (obj is not IBattleNpc { SubKind:5, IsDead:false, CurrentHp:>0 } enemy) continue;
            bool mimic=PriorityAggroTargeting.IsMimic(enemy.NameId);
            if (!mimic && enemy.NameId!=0 && PriorityAggroTargeting.PullRisk(floor.DungeonId,
                floor.Floor,enemy.NameId)==AggroThreat.Normal) continue;
            _partyThreats.Add((enemy.Position,mimic ? FlexibleDynamicOffsetPolicy.MimicSafetyRadiusMeters :
                FlexibleDynamicOffsetPolicy.ChestSafeHostileRadiusMeters));
        }
    }

    private bool RiskyWork(Vector3 player,ObjectiveSite site)
    {
        if (site.Kind is ObjectiveSiteKind.Passage or ObjectiveSiteKind.PassageSearch ||
            CommitProtected && SiteKey(site)==_committedKey) return false;
        foreach (var threat in _partyThreats)
            if (RiskOnApproach(player,site.Position,threat.Position,threat.Radius)) return true;
        return false;
    }

    internal void SetPartyRecovery(bool active)
    {
        if (_partyRecovery==active) return;
        _partyRecovery=active;
        _routeDirty=true;
        if (active && Head is { Kind:ObjectiveSiteKind.Quota })
        {
            CommitProtected=false;
            ClearCommit();
        }
    }

    internal static bool ClearBeforeLoot(FloorWorkPolicy work,bool partyRecovery,bool passageOpen,bool failedQuota) =>
        !partyRecovery && work.ClearFirst(passageOpen,failedQuota);

    internal static bool CanHunt(bool partyRecovery,bool inCombat,bool hunts,bool leaderCanClear) =>
        inCombat || !partyRecovery && (hunts || leaderCanClear);

    internal static bool CanScoutWhileWeak(bool partyRecovery,FloorWorkPolicy work,bool passageOpen,bool inCombat) =>
        partyRecovery && !passageOpen && !inCombat && !work.HarvestChests && !work.SearchHoard &&
        !work.DiscoveryOnly && !work.TreasureLeader;

    private bool _recoveryChests;
    internal void SetRecoveryChests(bool active)
    {
        if (_recoveryChests==active) return;
        _recoveryChests=active;
        _routeDirty=true;
        _hoardAbandonPolicy.Reset();
        if (active && Head?.Kind!=ObjectiveSiteKind.ConfirmedChest)
        {
            CommitProtected=false;
            ClearCommit();
        }
    }

    // Only sites that passed the usual loot settings, team assignment, capacity,
    // failure, and completion filters can be considered. Never add a room probe.
    internal static ObjectiveSite? RecoveryChest(List<ObjectiveSite> candidates, Vector3 player, string retained)
    {
        ObjectiveSite? best=null;
        float distance=float.PositiveInfinity;
        foreach (var site in candidates)
        {
            if (site.Kind!=ObjectiveSiteKind.ConfirmedChest || site.Status!=ObjectiveSiteStatus.Open) continue;
            float d=Vector3.DistanceSquared(site.Position,player);
            if (!float.IsFinite(d)) continue;
            if (retained.Length!=0 && SiteKey(site)==retained) return site;
            if (d>=distance) continue;
            distance=d;
            best=site;
        }
        return best;
    }

    internal Func<HoardChestRetryEntry,FloorObjectEvidenceSnapshot,Vector3,HoardOpportunity> ProbeDeferred;
	private readonly HoardAbandonPolicy _hoardAbandonPolicy = new HoardAbandonPolicy();

	private bool _hoardAbandonMode;

	private bool _hoardAbandonNormalMonsterFloor;

	private bool _hoardAbandonPlayerAlive;

	private bool _hoardAbandonInCombat;

	private bool _hoardAbandonTransitioning;

	private bool _hoardAbandonEvidenceValid;

	private bool _hoardAbandonNoActiveChestOperation;

	private string _lastHoardAbandonDecisionKey = string.Empty;

	private readonly PassageObservationWindow _passageWindow = new();

	private PassageGoal? _selectedPassage;

	internal bool CommitProtected { get; set; }
	internal HohLanternSurvey Lanterns { get; init; }
	internal bool LanternWaiting { get; set; }

	internal bool KnowledgeHoardAcquired
	{
		get
		{
			RunKnowledge? knowledge = _knowledge;
			if (knowledge == null)
			{
				return false;
			}
			return knowledge.Floor?.HoardAcquired == true;
		}
	}

	internal HoardChestRetryEntry? GetHoardChestRetryEntry(ObjectiveSite site)
	{
		if (site.Kind != ObjectiveSiteKind.ConfirmedChest || site.Chest != FloorChestKind.Banded)
		{
			return null;
		}
		return _knowledge?.Floor?.HoardChestRetry.GetOrCreate(site.Position);
	}

	internal bool IsHoardTarget(in ObjectiveSite site)
	{
		FloorKnowledge? floor = _knowledge?.Floor;
		if (site.Kind != ObjectiveSiteKind.ConfirmedChest || site.Chest != FloorChestKind.Banded || floor == null)
		{
			return false;
		}
		if (_workPolicy.CollectRevealed && !floor.HoardAcquired) return true;
		Vector3? exact = floor.ExactHoardPosition;
		if (exact.HasValue)
		{
			return Vector3.DistanceSquared(site.Position, exact.Value) <= 0.25f;
		}
		return floor.ObservedBandedPositions.Count > 0;
	}

	internal static Vector3? ResolveEffectiveHoardTarget(Vector3? exactHoardPosition, IReadOnlyList<Vector3>? observedBandedPositions)
	{
		if (exactHoardPosition.HasValue)
		{
			return exactHoardPosition;
		}
		if (observedBandedPositions != null && observedBandedPositions.Count > 0)
		{
			return observedBandedPositions[0];
		}
		return null;
	}

	internal string? BlockedWorkReason { get; private set; }

	internal bool WaitingForUnlock => _workPolicy.TreasureLeader && !_activity.PassageOpen
		&& !_activity.InCombat && _routeResolved && _routeWork.Count == 0 && !Head.HasValue;

	internal string? PartyLampWaitReason { get; private set; }

	internal static string DescribeMissingPartyLamp(IReadOnlyList<FloorObjectEvidence> actors, bool seen)
	{
		if (actors.Count == 0) return seen ? "出口物件已消失，等待重新观测。" : "未发现出口物件，等待灯笼出现。";
		if (actors.All(a => NativePassageAvailability.IsRemoved(a.BaseId, a.SharedTimelineState)))
			return "已观测的出口物件均已移除，等待新灯笼出现。";
		if (actors.Any(a => NativePassageAvailability.IsPendingLamp(a.BaseId, a.SharedTimelineState)))
			return "出口暂时不可用，等待灯笼就绪。";
		return "未找到可进入的出口，请检查传送点和可达路线。";
	}

	private bool _seenPartyLamp;

	internal bool PassageSearchExhausted { get; private set; }

	internal void SetHoardAbandonContext(bool hoardMode, bool normalMonsterFloor, bool playerAlive, bool inCombat, bool transitioning, bool evidenceValid, bool noActiveChestOperation)
	{
		_hoardAbandonMode = hoardMode;
		_hoardAbandonNormalMonsterFloor = normalMonsterFloor;
		_hoardAbandonPlayerAlive = playerAlive;
		_hoardAbandonInCombat = inCombat;
		_hoardAbandonTransitioning = transitioning;
		_hoardAbandonEvidenceValid = evidenceValid;
		_hoardAbandonNoActiveChestOperation = noActiveChestOperation;
	}

	internal static ObjectiveSiteDriver? Active { get; private set; }

	internal ObjectiveSite? Head { get; private set; }

	internal SiteWorkToken HeadToken => _committedToken;

	internal IReadOnlyList<ObjectiveSite> Sites => _sites;

	internal IReadOnlyList<RoomSitePlanner.RouteWorkItem> RouteWork => _routeWork;

	internal string Status { get; private set; } = "idle";

	internal int OpenCount
	{
		get
		{
			int num = 0;
			foreach (ObjectiveSite site in _sites)
			{
				if (site.Status == ObjectiveSiteStatus.Open)
				{
					num++;
				}
			}
			return num;
		}
	}

	internal void SetNavigationMap(NavBitmap? map)
	{
		if (_navigationMap != map)
		{
			_navigationMap = map;
			_passageWindow.Reset();
			_observedPassageWork.Clear();
			string[] array = (from pair in _failedWorkKeys
				where pair.Value.Failure == FailureKind.Unreachable
				select pair.Key).ToArray();
			foreach (string key in array)
			{
				_failedWorkKeys.Remove(key);
			}
			_routeDirty = true;
		}
	}

	internal void ClearCommit()
	{
		_committedKey = "";
		_committedToken = default;
		Head = null;
	}

	internal void Configure(ObjectiveSiteSource.ObjectiveSiteFilter filter)
	{
		_filter = filter;
	}

	internal void ConfigureWork(DetailedMapRunSnapshot map, RunKnowledge knowledge, Func<FloorWorkPolicy> policy, Action<string, object> record, Func<ChestInteractionAttempt, bool> canClearChestOvercap)
	{
		_map = map;
		_knowledge = knowledge;
		_policy = policy;
		_record = record;
		_canClearChestOvercap = canClearChestOvercap;
		BlockedWorkReason = null;
		_routeDirty = true;
	}

	internal void MarkRouteDirty()
	{
		_routeDirty = true;
	}

	internal void SetNormalGraph(NormalFloorGraphSnapshot? graph)
	{
		if ((object)_normalGraph != graph)
		{
			_normalGraph = graph;
			_geometryGeneration = -1L;
			_modelFloor = null;
		}
	}

	internal void SetActivity(in FloorActivity activity)
	{
		if (!(_activity == activity))
		{
            // A fight can release the current operation before the next route rebuild.
            // Remember the actual gold chest, never every chest in sight.
            if (activity.InCombat && !_activity.InCombat && _workPolicy.ResumeGold &&
                Head is { Kind: ObjectiveSiteKind.ConfirmedChest, Chest: FloorChestKind.Gold } gold &&
                _committedToken.FloorGeneration == _knowledge?.Floor?.Generation)
                _interruptedGold.Add(SiteKey(gold));
			_activity = activity;
			_routeDirty = true;
		}
	}

	private unsafe void EnsureGeometry(InstanceContentDeepDungeon* dd, FloorKnowledge fk)
	{
		if (_geometryGeneration == fk.Generation && _dist != null)
		{
			return;
		}
        if (_goldGeneration != fk.Generation)
        {
            _interruptedGold.Clear();
            _goldGeneration = fk.Generation;
        }
		_geometryGeneration = fk.Generation;
		_anchors.Clear();
		_rooms.Clear();
		foreach (int reachableRoom in _normalGraph.ReachableRooms)
		{
			if (MapPos.TryGetRoomCenter(dd, reachableRoom, out var center))
			{
				_anchors.Add((reachableRoom, center));
				_rooms.Add(reachableRoom);
			}
		}
		_roomPaths.Clear();
		foreach (int room in _rooms)
		{
			foreach (int room2 in _rooms)
			{
				if (room != room2)
				{
					List<int> list = new List<int>();
					_roomPaths[(room, room2)] = (RoomGraph.TryBuildRoomRoute(dd, room, room2, list) ? list : null);
				}
			}
		}
		_dist = new RoomSitePlanner.RoomDistanceEstimator(_anchors, (int a, int b) => (!_roomPaths.TryGetValue((a, b), out List<int> value)) ? null : value);
	}

	internal static bool ShouldDeferChestForHoardDuringCombat(bool hoardMode, bool inCombat, bool commitProtected, ObjectiveSiteKind headKind)
	{
		return hoardMode && inCombat && !commitProtected && headKind == ObjectiveSiteKind.ConfirmedChest;
	}

	internal static bool IsCombatWalkableHoardSite(ObjectiveSiteKind kind)
	{
		return kind == ObjectiveSiteKind.Hoard || kind == ObjectiveSiteKind.HoardIndicator || kind == ObjectiveSiteKind.Candidate;
	}

	internal static bool HasNoScheduledTreasureWork(int scheduledTreasureWorkCount)
	{
		return scheduledTreasureWorkCount <= 0;
	}

	internal static bool PassageSearchAllowedAfterHoardAbandon(bool passageOpen, bool inCombat, bool searchObligationsResolved, bool noOtherTreasureWork)
	{
		return ((passageOpen && !inCombat) & searchObligationsResolved) && noOtherTreasureWork;
	}

	internal static bool QuotaFallbackAllowedAfterHoardAbandon(bool passageOpen, bool inCombat, bool noOtherTreasureWork, bool huntMobs, bool quotaFailed)
	{
		return noOtherTreasureWork && (!passageOpen | inCombat) && huntMobs && !quotaFailed;
	}

	internal static string SiteKey(in ObjectiveSite s)
	{
		if (s.Key.Length <= 0)
		{
			return $"{(int)s.Kind}:{(int)(s.Position.X * 2f)}:{(int)(s.Position.Z * 2f)}";
		}
		return s.Key;
	}

	internal unsafe void TickDecision(InstanceContentDeepDungeon* dd, Vector3 playerPos, FloorObjectEvidenceSnapshot? evidence)
	{
		Active = this;
		if (dd == null || (object)evidence == null || !evidence.PlayerPosition.HasValue)
		{
			Status = ((evidence == null) ? "no-evidence" : "no-dd");
			Head = null;
		}
		else
		{
			TickKnowledgeDecision(dd, playerPos, evidence);
		}
	}

	private unsafe void TickKnowledgeDecision(InstanceContentDeepDungeon* dd, Vector3 playerPos, FloorObjectEvidenceSnapshot evidence)
	{
		FloorKnowledge floor = _knowledge.Floor;
		if (floor == null)
		{
			Status = "no-floor-knowledge";
			Head = null;
			return;
		}
		long tickCount = Environment.TickCount64;
		if (Lanterns != null)
		{
			_routeDirty |= Lanterns.Observe(evidence, _navigationMap, tickCount);
			if (!_recoveryChests && _activity.PassageOpen && !_activity.InCombat) Lanterns.Step(playerPos, tickCount);
		}
		int num = ((_chestCapacity.Count == 0) ? (-1) : SiteSearchBoundary.ReadStoneCount(dd));
		foreach (var (key, tuple2) in _chestCapacity)
		{
			ChestInteractionAttempt item = tuple2.Item1;
			bool item2 = tuple2.Item2;
            if (item.GoldCapacityDeferred) continue;
			uint? pendingGoldOvercapSlotIndex = item.PendingGoldOvercapSlotIndex;
			if (pendingGoldOvercapSlotIndex.HasValue)
			{
				uint valueOrDefault = pendingGoldOvercapSlotIndex.GetValueOrDefault();
				if (_knowledge.GetPomanderStock(valueOrDefault) < 3)
				{
					goto IL_00db;
				}
			}
			if ((item.SilverCapacityDeferred || item.PendingSilverOvercapStoneRowId.HasValue) && num >= 0 && num < 3)
			{
				goto IL_00db;
			}
			Func<ChestInteractionAttempt, bool>? canClearChestOvercap = _canClearChestOvercap;
			int num2 = ((canClearChestOvercap == null || !canClearChestOvercap(item)) ? 1 : 0);
			goto IL_00dc;
			IL_00db:
			num2 = 0;
			goto IL_00dc;
			IL_00dc:
			bool flag = (byte)num2 != 0;
			if (item2 != flag)
			{
				_chestCapacity[key] = (item, flag);
				_routeDirty = true;
			}
		}
		int localPlayerRoomIndex = RoomGraph.GetLocalPlayerRoomIndex(dd);
		bool flag2 = _routeDirty || _activity.PassageOpen != _routePassageOpen || floor.Revision != _seenKnowledgeRevision || _knowledge.InventoryRevision != _seenInventoryRevision || evidence.Version != _seenEvidenceVersion || tickCount - _lastRebuildMs > 1500;
		if (localPlayerRoomIndex >= 0 && localPlayerRoomIndex != _failureOriginRoom)
		{
			_failureOriginRoom = localPlayerRoomIndex;
			string[] array = (from keyValuePair2 in _failedWorkKeys.Where((KeyValuePair<string, WorkFailure> keyValuePair2) =>
				{
					if (keyValuePair2.Value.Failure == FailureKind.Unreachable)
					{
						ObjectiveSiteKind kind2 = keyValuePair2.Value.Kind;
						return kind2 == ObjectiveSiteKind.Candidate || kind2 == ObjectiveSiteKind.RoomProbe || kind2 == ObjectiveSiteKind.PassageSearch;
					}
					return false;
				})
				select keyValuePair2.Key).ToArray();
			foreach (string key2 in array)
			{
				flag2 |= _failedWorkKeys.Remove(key2);
			}
		}
		if (flag2)
		{
			_lastRebuildMs = tickCount;
			RebuildWorkRoute(dd, evidence, floor, playerPos, localPlayerRoomIndex);
		}
        if (_recoveryChests)
        {
            CommitHead(_routeWork.Count==0 ? null : _routeWork[0].Site);
            Status=Head.HasValue?"revival-chest":"revival-wait";
            return;
        }
		if (_routeWork.Count == 0)
		{
			ObjectiveSite? head = null;
			foreach (ObjectiveSite site in _sites)
			{
				if (site.Status == ObjectiveSiteStatus.Open)
				{
					ObjectiveSiteKind kind = site.Kind;
					if (kind == ObjectiveSiteKind.Passage || kind == ObjectiveSiteKind.Quota || kind == ObjectiveSiteKind.PassageSearch)
					{
						head = site;
						break;
					}
				}
			}
			CommitHead(head);
			Status = (head.HasValue ? $"head={head.Value.Kind} route=empty" : (BlockedWorkReason ?? "work-resolved"));
			EmitRouteRecord(floor);
			return;
		}
		ObjectiveSite? head2 = _routeWork[0].Site;
		if (CommitProtected && _committedKey.Length > 0)
		{
			for (int num4 = 0; num4 < _routeWork.Count; num4++)
			{
				if (SiteKey(_routeWork[num4].Site) == _committedKey && _routeWork[num4].Site.Status == ObjectiveSiteStatus.Open)
				{
					head2 = _routeWork[num4].Site;
					break;
				}
			}
		}
		else if (head2.HasValue && ShouldDeferChestForHoardDuringCombat(_hoardAbandonMode, _activity.InCombat, CommitProtected, head2.Value.Kind))
		{
			for (int i = 0; i < _routeWork.Count; i++)
			{
				ObjectiveSite siteCandidate = _routeWork[i].Site;
				if (siteCandidate.Status == ObjectiveSiteStatus.Open && IsCombatWalkableHoardSite(siteCandidate.Kind))
				{
					head2 = siteCandidate;
					break;
				}
			}
		}
		CommitHead(head2);
		EmitRouteRecord(floor);
		Status = (head2.HasValue ? $"head={head2.Value.Kind}@{head2.Value.RoomIndex} route={_routeWork.Count} rate={floor.ActiveHoardRate?.ToString("0.000") ?? floor.SelectionSource}" : "route-empty");
	}

	private void EmitRouteRecord(FloorKnowledge fk)
	{
		if (!_routeRebuilt)
		{
			return;
		}
		_routeRebuilt = false;
		FloorWorkPolicy workPolicy = _workPolicy;
		Action<string, object>? record = _record;
		if (record != null)
		{
			byte floor = fk.Floor;
			string routeState = _routeState;
			string routeSource = _routeSource;
			double? routeRate = _routeRate;
			string mode = $"hoard={workPolicy.SearchHoard} discovery={workPolicy.DiscoveryOnly} harvest={workPolicy.HarvestChests}";
			string token = ((!string.IsNullOrEmpty(_committedToken.Key)) ? $"{_committedToken.Key}#{_committedToken.Attempt}" : null);
			ObjectiveSite? head = Head;
			object head2;
			if (head.HasValue)
			{
				ObjectiveSite s = head.GetValueOrDefault();
				head2 = $"{s.Kind}:{SiteKey(in s)}";
			}
			else
			{
				head2 = null;
			}
			record("site-route", new
			{
				floor = floor,
				state = routeState,
				source = routeSource,
				rate = routeRate,
				mode = mode,
				token = token,
				head = (string)head2,
				route = _routeWork.Count,
				selected = SelectedKeys(),
				skipped = _routeSkipped,
				keptOptionalChest = _keptOptionalChest,
				passageRoom = _selectedPassage?.Room,
				detourRoom = _detourRoom,
				passageIsSearch = _selectedPassage?.IsSearch,
				productive = _routeProductive,
				passageOpen = _routePassageOpen,
				resolved = _routeResolved,
				blindCandidates = _blindCandidateCount,
				palantirCandidates = _palantirCandidateCount,
				palantirMarkers = _palantir.SourceCount,
				profileAvailable = (_floorProfile?.Available ?? false),
				unrankedSlots = (_model?.UnrankedSlotCount ?? 0),
				probabilityAvailable = (_model?.ProbabilityAvailable ?? false)
			});
		}
	}

    internal static bool SkipForFloor(FloorKnowledge floor,in ObjectiveSite candidate) =>
        candidate.Kind==ObjectiveSiteKind.ConfirmedChest &&
        (TryChestEntity(SiteKey(candidate),out ulong id) && floor.SkipScheduledChest(id) ||
         candidate.Chest==FloorChestKind.Banded && floor.HoardChestRetry.ShouldSuppressSite(candidate.Position));

    internal static bool CapacityRetry(ChestInteractionAttempt attempt) => attempt!=null &&
        (attempt.PendingGoldOvercapSlotIndex.HasValue || attempt.PendingSilverOvercapStoneRowId.HasValue ||
         attempt.SilverCapacityDeferred || attempt.GoldCapacityDeferred);

	private void CommitHead(ObjectiveSite? head)
	{
        if (head is { } next && (_partyRecovery && !_activity.InCombat && next.Kind==ObjectiveSiteKind.Quota ||
            _knowledge?.Floor is { } fk && SkipForFloor(fk,next)))
        {
            _routeDirty=true;
            CommitProtected=false;
            ClearCommit();
            return;
        }
		Head = head;
		if (head.HasValue)
		{
			string text = SiteKey(head.Value);
			if (text != _committedKey)
			{
				_committedKey = text;
				long floorGeneration = _knowledge.Floor?.Generation ?? 0;
				if (!_attempts.TryGetValue(text, out var value))
				{
					value = (_attempts[text] = ++_nextAttempt);
				}
				_committedToken = new SiteWorkToken(floorGeneration, text, value);
			}
		}
		else
		{
			_committedKey = "";
			_committedToken = default;
		}
	}

	private unsafe void RebuildWorkRoute(InstanceContentDeepDungeon* dd, FloorObjectEvidenceSnapshot evidence, FloorKnowledge fk, Vector3 playerPos, int playerRoom)
	{
		_routeDirty = false;
		_seenKnowledgeRevision = fk.Revision;
		_seenInventoryRevision = _knowledge.InventoryRevision;
		_seenEvidenceVersion = evidence.Version;
		FloorWorkPolicy floorWorkPolicy = (_workPolicy = _policy?.Invoke() ?? default(FloorWorkPolicy));
		EnsureGeometry(dd, fk);
		RoomSitePlanner.RoomDistanceEstimator dist = _dist;
		Vector3? exactHoardPosition = fk.ExactHoardPosition;
		int? num = fk.ExactHoardRoomIndex;
		if (exactHoardPosition.HasValue && !num.HasValue)
		{
			int num2 = dist.RoomOf(exactHoardPosition.Value);
			if (num2 >= 0)
			{
				num = num2;
			}
		}
		double? num3 = _knowledge.ObservedHoardRate();
		fk.ActiveHoardRate = num3;
		List<RawWorldPosition> observedSightPositions = fk.ObservedSightPositions;
		int spawnRoom = ((fk.SpawnRoom >= 0) ? fk.SpawnRoom : playerRoom);
		if (_profileFloor != dd->Floor || _profileCatalog != _map?.Catalog)
		{
			_floorProfile = ((_map?.Catalog != null) ? RoomSitePlanner.BuildFloorProfile(_map.Catalog, dd->Floor) : null);
			_profileFloor = dd->Floor;
			_profileCatalog = _map?.Catalog;
		}
		if (_modelFloor != fk || _modelSightCount != observedSightPositions.Count || _modelProbeCount != fk.CompletedProbeCount)
		{
			_model = RoomSitePlanner.BuildCandidateModel(_map?.Catalog, _map?.HoardYield, dd->ActiveLayoutIndex, dd->Floor, spawnRoom, _rooms, observedSightPositions, (int room3, RawWorldPosition pos) => fk.GetProbeKey(room3, in pos), fk.IsProbeCompleted, _floorProfile);
			_modelFloor = fk;
			_modelSightCount = observedSightPositions.Count;
			_modelProbeCount = fk.CompletedProbeCount;
		}
		RoomSitePlanner.CandidateModel model = _model;
		bool modelAvailable = model.ModelAvailable;
		DeepDungeonFloorsetTracker.TryGetCurrentFloorsetState(dd->Floor, out var state);
		FloorsetHoardOpportunity floorsetHoardOpportunity = FloorsetHoardDistributionPolicy.DecideForDungeon(dd->DeepDungeonId, in state, dd->Floor);
		HoardEvidenceState hoardEvidenceState = HoardEvidencePolicy.Resolve(new HoardEvidenceSnapshot
		{
			BandedEnabled = floorWorkPolicy.SearchHoard,
			HoardOpenedThisFloor = fk.HoardAcquired,
			ChatSaysNoHoard = fk.ChatSaysNoHoard,
			ExactHoardObserved = (exactHoardPosition.HasValue || fk.ObservedBandedPositions.Count > 0),
			InheritedNoHoardInferred = fk.InheritedNoHoardInferred,
			CachedHoardIndicatorRoomIndex = num,
			ChatSaysHoard = fk.ChatSaysHoard,
			UsedIntuitionThisFloor = fk.UsedIntuitionThisFloor,
			AwaitingIntuitionResult = fk.IntuitionUsePendingThisFloor,
			IntuitionActive = fk.NativeIntuitionActive,
			FloorsetHoardOpportunity = floorsetHoardOpportunity
		});
		if (hoardEvidenceState == HoardEvidenceState.IntuitionDirect &&
            fk.EvidenceState == HoardEvidenceState.IntuitionNoHoard)
            _record?.Invoke("hoard-evidence-revised", new {
                floor = fk.Floor, dungeon = fk.DungeonId, generation = fk.Generation,
                previous = fk.EvidenceState.ToString(), current = hoardEvidenceState.ToString(),
                exact = exactHoardPosition.HasValue, banded = fk.ObservedBandedPositions.Count,
                disposition = fk.HoardDisposition.ToString()
            });
        fk.EvidenceState = hoardEvidenceState;
		List<(int Room, string Key, Vector3 Pos, float P)> list = new();
		Dictionary<string, double> optionalProb = new Dictionary<string, double>();
		_palantirCandidateCount = 0;
		bool requestedPalantir = false;
		if (floorWorkPolicy.SearchHoard && !fk.HoardAcquired && !fk.HoardChestRetry.HasResolvedOrExhausted && !exactHoardPosition.HasValue && hoardEvidenceState == HoardEvidenceState.BlindSearch)
		{
			if (modelAvailable)
			{
				foreach (RoomSitePlanner.CandidatePoint point in model.Points)
				{
					optionalProb[point.Key] = point.Probability;
					if (model.InitialProbeKeys.Contains(point.Key) || model.DirectProbeKeys.Contains(point.Key))
					{
						list.Add((point.RoomIndex, point.Key, new Vector3(point.Position.X, point.Position.Y, point.Position.Z), (float)point.Probability));
					}
				}
				fk.SelectionSource = "floor-coverage-95";
			}
			else
			{
				fk.SelectionSource = "fallback";
				foreach (int room3 in _rooms)
				{
					if (room3 == spawnRoom)
					{
						continue;
					}
					bool flag = false;
					if (_map?.Catalog != null && _map.Catalog.TryGetRoom(dd->ActiveLayoutIndex, room3, out DetailedMapCatalogRoom room))
					{
						DetailedMapRoomCandidatePlan detailedMapRoomCandidatePlan = DetailedMapRoomCandidatePlanner.BuildPriorityOrder(_map.Catalog, room, dd->Floor, observedSightPositions);
						if (!detailedMapRoomCandidatePlan.UsePalantirFallback)
						{
							flag = true;
							foreach (DetailedMapRoomCandidate directCandidate in detailedMapRoomCandidatePlan.DirectCandidates)
							{
								string probeKey = fk.GetProbeKey(room3, directCandidate.Position);
								list.Add((room3, probeKey, new Vector3(directCandidate.Position.X, directCandidate.Position.Y, directCandidate.Position.Z), 0f));
							}
							foreach (DetailedMapRoomCandidate ordinaryCandidate in detailedMapRoomCandidatePlan.OrdinaryCandidates)
							{
								string probeKey2 = fk.GetProbeKey(room3, ordinaryCandidate.Position);
								list.Add((room3, probeKey2, new Vector3(ordinaryCandidate.Position.X, ordinaryCandidate.Position.Y, ordinaryCandidate.Position.Z), 0f));
							}
						}
					}
					if (flag)
					{
						continue;
					}
					if (!requestedPalantir)
					{
						requestedPalantir = true;
						_palantir.RefreshForSearch();
					}
					foreach (Vector3 item4 in _palantir.GetCandidatePositionsForRoom(dd, room3))
					{
						_palantirCandidateCount++;
						list.Add((room3, fk.GetProbeKey(room3, new RawWorldPosition(item4.X, item4.Y, item4.Z)), item4, 0f));
					}
				}
			}
		}
		_blindCandidateCount = list.Count;
		// Give a late initial sync a chance even if the party opens the gate early.
		bool missingMarkers = requestedPalantir && list.Count == 0 && _palantir.SourceCount == 0;
		_missingMarkersSince = missingMarkers ? _missingMarkersSince ?? Environment.TickCount64 : null;
		bool awaitingMarkers = _missingMarkersSince is long since && Environment.TickCount64 - since < 6000;
        bool extraScout=CanScoutWhileWeak(_partyRecovery,floorWorkPolicy,_activity.PassageOpen,_activity.InCombat);
		List<(int Room, Vector3 Pos, string Purpose)> intel = new List<(int, Vector3, string)>();
		if (!fk.HoardAcquired && !fk.HoardChestRetry.HasResolvedOrExhausted && (hoardEvidenceState == HoardEvidenceState.IntuitionWaitingForIndicator || hoardEvidenceState == HoardEvidenceState.IntuitionActiveUnconfirmed))
		{
			AddIntel(RoomIntelPurpose.IntuitionPosition, excludeSpawn: true);
		}
		if (floorWorkPolicy.HarvestChests)
		{
			AddIntel(RoomIntelPurpose.Discovery, excludeSpawn: false);
		}
		// When the catalog and Palantir have no points, scout for new evidence
		// without taking chest or kill assignments from treasure members.
		else if (!awaitingMarkers && !fk.HoardAcquired && !fk.HoardChestRetry.HasResolvedOrExhausted && !exactHoardPosition.HasValue
			&& floorWorkPolicy.ScoutForHoard(_activity.PassageOpen, hoardEvidenceState == HoardEvidenceState.BlindSearch, list.Count > 0))
		{
			AddIntel(RoomIntelPurpose.Discovery, excludeSpawn: true);
		}
        // A climber with no kill quota can still survey safe, unvisited rooms.
        // These optional probes disappear as soon as the passage opens.
        if (extraScout && _navigationMap!=null)
            AddIntel(RoomIntelPurpose.Discovery,excludeSpawn:true);
		bool flag2 = fk.HoardAcquired;
		if (!flag2)
		{
			bool flag3 = (((uint)hoardEvidenceState <= 2u || hoardEvidenceState == HoardEvidenceState.IntuitionNoHoard) ? true : false);
			flag2 = flag3;
		}
		bool flag4 = flag2 || fk.HoardChestRetry.HasResolvedOrExhausted;
		bool bandedFilter = floorWorkPolicy.IncludeBanded(flag4, fk.HoardChestRetry.HasPending,
            fk.HoardAcquired || fk.HoardChestRetry.HasResolvedOrExhausted);
		ObjectiveSiteSource.ObjectiveSiteFilter filter = new ObjectiveSiteSource.ObjectiveSiteFilter(floorWorkPolicy.OpenBronze, floorWorkPolicy.OpenSilver, floorWorkPolicy.OpenGold, bandedFilter, HuntMobs: true, ProbeRooms: true, Exit: true);
		// Filter blind candidates only. A later indicator or banded chest at this position still wins.
		int skippedProbes = fk.RemoveUnreachableProbes(list);
		List<ObjectiveSite> list2 = ObjectiveSiteSource.Produce(evidence, filter, playerRoom, spawnRoom, _anchors, list, intel);
		list2.RemoveAll((ObjectiveSite objectiveSite2) => objectiveSite2.Kind == ObjectiveSiteKind.HoardIndicator);
		if (!floorWorkPolicy.DiscoveryOnly)
		{
			foreach (FloorKnowledge.ObservedChest c in fk.ObservedChests)
			{
				if (!fk.IsChestCompleted(c.EntityId) && !fk.SkipScheduledChest(c.EntityId))
				{
					FloorChestKind kind = (FloorChestKind)c.Kind;
					if (kind switch
					{
						FloorChestKind.Gold => floorWorkPolicy.OpenGold, 
						FloorChestKind.Silver => floorWorkPolicy.OpenSilver, 
						FloorChestKind.Banded => filter.Banded, 
						_ => floorWorkPolicy.OpenBronze, 
					} && (!evidence.Available || !evidence.Chests.Any((FloorChestEvidence ch) => ch.Object.EntityId == c.EntityId)))
					{
						list2.Add(new ObjectiveSite(-3, ObjectiveSiteKind.ConfirmedChest, c.RoomIndex, c.Position, ObjectiveSiteSource.RewardOf(ObjectiveSiteKind.ConfirmedChest, kind), 3f, ObjectiveSiteStatus.Open, null, kind, $"chest:{c.EntityId}", 0uL));
					}
				}
			}
		}
        if (floorWorkPolicy.HarvestChests)
            for (int i=0;i<list2.Count;i++)
                list2[i]=ChestRouteGuard.Assign(list2[i],dist);
		if (_chestCapacity.Count > 0)
		{
			list2.RemoveAll((ObjectiveSite objectiveSite2) =>
			{
				if (objectiveSite2.Kind == ObjectiveSiteKind.ConfirmedChest)
				{
					string key3 = objectiveSite2.Key;
					if (key3 != null && _chestCapacity.TryGetValue(key3, out (ChestInteractionAttempt, bool) value3))
					{
						return value3.Item2;
					}
				}
				return false;
			});
		}
		if (exactHoardPosition.HasValue && !fk.HoardAcquired && !fk.HoardChestRetry.HasResolvedOrExhausted &&
            !fk.HoardChestRetry.ShouldSuppressSite(exactHoardPosition.Value) &&
            floorWorkPolicy.SearchHoard && !BandedNear(exactHoardPosition.Value))
		{
			list2.Add(new ObjectiveSite(-2, ObjectiveSiteKind.Hoard, num ?? (-1), exactHoardPosition.Value, 1f, 3f, ObjectiveSiteStatus.Open, null, FloorChestKind.Bronze, $"hoard:{exactHoardPosition.Value.X:0.###}:{exactHoardPosition.Value.Y:0.###}:{exactHoardPosition.Value.Z:0.###}", 0uL));
		}
		list2.RemoveAll(candidate=>SkipForFloor(fk,candidate));
		bool flag5 = hoardEvidenceState == HoardEvidenceState.BlindSearch &&
			(skippedProbes > 0 || list.Any(candidate => _failedWorkKeys.ContainsKey(candidate.Key) && !fk.IsProbeCompleted(candidate.Key)));
		if (ClearBeforeLoot(floorWorkPolicy,_partyRecovery,_activity.PassageOpen,_failedWorkKeys.ContainsKey("quota")))
		{
			// Reserve this member's rooms while they open the passage. The
			// knowledge store keeps discovered chests for the later sweep.
			list2.RemoveAll(site => site.Kind is ObjectiveSiteKind.RoomProbe or ObjectiveSiteKind.ConfirmedChest);
		}
		else if (floorWorkPolicy.MemberCount > 1)
		{
			// All clients use the same room ordering, independent of spawn path
			// and local visibility. Live chest evidence often has no room yet.
			int[] rooms = _rooms.OrderBy(r => r).ToArray();
			list2.RemoveAll(site =>
			{
				if (site.Kind is not (ObjectiveSiteKind.RoomProbe or ObjectiveSiteKind.ConfirmedChest)) return false;
				int room = site.RoomIndex >= 0 ? site.RoomIndex : dist.RoomOf(site.Position);
				int rank = Array.IndexOf(rooms, room);
				if (rank < 0 && site.Kind == ObjectiveSiteKind.ConfirmedChest && _anchors.Count > 0)
				{
					var nearest = _anchors.MinBy(a => Vector3.DistanceSquared(a.Pos, site.Position));
					rank = Array.IndexOf(rooms, nearest.Room);
				}
				return !TeamPolicy.OwnsRoom(rank, rooms.Length, floorWorkPolicy.MemberIndex, floorWorkPolicy.MemberCount);
			});
		}
		ExcludeFailedWork(list2, playerPos);
		for (int num4 = 0; num4 < list2.Count; num4++)
		{
			ObjectiveSite s = list2[num4];
			string key = SiteKey(in s);
			if (s.Kind == ObjectiveSiteKind.Candidate && fk.IsProbeCompleted(key))
			{
				list2[num4] = s with
				{
					Status = ObjectiveSiteStatus.Done,
					Reason = "probed"
				};
				continue;
			}
			if (s.Kind == ObjectiveSiteKind.RoomProbe && TryIntelPurpose(key, out var purpose, out var room2) && fk.IsIntelCompleted(room2, purpose))
			{
				list2[num4] = s with
				{
					Status = ObjectiveSiteStatus.Done,
					Reason = "intel"
				};
				continue;
			}
			if (s.Kind == ObjectiveSiteKind.ConfirmedChest && TryChestEntity(key, out var entity) && fk.IsChestCompleted(entity))
			{
				list2[num4] = s with
				{
					Status = ObjectiveSiteStatus.Done,
					Reason = "opened"
				};
				continue;
			}
			ObjectiveSiteKind kind2 = s.Kind;
			if ((kind2 == ObjectiveSiteKind.HoardIndicator || kind2 == ObjectiveSiteKind.Hoard) & flag4)
			{
				list2[num4] = s with
				{
					Status = ObjectiveSiteStatus.Done,
					Reason = "hoard-resolved"
				};
			}
			else if (s.Kind == ObjectiveSiteKind.HoardIndicator && BandedNear(s.Position))
			{
				list2[num4] = s with
				{
					Status = ObjectiveSiteStatus.Done,
					Reason = "revealed"
				};
			}
		}
		bool passageOpen = _activity.PassageOpen;
		_routePassageOpen = passageOpen;
		bool inCombat = _activity.InCombat;
        if (_recoveryChests)
        {
            // Use the normal OpenChestOp path. Don't advance the quota, passage
            // or hoard-search state during a deliberate recovery wait.
            _routeWork.Clear();
            _sites.Clear();
            _selectedPassage=null;
            if (RecoveryChest(list2,playerPos,_committedKey) is { } chest)
            {
                _sites.Add(chest);
                _routeWork.Add(new RoomSitePlanner.RouteWorkItem(chest,0f,0.0));
            }
            return;
        }
		PassageGoal? passageGoal = (_selectedPassage = SelectPassageGoal(dd, evidence, playerPos, dist, out var exhausted, out int singleMarker));
		int num5 = _detourRoom = ChestRouteGuard.DetourRoom(passageGoal,singleMarker);
		Vector3 passagePos = passageGoal?.Position ?? playerPos;
		List<ObjectiveSite> list3 = new List<ObjectiveSite>();
		List<ObjectiveSite> list4 = new List<ObjectiveSite>();
		List<ObjectiveSite> list5 = new List<ObjectiveSite>();
		foreach (ObjectiveSite item5 in list2)
		{
			if (item5.Status != ObjectiveSiteStatus.Open)
			{
				continue;
			}
			switch (item5.Kind)
			{
			case ObjectiveSiteKind.HoardIndicator:
			case ObjectiveSiteKind.Hoard:
			case ObjectiveSiteKind.RoomProbe:
				list3.Add(item5);
				break;
			case ObjectiveSiteKind.ConfirmedChest:
				if (item5.Chest == FloorChestKind.Banded || floorWorkPolicy.HarvestChests ||
                    (floorWorkPolicy.ResumeGold && item5.Chest == FloorChestKind.Gold &&
                     _interruptedGold.Contains(SiteKey(item5))))
				{
					list3.Add(item5);
				}
				else
				{
					list4.Add(item5);
				}
				break;
			case ObjectiveSiteKind.Candidate:
				list5.Add(item5);
				break;
			}
		}
		List<ObjectiveSite> list6 = list5;
		Dictionary<int, List<ObjectiveSite>> workByRoom = new Dictionary<int, List<ObjectiveSite>>();
		List<ObjectiveSite> roomlessRequired = new List<ObjectiveSite>();
		foreach (ObjectiveSite item6 in list3)
		{
			AddWork(item6);
		}
		foreach (ObjectiveSite item7 in list6)
		{
			AddWork(item7);
		}
		Dictionary<int, List<ObjectiveSite>> chestByRoom = new Dictionary<int, List<ObjectiveSite>>();
		foreach (ObjectiveSite item8 in list4)
		{
			if (item8.RoomIndex >= 0)
			{
				if (!chestByRoom.TryGetValue(item8.RoomIndex, out List<ObjectiveSite> value))
				{
					value = (chestByRoom[item8.RoomIndex] = new List<ObjectiveSite>());
				}
				value.Add(item8);
			}
		}
		Dictionary<int, List<ObjectiveSite>> interior = new Dictionary<int, List<ObjectiveSite>>();
		List<int> list8 = new List<int>(workByRoom.Keys);
		list8.Sort();
		List<int> bestOrder = new List<int>(list8);
		List<ObjectiveSite> bestFlat = null;
		double bestScore = double.MaxValue;
		float bestMeters = float.MaxValue;
		string bestSignature = "";
		if (list8.Count <= 6)
		{
			Permute(new List<int>(list8), 0);
			if (list8.Count == 0)
			{
				Consider(new List<int>());
			}
		}
		else
		{
			List<int> list9 = new List<int>();
			List<int> list10 = new List<int>(list8);
			int num6 = playerRoom;
			while (list10.Count > 0)
			{
				int index = 0;
				int num7 = int.MaxValue;
				for (int num8 = 0; num8 < list10.Count; num8++)
				{
					int num9 = NormalGraphDistance(num6, list10[num8]);
					if (num9 < num7)
					{
						num7 = num9;
						index = num8;
					}
				}
				num6 = list10[index];
				list9.Add(list10[index]);
				list10.RemoveAt(index);
			}
			Consider(list9);
			bool flag6 = true;
			int num10 = 0;
			while (flag6 && num10 < list8.Count)
			{
				flag6 = false;
				for (int num11 = 0; num11 < list9.Count; num11++)
				{
					for (int num12 = 0; num12 < list9.Count; num12++)
					{
						if (num11 != num12)
						{
							int item = list9[num11];
							List<int> list11 = new List<int>(list9);
							list11.RemoveAt(num11);
							list11.Insert((num12 > num11) ? (num12 - 1) : num12, item);
							Evaluate(list11, out var flat, out var score, out var meters, out var signature);
							if (score < bestScore - 1E-09 || (Math.Abs(score - bestScore) <= 1E-09 && meters < bestMeters - 1E-06f))
							{
								list9 = list11;
								bestScore = score;
								bestMeters = meters;
								bestSignature = signature;
								bestOrder = new List<int>(list11);
								bestFlat = flat;
								flag6 = true;
							}
						}
					}
				}
				num10++;
			}
		}
		List<int> list12 = ExpandVisit(bestOrder);
		List<ObjectiveSite> list13 = bestFlat ?? new List<ObjectiveSite>();
		HashSet<string> hashSet = new HashSet<string>();
		foreach (ObjectiveSite item9 in list4)
		{
			hashSet.Add(SiteKey(item9));
		}
		int num13 = 0;
		foreach (ObjectiveSite item10 in list13)
		{
			ObjectiveSite s2 = item10;
			if (s2.Kind == ObjectiveSiteKind.ConfirmedChest && hashSet.Contains(SiteKey(in s2)))
			{
				num13++;
			}
		}
		if (num5 >= 0 && (list8.Count == 0 || (passageOpen && list12.Count > 0)))
		{
			HashSet<int> hashSet2 = new HashSet<int>(list12);
			List<int> list14 = new List<int>();
			int num14;
			if (list8.Count != 0)
			{
				num14 = list12[list12.Count - 1];
			}
			else
			{
				num14 = playerRoom;
			}
			int a = num14;
			foreach (int item11 in roomRoute(a, num5) ?? new List<int>())
			{
				if (hashSet2.Add(item11))
				{
					list14.Add(item11);
				}
			}
			if (hashSet2.Add(num5))
			{
				list14.Add(num5);
			}
			foreach (int item12 in list14)
			{
				if (!chestByRoom.ContainsKey(item12))
				{
					continue;
				}
				foreach (ObjectiveSite item13 in InteriorFor(item12))
				{
					if (item13.Kind == ObjectiveSiteKind.ConfirmedChest)
					{
						list13.Add(item13);
						num13++;
					}
				}
			}
		}
		list13.AddRange(roomlessRequired);
		bool canHunt = CanHunt(_partyRecovery,inCombat,_filter.HuntMobs,floorWorkPolicy.LeaderCanClear(fk.HoardAcquired,passageOpen));
		_keptOptionalChest = _committedToken.FloorGeneration == fk.Generation &&
			list3.Count == 0 && list6.Count == 0 &&
			!floorWorkPolicy.HarvestChests && !_failedWorkKeys.ContainsKey("quota") &&
			ChestRouteGuard.ContinueOptional(list13, list4, Head, passageOpen, inCombat, canHunt);
		if (_keptOptionalChest) num13++;
		int num15 = list6.Count;
		foreach (ObjectiveSite item14 in list3)
		{
			ObjectiveSiteKind kind2 = item14.Kind;
			if (kind2 == ObjectiveSiteKind.HoardIndicator || kind2 == ObjectiveSiteKind.Hoard || (item14.Kind == ObjectiveSiteKind.RoomProbe && item14.Key.EndsWith(":IntuitionPosition", StringComparison.Ordinal)))
			{
				num15++;
			}
		}
		bool flag7 = evidence.Available && ((hoardEvidenceState == HoardEvidenceState.BlindSearch && num15 == 0 && !flag5 && fk.CompletedProbeCount > 0) || (hoardEvidenceState == HoardEvidenceState.IntuitionActiveUnconfirmed && _anchors.Count != 0 && _anchors.All(((int Room, Vector3 Pos) anchor) => anchor.Room == spawnRoom || fk.IsIntelCompleted(anchor.Room, RoomIntelPurpose.IntuitionPosition))));
		bool flag8 = flag5 && num15 == 0;
		string text;
		if (flag7)
		{
			text = "unobserved";
		}
		else
		{
			text = (flag8 ? "incomplete" : null);
		}
		if (text != _hoardObservationResult && text != null)
		{
			_record?.Invoke("hoard-" + text, new
			{
				floor = dd->Floor,
				state = hoardEvidenceState,
				completedProbes = fk.CompletedProbeCount,
				RefreshSequence = evidence.RefreshSequence
			});
		}
		_hoardObservationResult = text;
		flag2 = fk.HoardAcquired || (floorWorkPolicy.DiscoveryOnly && fk.ObservedBandedPositions.Count > 0);
		if (!flag2)
		{
			bool flag3 = (((uint)hoardEvidenceState <= 3u || hoardEvidenceState == HoardEvidenceState.IntuitionNoHoard) ? true : false);
			flag2 = flag3;
		}
		bool flag9 = !awaitingMarkers && ((flag2 | flag7) || (hoardEvidenceState == HoardEvidenceState.BlindSearch && num15 == 0));
		int num16 = list3.Count + list6.Count + num13;
		if (QuotaFallbackAllowedAfterHoardAbandon(passageOpen, inCombat, num16 == 0, canHunt, _failedWorkKeys.ContainsKey("quota")))
		{
			list2.Add(new ObjectiveSite(-1, ObjectiveSiteKind.Quota, -1, (ChasePositionProvider?.Invoke()).GetValueOrDefault(playerPos), ObjectiveSiteSource.RewardOf(ObjectiveSiteKind.Quota, FloorChestKind.Bronze), 10f, ObjectiveSiteStatus.Open, null, FloorChestKind.Bronze, "quota", 0uL));
		}
		bool hoardWorkAbandoned = fk.HoardDisposition == HoardWorkDisposition.AbandonedUnreachable;
		HoardChestRetryEntry? abandonTarget = null;
		Vector3? effectiveHoardTarget = ResolveEffectiveHoardTarget(exactHoardPosition, fk.ObservedBandedPositions);
        bool reserved=false;
        if (!fk.HoardAcquired && !hoardWorkAbandoned && fk.HoardChestRetry.ParkedChest is { } parked)
        {
            // Never race the passage decision, a pending interaction, or a
            // teammate's loot receipt. A closed gate can still do quota work.
            reserved=true;
            flag9=false;
            bool idle=num16==0 && list13.Count==0 && !CommitProtected && _hoardAbandonNoActiveChestOperation;
            bool ready=_hoardAbandonMode && _hoardAbandonNormalMonsterFloor &&
                _hoardAbandonPlayerAlive && !inCombat && !_hoardAbandonInCombat &&
                !_hoardAbandonTransitioning && _hoardAbandonEvidenceValid && evidence.Available;
            var opportunity=idle && ready && ProbeDeferred!=null ? ProbeDeferred(parked,evidence,playerPos) : default;
            if (parked.Recheck(DateTime.UtcNow,idle,ready,opportunity))
            {
                _record?.Invoke("hoard-recheck",new { floor=fk.Floor, chest=parked.EntityId,
                    returned=parked.Returned, reason=parked.LastFailureReason,opportunity });
                _routeDirty=true;
                _hoardAbandonPolicy.Reset();
            }
        }
		bool targetExhaustedWithoutOtherChests = !reserved && effectiveHoardTarget.HasValue
			&& (fk.HoardChestRetry.IsExhaustedTargetWithNoOtherTryableChests(effectiveHoardTarget.Value, out abandonTarget)
				|| (num16 == 0 && !fk.HoardAcquired && !fk.HasPendingHoardChest && _failedWorkKeys.Count > 0));
		bool hoardDiscoveryConfirmed = effectiveHoardTarget.HasValue
			&& hoardEvidenceState != HoardEvidenceState.BlindSearch
			&& hoardEvidenceState != HoardEvidenceState.IntuitionPending;
		bool noOtherTreasureWork = HasNoScheduledTreasureWork(num16);
		string targetKey = effectiveHoardTarget.HasValue
			? FormattableString.Invariant($"hoard:{effectiveHoardTarget.Value.X:0.###}:{effectiveHoardTarget.Value.Y:0.###}:{effectiveHoardTarget.Value.Z:0.###}")
			: string.Empty;
		HoardAbandonConditions abandonConditions = new HoardAbandonConditions(
			TargetKey: targetKey,
			HoardMode: _hoardAbandonMode,
			NormalMonsterFloor: _hoardAbandonNormalMonsterFloor,
			HoardDiscoveryConfirmed: hoardDiscoveryConfirmed,
			WaitingForIntuition: hoardEvidenceState == HoardEvidenceState.IntuitionPending || hoardEvidenceState == HoardEvidenceState.IntuitionWaitingForIndicator,
			TargetExhaustedWithoutOtherChests: targetExhaustedWithoutOtherChests,
			NoOtherTreasureWork: noOtherTreasureWork,
			NoActiveChestOperation: _hoardAbandonNoActiveChestOperation,
			PlayerAlive: _hoardAbandonPlayerAlive,
			InCombat: _hoardAbandonInCombat,
			Transitioning: _hoardAbandonTransitioning,
			EvidenceValid: _hoardAbandonEvidenceValid);
		HoardAbandonDecision abandonDecision = _hoardAbandonPolicy.Observe(in abandonConditions, DateTime.UtcNow);
		if (abandonDecision == HoardAbandonDecision.Abandoned && !hoardWorkAbandoned && !fk.HoardAcquired && fk.MarkHoardAbandonedUnreachable())
		{
			hoardWorkAbandoned = true;
			_record?.Invoke("hoard-abandoned", new
			{
				floor = dd->Floor,
				entityId = abandonTarget?.EntityId ?? 0uL,
				position = abandonTarget != null ? new { abandonTarget.Position.X, abandonTarget.Position.Y, abandonTarget.Position.Z } : null,
				observationFailures = abandonTarget?.ObservationFailures ?? 0,
				interactionFailures = abandonTarget?.InteractionFailures ?? 0,
				failureReason = abandonTarget?.LastFailureReason ?? string.Empty,
				reason = "hoard-target-retry-exhausted",
				disposition = fk.HoardDisposition.ToString()
			});
		}
		if (hoardWorkAbandoned)
		{
			flag9 = true;
		}
		fk.SearchObligationsResolved = flag9;
		string decisionKey = string.Join("|",
			abandonDecision,
			abandonConditions.TargetKey,
			abandonConditions.HoardMode,
			abandonConditions.NormalMonsterFloor,
			abandonConditions.HoardDiscoveryConfirmed,
			abandonConditions.WaitingForIntuition,
			abandonConditions.TargetExhaustedWithoutOtherChests,
			abandonConditions.NoOtherTreasureWork,
			abandonConditions.NoActiveChestOperation,
			abandonConditions.PlayerAlive,
			abandonConditions.InCombat,
			abandonConditions.Transitioning,
			abandonConditions.EvidenceValid,
			hoardWorkAbandoned);
		if (!string.Equals(decisionKey, _lastHoardAbandonDecisionKey, StringComparison.Ordinal))
		{
			_lastHoardAbandonDecisionKey = decisionKey;
			_record?.Invoke("hoard-abandon-decision", new
			{
				floor = dd->Floor,
				decision = abandonDecision.ToString(),
				target = abandonConditions.TargetKey,
				hoardMode = abandonConditions.HoardMode,
				normalMonsterFloor = abandonConditions.NormalMonsterFloor,
				hoardDiscovered = abandonConditions.HoardDiscoveryConfirmed,
				waitingForIntuition = abandonConditions.WaitingForIntuition,
				targetExhaustedWithoutOtherChests = abandonConditions.TargetExhaustedWithoutOtherChests,
				noOtherTreasureWork = abandonConditions.NoOtherTreasureWork,
				noActiveChestOperation = abandonConditions.NoActiveChestOperation,
				playerAlive = abandonConditions.PlayerAlive,
				inCombat = abandonConditions.InCombat,
				transitioning = abandonConditions.Transitioning,
				evidenceValid = abandonConditions.EvidenceValid,
				abandoned = hoardWorkAbandoned,
                disposition = fk.HoardDisposition.ToString(),
                acquired = fk.HoardAcquired, passageOpen, resolved = flag9,
                evidence = hoardEvidenceState.ToString(), remainingWork = num16
			});
		}
		ObjectiveSite? objectiveSite = null;
		bool flag10 = PassageSearchAllowedAfterHoardAbandon(passageOpen, inCombat, flag9, list3.Count == 0 && list6.Count == 0);
		bool partyExit = FixedPartyRuntimeBridge.TeamSize > 1 && passageOpen;
		if (partyExit && evidence.PassageActors.Count > 0) _seenPartyLamp = true;
		PartyLampWaitReason = partyExit && flag10 && num16 == 0 && !passageGoal.HasValue && !awaitingMarkers
			? DescribeMissingPartyLamp(evidence.PassageActors, _seenPartyLamp) : null;
		PassageSearchExhausted = (!partyExit || Lanterns?.Avoiding == true) && flag10 && num16 == 0 && exhausted;
		string text2;
		if (flag10 && num16 == 0 && !passageGoal.HasValue)
		{
			text2 = PassageSearchExhausted && Lanterns?.Avoiding == true
                ? L10n.Text("天宫未找到可安全前往的真灯笼，已停止探索，请手动接管。",
                    "No safe Beacon of Passage found in Heaven-on-High. Exploration stopped. Please take over.")
                : PartyLampWaitReason ?? (PassageSearchExhausted ? "已完成地图标记的出口探查，找不到尚可尝试的灯笼。" : DescribePassageBlock(evidence));
		}
		else
		{
			flag2 = !flag9 && num16 == 0;
			if (flag2)
			{
				bool flag3 = ((hoardEvidenceState == HoardEvidenceState.IntuitionPending || (uint)(hoardEvidenceState - 7) <= 2u) ? true : false);
				flag2 = flag3;
			}
			if (flag2)
			{
				text2 = ((hoardEvidenceState == HoardEvidenceState.IntuitionPending) ? "等待本层感知回报。" : "找宝工作未完成，等待新的宝藏观测或可达探查点。");
			}
			else
			{
				text2 = null;
			}
		}
		string text3 = awaitingMarkers ? "等待 Palantir 同步宝藏点位。" : text2;
		if (text3 != BlockedWorkReason)
		{
			BlockedWorkReason = text3;
			_record?.Invoke("floor-work-block", new
			{
				floor = dd->Floor,
				reason = text3,
				failed = _failedWorkKeys.Select((KeyValuePair<string, WorkFailure> keyValuePair) => new
				{
					Key = keyValuePair.Key,
					reason = keyValuePair.Value.Failure?.ToString()
				}).ToArray(),
				observedPassagePoints = _observedPassageWork.ToArray()
			});
		}
		if (flag10 && passageGoal.HasValue)
		{
			PassageGoal valueOrDefault = passageGoal.GetValueOrDefault();
			if (Lanterns != null && num16 == 0 && !valueOrDefault.IsSearch && evidence.Available)
			{
				var candidates = new HohLanternPolicy.Option[evidence.PassageActors.Count];
				bool committed = false;
				for (int j=0; j<candidates.Length; ++j)
				{
					var actor = evidence.PassageActors[j];
					var beacon = new PassageBeacon(actor.GameObjectId, actor.BaseId, actor.SharedTimelineState,
						Lanterns.Locate(actor.BaseId,actor.Position,dist.RoomOf(actor.Position),_anchors), actor.Position);
					var candidate = new PassageGoal(beacon.Room, beacon.Position, beacon.ActorId);
					bool eligible = !_failedWorkKeys.ContainsKey(candidate.Key) && !_observedPassageWork.Contains(candidate.Key);
					candidates[j] = new(beacon, actor.LanternArg, Lanterns.Stable(beacon.ActorId), eligible, dist.Meters(playerPos,actor.Position));
					if (CommitProtected && Head is {Kind: ObjectiveSiteKind.Passage} prior && prior.ActorId == beacon.ActorId &&
						!NativePassageAvailability.IsRemoved(beacon.BaseId,beacon.State)) committed = true;
				}
				bool near = partyExit && ExitPassageOp.PartyRange.Contains(playerPos,valueOrDefault.Position);
				valueOrDefault = Lanterns.Choose(valueOrDefault,candidates,playerPos,committed || HohLanternPolicy.Trigger.Contains(playerPos,valueOrDefault.Position),
					inCombat,LanternWaiting || near,Environment.TickCount64);
				_selectedPassage = valueOrDefault;
			}
			objectiveSite = new ObjectiveSite(-100, valueOrDefault.IsSearch ? ObjectiveSiteKind.PassageSearch : ObjectiveSiteKind.Passage, valueOrDefault.Room, valueOrDefault.Position, ObjectiveSiteSource.RewardOf(ObjectiveSiteKind.Passage, FloorChestKind.Bronze), 4f, ObjectiveSiteStatus.Open, null, FloorChestKind.Bronze, valueOrDefault.Key, valueOrDefault.ActorId);
			list2.Add(objectiveSite.Value);
		}
		_sites.Clear();
		_sites.AddRange(list2);
		_routeWork.Clear();
		foreach (ObjectiveSite item15 in list13)
		{
			ObjectiveSite s3 = item15;
			string key2 = SiteKey(in s3);
			_routeWork.Add(new RoomSitePlanner.RouteWorkItem(s3, 0f, optionalProb.TryGetValue(key2, out var value2) ? value2 : 0.0));
		}
		if (objectiveSite.HasValue)
		{
			ObjectiveSite valueOrDefault2 = objectiveSite.GetValueOrDefault();
			_routeWork.Add(new RoomSitePlanner.RouteWorkItem(valueOrDefault2, 0f, 0.0));
		}
        // Temporary veto only. Keep assignment, availability and mandatory
        // treasure work, without logging a failed route or a completed chest.
        if (_partyRecovery && !inCombat && _routeWork.Count>0)
        {
            ReadPartyThreats(fk);
            if (_partyThreats.Count>0) _routeWork.RemoveAll(work=>RiskyWork(playerPos,work.Site));
        }
        if (!CommitProtected && _committedToken.FloorGeneration==fk.Generation)
            ChestRouteGuard.Retain(_routeWork,Head,floorWorkPolicy.HarvestChests ||
                (!passageOpen && list3.Count == 0 && list6.Count == 0),inCombat);
		fk.PendingWorkCount = num16;
		fk.RequiredWorkRemaining = num16;
		fk.PendingIntelWork = list3.Exists((ObjectiveSite objectiveSite2) => objectiveSite2.Kind == ObjectiveSiteKind.RoomProbe);
		fk.PendingBandedWork = list3.Exists((ObjectiveSite objectiveSite2) => objectiveSite2.Kind == ObjectiveSiteKind.ConfirmedChest && objectiveSite2.Chest == FloorChestKind.Banded);
		fk.WorkDecisionInitialized = true;
		_routeRebuilt = true;
		_routeState = hoardEvidenceState.ToString();
		_routeSource = fk.SelectionSource;
		_routeRate = num3;
		_routeProductive = num16;
		_routePassageOpen = passageOpen;
		_routeResolved = flag9;
		_routeSkipped = "";
		List<string> list15 = new List<string>();
		HashSet<string> hashSet3 = new HashSet<string>();
		foreach (RoomSitePlanner.RouteWorkItem item16 in _routeWork)
		{
			hashSet3.Add(SiteKey(item16.Site));
		}
		foreach (ObjectiveSite item17 in list2)
		{
			ObjectiveSite s4 = item17;
			if (s4.Status == ObjectiveSiteStatus.Open && s4.Kind != ObjectiveSiteKind.Quota && !hashSet3.Contains(SiteKey(in s4)))
			{
				list15.Add(SiteKey(in s4));
			}
		}
		_routeSkipped = string.Join(",", list15);
		void AddIntel(RoomIntelPurpose purpose2, bool excludeSpawn)
		{
			string item2 = purpose2.ToString();
			foreach (var (num17, item3) in _anchors)
			{
				if ((!excludeSpawn || num17 != spawnRoom) && !fk.IsIntelCompleted(num17, purpose2))
				{
                    if (extraScout && purpose2==RoomIntelPurpose.Discovery &&
                        (_navigationMap==null || !_navigationMap.CanStand(item3) ||
                        !_navigationMap.CanTraverse(playerPos,item3) || !HoardAccess.TrapFree(evidence,playerPos,item3))) continue;
                    intel.Add((num17, item3, item2));
				}
			}
		}
		void AddWork(in ObjectiveSite reference)
		{
			if (reference.RoomIndex < 0)
			{
				roomlessRequired.Add(reference);
			}
			else
			{
				if (!workByRoom.TryGetValue(reference.RoomIndex, out List<ObjectiveSite> value3))
				{
					value3 = (workByRoom[reference.RoomIndex] = new List<ObjectiveSite>());
				}
				value3.Add(reference);
			}
		}
		bool BandedNear(Vector3 pos)
		{
			if (!fk.ObservedChests.Any((FloorKnowledge.ObservedChest observedChest) => observedChest.Kind == 3 && Vector3.Distance(observedChest.Position, pos) < 4f))
			{
				if (evidence.Available && BandedChestLocator.TryFindNearestAround(evidence, pos, 4f, out var position))
				{
					return position.HasValue;
				}
				return false;
			}
			return true;
		}
		bool Better(double num17, float num18, string strA)
		{
			if (!(num17 < bestScore - 1E-09))
			{
				if (Math.Abs(num17 - bestScore) <= 1E-09)
				{
					if (!(num18 < bestMeters - 1E-06f))
					{
						if (Math.Abs(num18 - bestMeters) <= 1E-06f)
						{
							return string.CompareOrdinal(strA, bestSignature) < 0;
						}
						return false;
					}
					return true;
				}
				return false;
			}
			return true;
		}
		unsafe Vector3 CenterOf(int roomIndex)
		{
			if (!MapPos.TryGetRoomCenter(dd, roomIndex, out var center))
			{
				return playerPos;
			}
			return center;
		}
		void Consider(List<int> order)
		{
			Evaluate(order, out var flat2, out var score2, out var meters2, out var signature2);
			if (bestFlat == null || Better(score2, meters2, signature2))
			{
				bestScore = score2;
				bestMeters = meters2;
				bestSignature = signature2;
				bestOrder = new List<int>(order);
				bestFlat = flat2;
			}
		}
		void Evaluate(List<int> order, out List<ObjectiveSite> reference, out double reference2, out float reference3, out string reference4)
		{
			reference = FlattenVisit(ExpandVisit(order));
			reference2 = RoomSitePlanner.ExpectedSearchSeconds(playerPos, reference, (Vector3 a2, Vector3 b) => dist.Meters(a2, b), optionalProb);
			reference3 = RouteMeters(reference, RouteTerminal(order));
			reference4 = string.Join('>', reference.Select((ObjectiveSite objectiveSite2) => objectiveSite2.Key));
		}
		List<int> ExpandVisit(IReadOnlyList<int> roomOrder)
		{
			List<int> list16 = new List<int>();
			HashSet<int> hashSet4 = new HashSet<int>();
			int a2 = playerRoom;
			foreach (int item18 in roomOrder)
			{
				if (!hashSet4.Contains(item18))
				{
					List<int> list17 = roomRoute(a2, item18);
					if (list17 != null)
					{
						foreach (int item19 in list17)
						{
							if (hashSet4.Add(item19))
							{
								list16.Add(item19);
							}
						}
					}
					if (hashSet4.Add(item18))
					{
						list16.Add(item18);
					}
					a2 = item18;
				}
			}
			if (playerRoom >= 0 && hashSet4.Add(playerRoom))
			{
				list16.Insert(0, playerRoom);
			}
			return list16;
		}
		List<ObjectiveSite> FlattenVisit(IReadOnlyList<int> visit)
		{
			List<ObjectiveSite> list16 = new List<ObjectiveSite>();
			foreach (int item20 in visit)
			{
				list16.AddRange(InteriorFor(item20));
			}
			return list16;
		}
		List<ObjectiveSite> InteriorFor(int num17)
		{
			if (!interior.TryGetValue(num17, out List<ObjectiveSite> value3))
			{
				List<ObjectiveSite> list16 = new List<ObjectiveSite>();
				if (workByRoom.TryGetValue(num17, out List<ObjectiveSite> value4))
				{
					list16.AddRange(value4);
				}
				if (chestByRoom.TryGetValue(num17, out List<ObjectiveSite> value5))
				{
					list16.AddRange(value5);
				}
				value3 = (interior[num17] = ((list16.Count > 0) ? OrderRoomItems(num17, list16) : list16));
			}
			return value3;
		}
		List<ObjectiveSite> OrderRoomItems(int num17, List<ObjectiveSite> items)
		{
			Vector3 start = ((num17 == playerRoom) ? playerPos : CenterOf(num17));
			List<ObjectiveSite> list16 = new List<ObjectiveSite>(items.Count);
			foreach (ObjectiveSite item21 in items.OrderBy((ObjectiveSite x) => x.Key ?? string.Empty, StringComparer.Ordinal).ToList())
			{
				int index2 = list16.Count;
				double num18 = double.MaxValue;
				for (int num19 = 0; num19 <= list16.Count; num19++)
				{
					List<ObjectiveSite> list17 = new List<ObjectiveSite>(list16.Count + 1);
					list17.AddRange(list16);
					list17.Insert(num19, item21);
					double num20 = RoomSitePlanner.ExpectedSearchSeconds(start, list17, (Vector3 a2, Vector3 b) => dist.Meters(a2, b), optionalProb);
					if (num20 < num18)
					{
						num18 = num20;
						index2 = num19;
					}
				}
				list16.Insert(index2, item21);
			}
			return list16;
		}
		void Permute(List<int> items, int k)
		{
			if (k == items.Count)
			{
				Consider(items);
			}
			else
			{
				for (int i = k; i < items.Count; i++)
				{
					List<int> list16 = items;
					int index2 = k;
					int index3 = i;
					int value3 = items[i];
					int value4 = items[k];
					list16[index2] = value3;
					items[index3] = value4;
					Permute(items, k + 1);
					list16 = items;
					index3 = k;
					index2 = i;
					value4 = items[i];
					value3 = items[k];
					list16[index3] = value4;
					items[index2] = value3;
				}
			}
		}
		float RouteMeters(IReadOnlyList<ObjectiveSite> readOnlyList, Vector3 terminalPos)
		{
			float num17 = 0f;
			Vector3 a2 = playerPos;
			foreach (ObjectiveSite readOnly in readOnlyList)
			{
				num17 += dist.Meters(a2, readOnly.Position);
				a2 = readOnly.Position;
			}
			return num17 + dist.Meters(a2, terminalPos);
		}
		Vector3 RouteTerminal(List<int> order)
		{
			if (!passageOpen)
			{
				if (order.Count <= 0)
				{
					return playerPos;
				}
				return CenterOf(order[order.Count - 1]);
			}
			return passagePos;
		}
		List<int>? roomRoute(int a2, int b)
		{
			return dist.RouteBetween(a2, b);
		}
	}

	private int NormalGraphDistance(int from, int to)
	{
		if (from < 0 || to < 0)
		{
			return 999;
		}
		if (from == to)
		{
			return 0;
		}
		NormalFloorGraphSnapshot normalGraph = _normalGraph;
		if (!(normalGraph != null))
		{
			return 999;
		}
		return normalGraph.RoomDistances[from, to];
	}

	private string SelectedKeys()
	{
		List<string> list = new List<string>(_routeWork.Count);
		foreach (RoomSitePlanner.RouteWorkItem item in _routeWork)
		{
			list.Add(SiteKey(item.Site));
		}
		return string.Join(",", list);
	}

	private static bool TryIntelPurpose(string key, out RoomIntelPurpose purpose, out int room)
	{
		purpose = RoomIntelPurpose.Discovery;
		room = -1;
		if (!key.StartsWith("probe:", StringComparison.Ordinal))
		{
			return false;
		}
		string[] array = key.Split(':');
		if (array.Length == 3 && int.TryParse(array[1], out room))
		{
			return Enum.TryParse<RoomIntelPurpose>(array[2], out purpose);
		}
		return false;
	}

	private static bool TryChestEntity(string key, out ulong entity)
	{
		entity = 0uL;
		if (key.StartsWith("chest:", StringComparison.Ordinal))
		{
			return ulong.TryParse(key.Substring(6), out entity);
		}
		return false;
	}

	internal ChestInteractionAttempt? TakeChestOvercapObservation(string key)
	{
		if (!_chestCapacity.TryGetValue(key, out (ChestInteractionAttempt, bool) value) || value.Item2 || !_chestCapacity.Remove(key))
		{
			return null;
		}
		return value.Item1;
	}

	internal (RunFloorRoutePointFact[] Route, string? Unavailable) BuildNonHoardRoute(Vector3 origin, int originRoom)
	{
		RoomSitePlanner.RoomDistanceEstimator dist = _dist;
		if (dist != null)
		{
			PassageGoal? selectedPassage = _selectedPassage;
			if (selectedPassage.HasValue)
			{
				PassageGoal valueOrDefault = selectedPassage.GetValueOrDefault();
				if (originRoom < 0 || valueOrDefault.Room < 0 || (originRoom != valueOrDefault.Room && dist.RouteBetween(originRoom, valueOrDefault.Room) == null))
				{
					return (Route: Array.Empty<RunFloorRoutePointFact>(), Unavailable: "origin and passage objective have no room route");
				}
				List<RunFloorRoutePointFact> list = new List<RunFloorRoutePointFact>
				{
					new RunFloorRoutePointFact(originRoom, new RawWorldPosition(origin.X, origin.Y, origin.Z), RunFloorRoutePointKind.Origin)
				};
				List<int> list2 = new List<int> { originRoom };
				foreach (int item3 in dist.RouteBetween(originRoom, valueOrDefault.Room) ?? new List<int>())
				{
					if (list2[list2.Count - 1] != item3)
					{
						list2.Add(item3);
					}
				}
				if (list2[list2.Count - 1] != valueOrDefault.Room)
				{
					list2.Add(valueOrDefault.Room);
				}
				foreach (int room in list2)
				{
					Vector3 item = _anchors.Find(((int Room, Vector3 Pos) a) => a.Room == room).Pos;
					Vector3 position = ((list.Count == 1 && room == originRoom) ? origin : item);
					List<ObjectiveSite> list3 = _sites.Where((ObjectiveSite s) => s.Kind == ObjectiveSiteKind.ConfirmedChest && s.Status == ObjectiveSiteStatus.Open && s.RoomIndex == room && s.Chest != FloorChestKind.Banded).ToList();
					while (list3.Count > 0)
					{
						ObjectiveSite item2 = list3.MinBy((ObjectiveSite c) => dist.Meters(position, c.Position));
						list3.Remove(item2);
						position = item2.Position;
						list.Add(new RunFloorRoutePointFact(room, new RawWorldPosition(position.X, position.Y, position.Z), RunFloorRoutePointKind.RetainedVisibleChest));
					}
				}
				list.Add(new RunFloorRoutePointFact(valueOrDefault.Room, new RawWorldPosition(valueOrDefault.Position.X, valueOrDefault.Position.Y, valueOrDefault.Position.Z), RunFloorRoutePointKind.Passage));
				return (Route: list.ToArray(), Unavailable: null);
			}
		}
		return (Route: Array.Empty<RunFloorRoutePointFact>(), Unavailable: "no reachable passage objective is available");
	}

	private unsafe PassageGoal? SelectPassageGoal(InstanceContentDeepDungeon* dd, FloorObjectEvidenceSnapshot evidence, Vector3 player, RoomSitePlanner.RoomDistanceEstimator distance, out bool exhausted, out int singleMarker)
	{
		exhausted = false;
		int PassageRoom(FloorObjectEvidence actor)
        {
            int room=distance.RoomOf(actor.Position);
            return Lanterns?.Locate(actor.BaseId,actor.Position,room,_anchors) ?? room;
        }
        List<PassageBeacon> list = new List<PassageBeacon>(evidence.PassageActors.Count);
		using (IEnumerator<FloorObjectEvidence> enumerator = evidence.PassageActors.GetEnumerator())
		{
			FloorObjectEvidence current;
			for (; enumerator.MoveNext(); list.Add(new PassageBeacon(current.GameObjectId, current.BaseId, current.SharedTimelineState, PassageRoom(current), current.Position)))
			{
				current = enumerator.Current;
				string key = $"pass:{current.GameObjectId}";
				if (!_failedWorkKeys.TryGetValue(key, out var value))
				{
					continue;
				}
				FloorObjectEvidence? passageObservation = value.PassageObservation;
				if (passageObservation.HasValue)
				{
					FloorObjectEvidence valueOrDefault = passageObservation.GetValueOrDefault();
					if (!(valueOrDefault.Position != current.Position) && valueOrDefault.SharedTimelineState == current.SharedTimelineState)
					{
						goto IL_00e9;
					}
				}
				if (!NativePassageAvailability.IsAvailable(current.BaseId, current.SharedTimelineState))
				{
					goto IL_00e9;
				}
				goto IL_0111;
				IL_0111:
				_failedWorkKeys.Remove(key);
				continue;
				IL_00e9:
				if (value.Failure != FailureKind.PassageUnobserved || !NativePassageAvailability.IsRemoved(current.BaseId, current.SharedTimelineState))
				{
					continue;
				}
				goto IL_0111;
			}
		}
		List<PassageSearchPoint> list2 = new List<PassageSearchPoint>();
		Span<InstanceContentDeepDungeon.RoomFlags> mapData = dd->MapData;
		int num = 0;
		foreach (var (num2, position) in _anchors)
		{
			if ((mapData[num2] & InstanceContentDeepDungeon.RoomFlags.Passage) == 0)
			{
				continue;
			}
			num++;
			list2.Add(new PassageSearchPoint(num2, position));
			if (_navigationMap == null)
			{
				continue;
			}
			foreach (PassageSearchPoint passageObservationPoint in _navigationMap.PassageObservationPoints)
			{
				if (passageObservationPoint.Room == num2)
				{
					list2.Add(passageObservationPoint);
				}
			}
		}
		singleMarker = num == 1 && list.Count == 1 && dd->DeepDungeonId != 2 &&
            list[0].BaseId != 2009507 && list[0].ActorId != 0 ? list2[0].Room : -1;
		// The object list can briefly lose the lamp when crossing rooms.
		// Never carry a missing actor across floors or over positive removal evidence.
		bool partyExit = FixedPartyRuntimeBridge.TeamSize > 1 && _activity.PassageOpen;
		bool verifyingAbsence = partyExit
			&& _passageWindow.AwaitingConfirmation(list.Count, evidence.Available && evidence.ScannedObjectCount > 0,
				evidence.RefreshSequence, Environment.TickCount64);
		if (verifyingAbsence && Head is { Kind: ObjectiveSiteKind.Passage } prior
			&& _selectedPassage is { } previous && previous.ActorId == prior.ActorId
			&& Lanterns?.Avoids(previous.ActorId) != true && !_failedWorkKeys.ContainsKey(previous.Key)) return previous;
		long num3;
		if (CommitProtected)
		{
			ObjectiveSite? head = Head;
			if (head.HasValue)
			{
				ObjectiveSite valueOrDefault2 = head.GetValueOrDefault();
				if (valueOrDefault2.Kind == ObjectiveSiteKind.Passage)
				{
					num3 = (long)valueOrDefault2.ActorId;
					goto IL_0274;
				}
			}
		}
		num3 = 0L;
		goto IL_0274;
		IL_0274:
		ulong committed = (ulong)num3;
		if (!partyExit && committed != 0L && Lanterns?.Avoids(committed) != true)
		{
			PassageGoal? selectedPassage = _selectedPassage;
			if (selectedPassage.HasValue)
			{
				PassageGoal valueOrDefault3 = selectedPassage.GetValueOrDefault();
				if (valueOrDefault3.ActorId == committed && !evidence.PassageActors.Any((FloorObjectEvidence a) => a.GameObjectId == committed))
				{
					return valueOrDefault3;
				}
			}
		}
		bool Eligible(PassageGoal goal) => !_failedWorkKeys.ContainsKey(goal.Key) && !_observedPassageWork.Contains(goal.Key);
        if (_activity.PassageOpen && !_activity.InCombat && Lanterns is { } survey &&
            (survey.Avoiding || survey.WideHall && list.Count==0 && !partyExit))
            return survey.FindExit(list, list2, _anchors, _navigationMap?.PassageObservationPoints,
                point => distance.Meters(player,point), Eligible, _selectedPassage, partyExit,
                Environment.TickCount64, out exhausted);
		if (partyExit)
			return PassageGoalPolicy.SelectParty(list, list2, point => distance.Meters(player, point), Eligible,
				_selectedPassage?.ActorId ?? 0, committed);
		PassageGoal? result = PassageGoalPolicy.Select(list, list2, point => distance.Meters(player, point), Eligible, committed);
		if (result.HasValue || verifyingAbsence || !_activity.PassageOpen || !evidence.Available || evidence.ScannedObjectCount == 0 || num == 0)
		{
			return result;
		}
		int num4 = 0;
		Span<InstanceContentDeepDungeon.RoomFlags> span = mapData;
		for (int num5 = 0; num5 < span.Length; num5++)
		{
			if ((span[num5] & InstanceContentDeepDungeon.RoomFlags.Passage) != 0)
			{
				num4++;
			}
		}
		exhausted = num4 == num && !_failedWorkKeys.Values.Any((WorkFailure failed) => failed.Kind == ObjectiveSiteKind.Passage && failed.Failure == FailureKind.PassageUnobserved) && list2.All((PassageSearchPoint point) => _observedPassageWork.Contains(new PassageGoal(point.Room, point.Position, 0uL, point.Door).Key)) && list.All((PassageBeacon beacon) =>
		{
			bool flag = NativePassageAvailability.IsRemoved(beacon.BaseId, beacon.State);
			if (!flag)
			{
				WorkFailure value2 = default;
				bool flag2 = NativePassageAvailability.IsAvailable(beacon.BaseId, beacon.State) && _failedWorkKeys.TryGetValue(new PassageGoal(beacon.Room, beacon.Position, beacon.ActorId).Key, out value2);
				if (flag2)
				{
					bool flag3;
					switch (value2.Failure)
					{
					case FailureKind.Unreachable:
					case FailureKind.PassageNoTransfer:
						flag3 = true;
						break;
					default:
						flag3 = false;
						break;
					}
					flag2 = flag3;
				}
				flag = flag2;
			}
			return flag;
		});
		return null;
	}

	private void ExcludeFailedWork(List<ObjectiveSite> sites, Vector3 player)
	{
		if (_failedWorkKeys.Count == 0)
		{
			return;
		}
		float offset = CombatPositionNavigation.CurrentYOffset;
		sites.RemoveAll((ObjectiveSite site) =>
		{
			string key = SiteKey(in site);
			if (!_failedWorkKeys.TryGetValue(key, out var value))
			{
				return false;
			}
			NavigationRegionExhaustion exhaustion = value.Exhaustion;
			if (exhaustion == null || exhaustion.AppliesTo(_navigationMap, player, site.Position, offset))
			{
				return true;
			}
			_failedWorkKeys.Remove(key);
			return false;
		});
	}

	private string DescribePassageBlock(FloorObjectEvidenceSnapshot evidence)
	{
		if (!evidence.Available)
		{
			return "等待出口物件观测。";
		}
		if (_failedWorkKeys.Any((KeyValuePair<string, WorkFailure> entry) => entry.Value.Kind == ObjectiveSiteKind.Passage && entry.Value.Failure == FailureKind.PassageNoTransfer))
		{
			return "已踩过出口，但未确认转层。等待出口状态更新。";
		}
		if (_failedWorkKeys.Any((KeyValuePair<string, WorkFailure> entry) =>
		{
			ObjectiveSiteKind kind = entry.Value.Kind;
			return (kind == ObjectiveSiteKind.Passage || kind == ObjectiveSiteKind.PassageSearch) && entry.Value.Failure == FailureKind.Unreachable;
		}))
		{
			return "出口或探查点不可达。等待新的可达位置或地形。";
		}
		if (_observedPassageWork.Count <= 0)
		{
			return "尚未观测到可用灯笼或出口探查位置。";
		}
		return "已观测指定出口区域，等待可用灯笼出现。";
	}

	private void RejectWorkKey(string key, WorkFailure failure)
	{
		if (failure.Kind == ObjectiveSiteKind.Candidate && failure.Failure == FailureKind.ProbeNoStand && _knowledge?.Floor is { } floor)
		{
			// Room transitions and bitmap refreshes clear transient work failures. An exhausted
			// blind probe stays excluded for this floor generation, including a return to this room.
			floor.MarkProbeUnreachable(key);
			_record?.Invoke("hoard-probe-skipped", new { floor = floor.Floor, key, reason = "no-stand", scope = "floor" });
		}
		else
		{
			_failedWorkKeys[key] = failure;
		}
		_sites.RemoveAll((ObjectiveSite s) => SiteKey(in s) == key);
		_routeWork.RemoveAll((RoomSitePlanner.RouteWorkItem w) => SiteKey(w.Site) == key);
	}

	internal void ReportWorkOutcome(SiteWorkToken token, ObjectiveSite site, SiteWorkOutcome outcome, FailureKind? failure, FloorObjectEvidenceSnapshot? evidence, ChestInteractionAttempt? chest, NavigationRegionExhaustion? exhaustion, HoardInterruptionFlags interruptionFlags = HoardInterruptionFlags.None)
	{
		FloorKnowledge floorKnowledge = _knowledge?.Floor;
		if (floorKnowledge == null || floorKnowledge.Generation != token.FloorGeneration || !_attempts.TryGetValue(token.Key, out var value) || value != token.Attempt)
		{
			return;
		}
        if (outcome==SiteWorkOutcome.PolicySkipped && site.Kind==ObjectiveSiteKind.ConfirmedChest)
        {
            if (SiteKey(site)!=token.Key) return;
            bool deferred=site.Chest!=FloorChestKind.Banded && CapacityRetry(chest);
            if (deferred) _chestCapacity[token.Key]=(chest!,true);
            else
            {
                _chestCapacity.Remove(token.Key);
                if (TryChestEntity(token.Key,out var id)) floorKnowledge.SkipChest(id);
            }
            _interruptedGold.Remove(token.Key);
            _attempts.Remove(token.Key);
            _sites.RemoveAll(x=>SiteKey(x)==token.Key);
            _routeWork.RemoveAll(x=>SiteKey(x.Site)==token.Key);
            if (_committedToken==token)
            {
                ClearCommit();
                CommitProtected=false;
            }
            _routeDirty=true;
            _record?.Invoke("chest-work-skipped",new { floor=floorKnowledge.Floor,
                key=token.Key,token.Attempt,kind=site.Chest.ToString(),deferred,
                state=site.Chest==FloorChestKind.Banded?floorKnowledge.HoardChestRetry.Find(site.Position)?.State.ToString():null,
                dispatches=chest?.NativeDispatchCount });
            return;
        }
		for (int i = 0; i < _sites.Count; i++)
		{
			if (SiteKey(_sites[i]) == token.Key)
			{
				ObjectiveSite objectiveSite = _sites[i];
				ObjectiveSiteStatus objectiveSiteStatus = ((outcome == SiteWorkOutcome.Completed) ? ObjectiveSiteStatus.Done : ObjectiveSiteStatus.Open);
				ObjectiveSiteStatus status = objectiveSiteStatus;
				_sites[i] = objectiveSite with
				{
					Status = status,
					Reason = failure?.ToString()
				};
				break;
			}
		}
		if (outcome != SiteWorkOutcome.Cancelled) _interruptedGold.Remove(token.Key);
		if (outcome == SiteWorkOutcome.Cancelled && site.Kind == ObjectiveSiteKind.ConfirmedChest && site.Chest == FloorChestKind.Banded)
		{
			floorKnowledge.HoardChestRetry.CancelPending(site.Position, "work-cancelled", DateTime.UtcNow);
		}
		if (outcome == SiteWorkOutcome.Failed)
		{
			if (site.Kind == ObjectiveSiteKind.Passage)
				Lanterns?.Failed(site.ActorId, failure?.ToString() ?? "unknown");
            if (site.Kind == ObjectiveSiteKind.PassageSearch && Lanterns!=null && (Lanterns.Avoiding || Lanterns.WideHall))
                Lanterns.FailedProbe(token.Key);
			if (site.Kind == ObjectiveSiteKind.ConfirmedChest && site.Chest == FloorChestKind.Banded)
			{
				HoardChestRetryEntry entry = floorKnowledge.HoardChestRetry.GetOrCreate(site.Position);
				DateTime utcNow = DateTime.UtcNow;
				bool navigationFailure = failure == FailureKind.Unreachable || exhaustion != null || !TryFindBandedChest(evidence, site.Position, out var _);
				HoardInterruptionFlags flags = interruptionFlags;
				bool interrupted = flags != HoardInterruptionFlags.None;
				if (entry.Parked)
                {
                    _attempts.Remove(token.Key);
                    _hoardAbandonPolicy.Reset();
                }
                else if (entry.Returned && navigationFailure && !interrupted && (chest?.NativeDispatchCount??0)==0)
                    entry.MarkExhausted("return-route-failed",utcNow);
                else entry.RecordFailure(navigationFailure, interrupted, failure?.ToString() ?? "unknown", utcNow, flags);
			}
			else
			{
				FloorObjectEvidence? passageObservation = null;
				if (site.Kind == ObjectiveSiteKind.Passage && (object)evidence != null && evidence.Available)
				{
					foreach (FloorObjectEvidence passageActor in evidence.PassageActors)
					{
						if (passageActor.GameObjectId == site.ActorId)
						{
							passageObservation = passageActor;
							break;
						}
					}
				}
				RejectWorkKey(token.Key, new WorkFailure(site.Kind, failure, passageObservation, exhaustion));
			}
		}
		if (outcome == SiteWorkOutcome.Completed)
		{
            if (site.Kind!=ObjectiveSiteKind.Passage && site.Kind!=ObjectiveSiteKind.PassageSearch &&
                !(site.Kind==ObjectiveSiteKind.ConfirmedChest && site.Chest==FloorChestKind.Banded))
                floorKnowledge.HoardChestRetry.ParkedChest?.OtherWorkCompleted();
			RoomIntelPurpose purpose;
			int room;
			ulong entity;
			if (site.Kind == ObjectiveSiteKind.PassageSearch)
			{
				Vector3? vector = evidence?.PlayerPosition;
				if (vector.HasValue)
				{
					Vector3 valueOrDefault = vector.GetValueOrDefault();
					_observedPassageWork.Add(token.Key);
					_record?.Invoke("passage-area-observed", new
					{
						floor = floorKnowledge.Floor,
						Key = token.Key,
						sequence = evidence.RefreshSequence,
						position = new { x=valueOrDefault.X,y=valueOrDefault.Y,z=valueOrDefault.Z }
					});
				}
			}
			else if (site.Kind == ObjectiveSiteKind.Candidate)
			{
				floorKnowledge.MarkProbeCompleted(token.Key);
			}
			else if (TryIntelPurpose(token.Key, out purpose, out room))
			{
				floorKnowledge.MarkIntelCompleted(room, purpose);
			}
			else if (TryChestEntity(token.Key, out entity))
			{
				floorKnowledge.MarkChestCompleted(entity);
			}
		}
		if (outcome == SiteWorkOutcome.Completed && site.Kind == ObjectiveSiteKind.ConfirmedChest && site.Chest == FloorChestKind.Banded)
		{
			floorKnowledge.HoardChestRetry.GetOrCreate(site.Position).MarkCompleted("work-completed", DateTime.UtcNow);
		}
		_routeDirty = true;
		ObjectiveSite? head = Head;
		if (head.HasValue && SiteKey(head.GetValueOrDefault()) == token.Key)
		{
			ClearCommit();
			CommitProtected = false;
		}
	}

	private static bool TryFindBandedChest(FloorObjectEvidenceSnapshot? evidence, Vector3 position, out FloorChestEvidence chest)
	{
		chest = default(FloorChestEvidence);
		if (evidence == null || !evidence.Available)
		{
			return false;
		}
		foreach (FloorChestEvidence chest2 in evidence.Chests)
		{
			if (chest2.Kind == FloorChestKind.Banded && Vector3.DistanceSquared(chest2.Object.Position, position) <= 9f)
			{
				chest = chest2;
				return true;
			}
		}
		return false;
	}

	public void Dispose()
	{
		if (Active == this)
		{
			Active = null;
		}
		_sites.Clear();
		_routeWork.Clear();
		_chestCapacity.Clear();
		_failedWorkKeys.Clear();
        _interruptedGold.Clear();
		Head = null;
		_committedKey = "";
		_committedToken = default;
		Status = "disposed";
	}
}
