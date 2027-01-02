#nullable enable
#nullable disable warnings
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-24.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.ClientState.Statuses;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Encounter;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Dalamud.Utilities;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed class FloorBossController : IDisposable
{
	private const float BossNavigationArrivalTolerance = 3f;

	private const uint SteelStatusId = 1100u;

	private const uint StrengthStatusId = 687u;

	private const uint PtHasteStatusId = 4718u;

	private readonly byte _floor;

	private readonly RunContext _ctx;

	private readonly NavigationHelper _navHelper;

	private readonly PomanderManager _pomanderManager;

	private readonly FloorItemExecutor _items;

	private readonly DirectMovementController _preparationHold = new DirectMovementController("boss preparation");

	private bool _preparing;
    private long _prepareUntil;

	private readonly Func<string, FloorObjectiveKind, bool> _requireMovementPermission;

	private readonly Action<string> _setStatus;

	private readonly Action<string, object> _recordReplayEvent;

	private readonly Action<byte, IPlayerCharacter> _recordBossSnapshot;

	private DateTime _nextBossDiagnosticAtUtc = DateTime.MinValue;

	private string _lastOrthosDemicloneLog = string.Empty;

	private readonly Func<bool>? _coordEscapeActive;

	private readonly IBossMovementStrategy? _movementStrategy;

	private string? _movementFailure;

	private EncounterReadiness? _lastMechanicReadiness;

	private bool _movementStarted;

	internal string? MovementFailure => _movementFailure;

    internal readonly BossReviveWindow Reentry=new();
    private long _nextBossObservation;

    private static BossLife Life(IBattleChara boss) =>
        new(boss.GameObjectId,boss.BaseId,boss.MaxHp,boss.CurrentHp,
            CombatTargetingHelpers.IsFighting(boss) || boss.IsCasting);

    private void RememberBoss(long now)
    {
        if (now<_nextBossObservation || Reentry.Holding) return;
        _nextBossObservation=now+250;
        if (_ctx.FarmingPlan is not {ReusesSave:false} || !Service.Condition[ConditionFlag.InCombat]) return;
        if (Service.TargetManager.Target is IBattleChara { SubKind:5, IsDead:false, IsTargetable:true } selected &&
            selected.GameObjectId==_ctx.CombatAssist.SelectedId)
            Reentry.Remember(Life(selected));
    }

    private void TraceReturn(BossLife boss,bool weakened)
    {
        _recordReplayEvent("boss-revival",new {floor=_floor,stage=Reentry.Stage.ToString(),reason=Reentry.Reason,
            boss=boss.Id,baseId=boss.Base,hp=boss.Hp,maxHp=boss.Max,engaged=boss.Fighting,weakened});
    }

    internal void OnPlayerDeath()
    {
        if (_ctx.FarmingPlan is not {ReusesSave:false} || !Reentry.Arm()) return;
        _ctx.CombatAssist.Suspend();
        _ctx.ForgetPreparation();
        TraceReturn(default,false);
    }

    private bool WaitForBossReset(long now, IPlayerCharacter local)
    {
        if (!Reentry.Holding) return false;
        bool fighting=CombatTargetingHelpers.CombatActive();
        var before=Reentry.Stage;
        BossLife candidate=default;
        // Locate the replacement once. Recheck the live actor by ID on each
        // later frame so a long Weakness timer never requires a full table scan.
        if (!fighting && Reentry.ConfirmedId!=0 &&
            Service.GameObjects.SearchById(Reentry.ConfirmedId) is IBattleChara
                {SubKind:5,IsDead:false,IsTargetable:true,CurrentHp:>0} current)
            candidate=Life(current);
        else if (!fighting)
        {
            foreach(var obj in Service.GameObjects)
            {
                if (obj is not IBattleChara {SubKind:5,IsDead:false,IsTargetable:true,CurrentHp:>0} enemy ||
                    enemy.BaseId!=Reentry.ExpectedBase) continue;
                if (candidate.Known) { Reentry.Release("ambiguous"); TraceReturn(default,false); return false; }
                candidate=Life(enemy);
            }
        }
        bool weak=false;
        foreach (var status in local.StatusList)
            if (RevivalWindow.Weakness(status.StatusId)) { weak=true; break; }
        bool wait=Reentry.Wait(now,candidate,fighting,weak,
            _ctx.DutyCompletionObserved || _ctx.DutyFailureObserved || _ctx.Duty.PassageOpen);
        if (before!=Reentry.Stage) TraceReturn(candidate,weak);
        if (!wait) return false;
        if (_movementStarted || _preparing) SuspendMovement();
        _ctx.CombatAssist.Suspend();
        Status=Reentry.WaitingForWeakness
            ? L10n.Text("首领已重置，等待衰弱消失后重新准备。","Boss reset. Waiting for Weakness to end before preparing.")
            : L10n.Text("正在确认首领是否已重置。","Checking whether the boss has reset.");
        return true;
    }

	internal bool UsesSpinStrategy { get; }

	internal string MovementStrategyName => _movementStrategy?.Name ?? "spin";

	internal bool MovementStarted => _movementStarted;

	internal bool AllowsCombatAssist
	{
		get
		{
            if (Reentry.Holding || _ctx.PartyBoss.Holding && _ctx.PartyBoss.Applies(_ctx.Duty.DungeonId,_floor)) return false;
			if (_movementFailure == null)
			{
				if (!UsesSpinStrategy)
				{
					ref EncounterReadiness? lastMechanicReadiness = ref _lastMechanicReadiness;
					if (!lastMechanicReadiness.HasValue)
					{
						return false;
					}
					return lastMechanicReadiness.GetValueOrDefault().Kind == EncounterReadinessKind.Ready;
				}
				return true;
			}
			return false;
		}
	}

	internal bool RequestsNorthCamera
	{
		get
		{
			if (_movementStarted)
			{
				return _movementStrategy?.RequestsNorthCamera ?? false;
			}
			return false;
		}
	}

	private bool BossNavigationResolved { get; set; }

	private string Status
	{
		set
		{
			_setStatus(value);
		}
	}

	private FarmingItemPolicy ItemPolicy => FarmingItemPolicy.For(_ctx.FarmingPlan?.Mode);

	public FloorBossController(byte floor, RunContext context, NavigationHelper navigation, PomanderManager pomanders, FloorItemExecutor items, Func<string, FloorObjectiveKind, bool> requireMovementPermission, Action<string> setStatus, Action<string, object> recordReplayEvent, Action<byte, IPlayerCharacter> recordBossSnapshot, FloorExplorationController floorRuntime, Func<IBossMovementStrategy>? spinBossMovementFactory = null, Func<bool>? coordEscapeActive = null)
	{
		_floor = floor;
		_ctx = context;
		_navHelper = navigation;
		_coordEscapeActive = coordEscapeActive;
		_pomanderManager = pomanders;
		_items = items;
		_requireMovementPermission = requireMovementPermission;
		_setStatus = setStatus;
		_recordReplayEvent = recordReplayEvent;
		_recordBossSnapshot = recordBossSnapshot;
		bool baseUsesSpin = floorRuntime.Kind == FloorRuntimeKind.Boss && DeepDungeonBossPolicy.UsesSpin(floorRuntime.DungeonId, floor, context.FarmingPlan?.Mode);
		UsesSpinStrategy = EmergencyTakeoverPolicy.AllowsBossSpin(
			floorRuntime.DungeonId,
			floor,
			context.FarmingPlan?.EmergencyTakeover == true,
			Service.LocalPlayer?.ClassJob.RowId,
			baseUsesSpin);
		if (!UsesSpinStrategy)
		{
			_movementStrategy = new NormalBossMovementStrategy(floorRuntime);
			return;
		}
		try
		{
			_movementStrategy = spinBossMovementFactory?.Invoke();
			if (_movementStrategy == null)
			{
				_movementFailure = "Required spin movement factory is unavailable.";
			}
		}
		catch (Exception ex)
		{
			_movementFailure = "Spin initialization failed: " + ex.Message;
		}
		if (_movementFailure != null)
		{
			Service.Log.Error("[FloorPhase] " + _movementFailure);
		}
	}

	public void Dispose()
	{
		try
		{
			SuspendMovement();
		}
		finally
		{
			_preparationHold.Dispose();
		}
	}

	private void StopMovement()
	{
		if (_movementStarted)
		{
			_movementStarted = false;
			try
			{
				_movementStrategy?.Stop();
			}
			finally
			{
				_navHelper.Cancel();
			}
			_recordReplayEvent("boss-movement-stopped", new
			{
				floor = _floor,
				strategy = MovementStrategyName
			});
		}
	}

	internal void SuspendMovement()
	{
		try
		{
			StopMovement();
		}
		finally
		{
			_preparing = false;
        _prepareUntil = 0;
			_preparationHold.SuppressInput = false;
		}
	}

	public unsafe void Update(InstanceContentDeepDungeon* dd)
	{
        if (_floor == 30 && dd->DeepDungeonId == 3 && _ctx.Encounters is EncounterMechanicHost host)
            host.DragonHeads.Drain(_recordReplayEvent);
		if (_movementFailure != null || _movementStrategy == null)
		{
			SuspendMovement();
			_navHelper.Cancel();
			Status = "Boss floor - fault (" + MovementStrategyName + "): " + _movementFailure;
			return;
		}
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null || localPlayer.IsDead || _ctx.Duty.IsTransitioning || Service.Condition[ConditionFlag.BetweenAreas] || Service.Condition[ConditionFlag.BetweenAreas51])
		{
			SuspendMovement();
			Status = "Boss floor - waiting for player or floor";
			return;
		}
		if (_ctx.Duty.PassageOpen)
		{
			SuspendMovement();
			return;
		}
        if (_ctx.PartyBoss.Update(_ctx,dd->DeepDungeonId,_floor,
            Service.Condition[ConditionFlag.InCombat],_ctx.DutyCompletionObserved || _ctx.DutyFailureObserved))
        {
            if (_movementStarted || _preparing) SuspendMovement();
            _ctx.CombatAssist.Suspend();
            _ctx.ForgetPreparation();
            Status=_ctx.PartyBoss.Status;
            return;
        }
		if (!_requireMovementPermission("boss objective", FloorObjectiveKind.DefeatBoss))
		{
			SuspendMovement();
			return;
		}
        long now=Environment.TickCount64;
        RememberBoss(now);
        bool allyFighting=_ctx.PartyBoss.Fighting && _ctx.PartyBoss.Applies(dd->DeepDungeonId,_floor);
        if (allyFighting && Reentry.Holding) Reentry.Release("party-fighting");
        bool checking=Reentry.Holding;
        if (WaitForBossReset(now,localPlayer)) return;
        bool interrupted=allyFighting || checking && Reentry.CombatResumed;
        if (interrupted && _preparing) SuspendMovement();
        if (!interrupted && TryPrepareApproach(dd))
		{
			StopMovement();
			return;
		}
        if (Reentry.Holding)
        {
            Reentry.Release("prepared");
            TraceReturn(default,false);
        }
		try
		{
			if (!_movementStarted)
			{
				_navHelper.Cancel();
				_movementStarted = true;
				_movementStrategy.Start();
				_recordReplayEvent("boss-movement-started", new
				{
					floor = _floor,
					strategy = _movementStrategy.Name
				});
			}
			string text = _movementStrategy.Update(dd);
			if (text != null)
			{
				Status = text;
			}
			if (UsesSpinStrategy)
			{
				UpdateManagedEncounter(dd, text, liveEncounter: true);
			}
		}
		catch (Exception ex)
		{
			_movementFailure = MovementStrategyName + " execution failed: " + ex.Message;
			Service.Log.Error(ex, "[FloorPhase] " + _movementFailure);
			try
			{
				SuspendMovement();
			}
			catch (Exception exception)
			{
				Service.Log.Error(exception, "[FloorPhase] failed boss movement cleanup");
			}
			Status = "Boss floor - fault: " + _movementFailure;
		}
	}

	internal void ReportMechanicReadiness(EncounterReadiness readiness)
	{
		EncounterReadiness? lastMechanicReadiness = _lastMechanicReadiness;
		if (lastMechanicReadiness.HasValue)
		{
			EncounterReadiness valueOrDefault = lastMechanicReadiness.GetValueOrDefault();
			if (valueOrDefault.Kind == readiness.Kind && valueOrDefault.Detail == readiness.Detail)
			{
				return;
			}
		}
		_lastMechanicReadiness = readiness;
		_recordReplayEvent("boss-mechanic-readiness", new
		{
			floor = _floor,
			state = readiness.Kind.ToString(),
			Detail = readiness.Detail,
			ObservedAt = readiness.ObservedAt
		});
		if (readiness.Failed)
		{
			Service.Log.Error($"[FloorPhase] Boss mechanics {readiness.Kind}: {readiness.Detail}" + (EurekaOrthosPolicy.IsEurekaOrthos(_ctx.Duty.DungeonId) ? $" activeModule={(_ctx.Encounters as EncounterMechanicHost)?.ActiveModuleName ?? "-"}" : ""));
		}
		else
		{
			Service.Log.Info($"[FloorPhase] Boss mechanics {readiness.Kind}: {readiness.Detail}" + (EurekaOrthosPolicy.IsEurekaOrthos(_ctx.Duty.DungeonId) ? $" activeModule={(_ctx.Encounters as EncounterMechanicHost)?.ActiveModuleName ?? "-"}" : ""));
		}
	}

	internal unsafe bool TryPrepareApproach(InstanceContentDeepDungeon* dd)
	{
		if (dd == null || !EurekaOrthosPolicy.AllowsAutomaticBossBuffs(dd->DeepDungeonId))
		{
			return false;
		}
		ActionManager* ptr = ActionManager.Instance();
		int num;
		if (!_ctx.Duty.PassageOpen && !Service.Condition[ConditionFlag.InCombat])
		{
			IPlayerCharacter localPlayer = Service.LocalPlayer;
			if (localPlayer != null && !localPlayer.IsDead)
			{
				if (_items.Session.Pending == null)
				{
					IPlayerCharacter? localPlayer2 = Service.LocalPlayer;
					if ((localPlayer2 == null || !localPlayer2.IsCasting) && !Service.Condition[ConditionFlag.Casting] && (ptr == null || !(ptr->AnimationLock > 0f)))
					{
						// A confirmed use clears Pending before the shared cooldown ends.
                        // Keep the preparation window bounded even if a request is refused.
                        long now = Environment.TickCount64;
                        if (_prepareUntil == 0) _prepareUntil = now + 13000;
                        bool waiting = _preparing && DateTime.UtcNow < _items.Session.NextUseAtUtc;
                        num = now < _prepareUntil && (waiting || TryMaintainBossBuffs(dd)) ? 1 : 0;
						goto IL_0092;
					}
				}
				num = 1;
				goto IL_0092;
			}
		}
		num = 0;
		goto IL_0092;
		IL_0092:
		bool flag = (byte)num != 0;
		if (_preparing != flag)
		{
			_preparing = flag;
			_preparationHold.SuppressInput = flag;
			_recordReplayEvent("boss-preparation", new
			{
				floor = _floor,
				waiting = flag
			});
		}
		if (!flag)
		{
			return false;
		}
		Status = "Boss floor - preparing items before approach";
		return true;
	}

	private void RecordBossCombatSnapshot()
	{
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		DateTime utcNow = DateTime.UtcNow;
		if (localPlayer != null && !(utcNow < _nextBossDiagnosticAtUtc))
		{
			_nextBossDiagnosticAtUtc = utcNow.AddSeconds(1.0);
			_recordBossSnapshot(_floor, localPlayer);
		}
	}

	public unsafe void UpdateManagedEncounter(InstanceContentDeepDungeon* dd, string? status, bool liveEncounter)
	{
		Status = status ?? "Boss floor - managed encounter";
		if (liveEncounter)
		{
			RecordBossCombatSnapshot();
			if (Service.Condition[ConditionFlag.InCombat])
			{
				TryMaintainBossBuffs(dd);
			}
		}
	}

	internal unsafe void UpdateApproach(InstanceContentDeepDungeon* dd)
	{
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null)
		{
			Status = "Boss floor - waiting for player";
		}
		else if (Service.Condition[ConditionFlag.BetweenAreas] || Service.Condition[ConditionFlag.BetweenAreas51])
		{
			Status = "Boss floor - waiting for floor load to complete";
			_navHelper?.Cancel();
		}
		else
		{
			if (!_requireMovementPermission("boss objective", FloorObjectiveKind.DefeatBoss))
			{
				return;
			}
			RecordBossCombatSnapshot();
			Func<bool>? coordEscapeActive = _coordEscapeActive;
			if (coordEscapeActive != null && coordEscapeActive())
			{
				Status = "Boss floor - internal mechanic escape";
				return;
			}
			if (Service.Condition[ConditionFlag.InCombat])
			{
				TryMaintainBossBuffs(dd);
				if (!BossNavigationResolved)
				{
					_navHelper?.Cancel();
					BossNavigationResolved = true;
					Service.Log.Info("[FloorPhase] Boss combat started -> canceling boss navigation");
				}
				Status = "Boss floor - combat assist active";
				return;
			}
			IBattleChara battleChara = CombatTargetingHelpers.PickNearestHostile(60f, out var _);
			if (battleChara == null)
			{
				Status = "Boss floor - waiting for boss target";
				return;
			}
			if (BossNavigationResolved)
			{
				IBattleChara battleChara2 = Service.TargetManager.Target as IBattleChara;
				if (battleChara2 != null && battleChara2.GameObjectId == battleChara.GameObjectId && !battleChara2.IsDead && IsWithinBossEngageRadius(localPlayer.Position, battleChara.Position))
				{
					Status = "Boss floor - waiting for boss combat";
					return;
				}
				BossNavigationResolved = false;
				_recordReplayEvent("boss-navigation-reset", new
				{
					floor = dd->Floor,
					reason = "combat-ended-or-target-lost",
					bossId = battleChara.GameObjectId,
					currentTargetId = (battleChara2?.GameObjectId ?? 0)
				});
			}
			if (IsWithinBossEngageRadius(localPlayer.Position, battleChara.Position))
			{
				_navHelper?.Cancel();
				BossNavigationResolved = true;
				Status = "Boss floor - at boss";
				Service.Log.Info("[FloorPhase] Boss navigation complete -> in engage range");
				return;
			}
			switch (_navHelper.Navigate(battleChara.Position, localPlayer.Position, 3f, 5.0))
			{
			case NavigationState.Moving:
				Status = "Boss floor - navigating to boss";
				break;
			case NavigationState.Arrived:
				BossNavigationResolved = true;
				Status = "Boss floor - at boss";
				Service.Log.Info("[FloorPhase] Boss navigation complete -> arrived");
				break;
			case NavigationState.StuckRepathing:
				Status = $"Boss floor - repathing to boss ({_navHelper.StuckRetryCount}/3)";
				break;
			case NavigationState.StuckGiveUp:
				BossNavigationResolved = true;
				Status = "Boss floor - boss navigation failed";
				Service.Log.Warning("[FloorPhase] Boss navigation gave up");
				break;
			case NavigationState.Failed:
				BossNavigationResolved = true;
				Status = "Boss floor - boss navigation unavailable";
				Service.Log.Warning("[FloorPhase] Boss navigation failed to start");
				break;
			}
		}
	}

	private static bool IsWithinBossEngageRadius(Vector3 playerPosition, Vector3 bossPosition)
	{
		float num = playerPosition.X - bossPosition.X;
		float num2 = playerPosition.Z - bossPosition.Z;
		return num * num + num2 * num2 <= 9f;
	}

	private bool CombatBuffUsable(uint slot, bool overcapRelief = false)
	{
		if (_items.IsPomanderAvailableForFloorUse(slot))
		{
			return ItemPolicy.AllowsCombatBuff(_pomanderManager.GetCount(slot), _ctx?.Duty.IsBossFloor ?? false, overcapRelief);
		}
		return false;
	}

	private static float LocalStatusRemaining(uint statusId, bool zeroMeansPermanent = false)
	{
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer != null)
		{
			foreach (IStatus status in localPlayer.StatusList)
			{
				if (status.StatusId == statusId)
				{
					return (zeroMeansPermanent && status.RemainingTime == 0f) ? float.PositiveInfinity : Math.Abs(status.RemainingTime);
				}
			}
		}
		return 0f;
	}

	internal unsafe bool TryMaintainBossBuffs(InstanceContentDeepDungeon* dd)
	{
		if (dd == null || !EurekaOrthosPolicy.AllowsAutomaticBossBuffs(dd->DeepDungeonId))
		{
			return false;
		}
		IBossMovementStrategy? movementStrategy = _movementStrategy;
		if (movementStrategy != null && movementStrategy.SuppressCombatItems && Service.Condition[ConditionFlag.InCombat])
		{
            // Only a magicite may interrupt orbit. Never stop moving for buffs.
            return dd->DeepDungeonId == 2 && (_items.TrySmartBossStone(dd,true) || _items.TryConfigured(dd, stonesOnly: true));
		}
		if (!_items.CanAttemptPomanderUse())
		{
			return false;
		}
		if (_items.TryConfigured(dd)) return true;
        if (_items.Smart && _ctx.FarmingPlan?.Mode == FarmingMode.DeepProgression)
        {
            if (_items.TrySmartBossStone(dd,Service.Condition[ConditionFlag.InCombat])) return true;
            if (_items.WaitingForOdin(dd)) return false;
            if (_items.TrySmartPom(dd,14,"boss raising")) return true;
            if (dd->DeepDungeonId==4 && dd->Floor==99 &&
                ItemPolicy.AllowsBossSerenity(_items.GetStoneCountAvailableForFloorUse(3),true,
                    LocalStatusRemaining(4584u,true),_ctx.Knowledge.Floor?.WasStoneUseConfirmed(3u) ?? false) &&
                _items.TryDispatchFloorStone(3,dd,"final boss barkbalm",FloorItemUsePurpose.BossSerenity)) return true;
        }
		if (CombatBuffUsable(3u) && FarmingItemPolicy.NeedsBossRefresh(LocalStatusRemaining(1100u)) && _items.TryUsePomander(3u, dd, "boss steel refresh"))
		{
			return true;
		}
		if (CombatBuffUsable(2u) && FarmingItemPolicy.NeedsBossRefresh(LocalStatusRemaining(687u)) && _items.TryUsePomander(2u, dd, "boss strength refresh"))
		{
			return true;
		}
		if (EurekaOrthosPolicy.IsEurekaOrthos(dd->DeepDungeonId) && TryMaintainEurekaOrthosDemiclone(dd))
		{
			return true;
		}
		if (dd->DeepDungeonId == 4 && CombatBuffUsable(11u) && FarmingItemPolicy.NeedsBossRefresh(LocalStatusRemaining(4718u)) && _items.TryUsePomander(11u, dd, "boss haste refresh"))
		{
			return true;
		}
		if (dd->DeepDungeonId == 4 && ItemPolicy.AllowsBossSerenity(_items.GetStoneCountAvailableForFloorUse(3), _ctx.Duty.IsBossFloor, LocalStatusRemaining(4584u, zeroMeansPermanent: true), _ctx.Knowledge.Floor?.WasStoneUseConfirmed(3u) ?? false))
		{
			return _items.TryDispatchFloorStone(3, dd, "boss serenity incense", FloorItemUsePurpose.BossSerenity);
		}
		return false;
	}

	private void LogOrthosDemicloneState(byte floor, byte selected, string state)
	{
		string key = floor + "|" + selected + "|" + state;
		if (string.Equals(_lastOrthosDemicloneLog, key, StringComparison.Ordinal))
		{
			return;
		}
		_lastOrthosDemicloneLog = key;
		Service.Log.Info($"[EO] demiclone floor={floor} selectedType={selected} state={state}");
	}

	private unsafe bool TryMaintainEurekaOrthosDemiclone(InstanceContentDeepDungeon* dd)
	{
		if (!EurekaOrthosPolicy.IsEurekaOrthos(dd->DeepDungeonId) || !_ctx.Duty.IsBossFloor)
		{
			return false;
		}
		FloorKnowledge? floor = _ctx.Knowledge.Floor;
		bool anyConfirmed = floor != null && (floor.WasStoneUseConfirmed((uint)EurekaOrthosPolicy.DemicloneUno) || floor.WasStoneUseConfirmed((uint)EurekaOrthosPolicy.DemicloneDoga) || floor.WasStoneUseConfirmed((uint)EurekaOrthosPolicy.DemicloneOnion));
		bool hasPending = _items.Session.Pending != null;
		bool anyDemicloneBlocked = _items.IsStoneBlockedForFloor(EurekaOrthosPolicy.DemicloneUno) || _items.IsStoneBlockedForFloor(EurekaOrthosPolicy.DemicloneDoga) || _items.IsStoneBlockedForFloor(EurekaOrthosPolicy.DemicloneOnion);
		bool friendly = FloorItemExecutor.IsFriendlyDemiclonePresent();
		bool forbiddenStatus = LocalStatusRemaining(3489u, zeroMeansPermanent: true) > 0f;
		byte selected = forbiddenStatus || friendly || hasPending ? (byte)0 :
            _items.Smart && _items.Policy.Climb ? _items.SmartCompanion(dd,true) :
            anyDemicloneBlocked ? (byte)0 : EurekaOrthosPolicy.SelectBossDemiclone(dd->DeepDungeonId, dd->Magicite, dd->DeepDungeonBanId, anyConfirmed, hasPending, friendly, _items.IsStoneUnavailable);
		if (selected == 0)
		{
			string reason = forbiddenStatus ? "skip-forbidden-status" : (anyDemicloneBlocked ? "skip-blocked" : (dd->DeepDungeonBanId == 6 ? "skip-ban6" : (anyConfirmed ? "skip-confirmed" : (hasPending ? "skip-pending" : (friendly ? "skip-friendly" : "skip-no-stock")))));
			LogOrthosDemicloneState(dd->Floor, 0, reason);
			return false;
		}
		if (_items.TryDispatchFloorStone(selected, dd, "boss demiclone summon", FloorItemUsePurpose.BossDemiclone))
		{
			LogOrthosDemicloneState(dd->Floor, selected, "dispatched");
			return true;
		}
		LogOrthosDemicloneState(dd->Floor, selected, "dispatch-rejected");
		return false;
	}
}
