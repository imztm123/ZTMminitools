// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections.Generic;
using System.Threading;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Combat;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Runtime;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

public sealed class RunContext : IDisposable
{
	internal readonly Entry.GripExchangeController Grips = new();
	internal Coord.HohLanternSession LanternSession;

    internal readonly Entry.EntranceTravel Entrance = new();
    internal readonly Entry.NpcViewTarget EntryView = new();

	public readonly FsdSettings Configuration;

	public readonly IEncounterSource Encounters;

	public readonly CancellationTokenSource CancellationSource;

	public readonly DutyState Duty;

	internal readonly Func<IBattleChara, bool> CanSelectNewCombatTarget;

	public readonly DeepDungeonUi Ui;

	public readonly SaveSlotManager SaveSlots;

	public readonly INavigator Navigator;

	public readonly IRunOptionsProvider RunOptions;

	internal readonly DetailedMapRunSnapshot DetailedMap;

	internal readonly CombatAssistPolicy CombatAssist;

	internal readonly FsdChestInteraction ChestInteraction;

	internal ExpeditionMetrics? Metrics;

    internal ItemDecision[] RecentItemDecisions = Array.Empty<ItemDecision>();
	internal FarmingPlan? FarmingPlan;

	internal Action<string, object>? RecordDiagnostic;

	internal readonly Action? BeginTemporaryZeroOffset;

	internal readonly Action? EndTemporaryZeroOffset;

	private ulong _preparedCombatTarget;
	internal ulong PreparedCombatTarget => _preparedCombatTarget;

	private bool _rotationWasInCombat;

	internal bool HarvestComplete;

	internal bool TerminalRewardsRequired;

	internal bool TerminalRoomObserved;
	internal bool TerminalRewardVerified;
    internal SummitReceipt PendingSummit;
    internal bool? SummitLoopRequested;
    internal bool StayAtSummit => SummitReceipt.StayAfterReward(FarmingPlan,Duty.DungeonId,SummitLoopRequested);

    // This narrower permission is only for the normal duty exit. Keep BlockRewardExit
    // and TerminalRewardsRequired set until outside inventory verification succeeds.
    internal bool CanExitForSettlement => PendingSummit is { Registered:true } receipt &&
        TerminalRoomObserved && TerminalRewardsRequired && !TerminalRewardVerified &&
        DutyCompletionObserved && !DutyFailureObserved && !AttemptAborted && !StatusIsError &&
        !TerminalReviewRequested && !TerminalStayRequested && EntryReadyForDuty &&
        Duty.IsInDuty && !Duty.IsTransitioning && !Duty.StateReadFailed &&
        FarmingPlan is { } plan && plan.DungeonId==receipt.Dungeon &&
        !StayAtSummit &&
        receipt.Matches(Duty.DungeonId,Duty.Floor,receipt.Target,Entry.CreatedSaveProof.Current());
	internal bool BlockRewardExit => TerminalRewardReceipt.BlockExit(TerminalRewardVerified, TerminalRoomObserved,
		Duty.DungeonId, Duty.Floor, TerminalRewardsRequired, DutyCompletionObserved, DutyFailureObserved);

	internal bool TerminalReviewRequested;

	internal bool TerminalStayRequested;

	internal bool AttemptAborted;

	internal string AttemptAbortReason = string.Empty;

	internal int HoardDiscoveries;

	internal string PreparedSaveDescription = string.Empty;

	public string StatusLine = string.Empty;

	public bool StatusIsError;

	internal bool EntryReadyForDuty = true;
	internal DutyActivity? Activity;

	private readonly object _suppressedCombatTargetsLock = new object();

	private readonly Dictionary<ulong, DateTime> _suppressedCombatTargets = new Dictionary<ulong, DateTime>();

	internal RunKnowledge Knowledge { get; } = new RunKnowledge();

	private ulong? _clearingTargetId;
    private int _hoardBlockerFloor;
    internal ulong? ClearingTargetId
    {
        get => _clearingTargetId;
        set { _clearingTargetId = value; _hoardBlockerFloor = 0; }
    }

    private bool MayRecoverBanded => FarmingPlan is { TeamMember: false, Mode: not FarmingMode.HoardDiscovery }
        && (FarmingPlan.Mode == FarmingMode.Hoard || Knowledge.Floor?.HasPendingHoardChest == true);

    internal bool HasHoardBlocker => _hoardBlockerFloor > 0 && _hoardBlockerFloor == Duty.Floor &&
        ClearingTargetId.HasValue && MayRecoverBanded &&
        !Duty.IsBossFloor && !Duty.IsTransitioning && Knowledge.Floor?.HoardAcquired != true;

    internal bool CanClearHoardBlocker(IBattleChara target) =>
        MayRecoverBanded && !Duty.IsBossFloor &&
        !Duty.IsTransitioning && !Revival.Active && Knowledge.Floor?.HoardAcquired != true &&
        target.GameObjectId != 0 && target.SubKind == 5 && !target.IsDead && target.IsTargetable &&
        target.CurrentHp > 0 && !CombatTargetingHelpers.IsFighting(target) &&
        !IsCombatTargetSuppressed(target.GameObjectId) && !CoolingNewPull(target) && !IsPullExcluded(target) &&
        PriorityAggroTargeting.PullRisk(this, target.NameId) == AggroThreat.Normal;

    // Only a winning chest attack claim grants permission. The normal frame
    // reset or any other assignment of ClearingTargetId revokes it.
    internal bool ArmHoardBlocker(IBattleChara target)
    {
        if (!CanClearHoardBlocker(target)) return false;
        ClearingTargetId = target.GameObjectId;
        _hoardBlockerFloor = Duty.Floor;
        return true;
    }

	internal long CombatPreparationSequence { get; private set; }

	public bool DutyCompletionObserved { get; private set; }

	internal long DutyCompletionSequence { get; private set; }

	public bool DutyFailureObserved { get; private set; }

	public CancellationToken Token => CancellationSource.Token;

	internal void PrepareCombat(ulong targetId, bool retry = false)
	{
		if (!DutyCompletionObserved && targetId != 0L && (retry || targetId != _preparedCombatTarget))
		{
			_preparedCombatTarget = targetId;
			CombatPreparationSequence++;
		}
	}

	internal void ObserveCombatState(bool inCombat)
	{
		if (_rotationWasInCombat && !inCombat)
		{
			_preparedCombatTarget = 0uL;
		}
		_rotationWasInCombat = inCombat;
	}

	internal RunContext(IEncounterSource encounterSource, FsdSettings configuration, DutyState dutyState, DetailedMapRunSnapshot detailedMap, Action? beginTemporaryZeroOffset = null, Action? endTemporaryZeroOffset = null)
	{
		Encounters = encounterSource ?? throw new ArgumentNullException("encounterSource");
		Configuration = configuration;
		DetailedMap = detailedMap ?? throw new ArgumentNullException("detailedMap");
		BeginTemporaryZeroOffset = beginTemporaryZeroOffset;
		EndTemporaryZeroOffset = endTemporaryZeroOffset;
		CancellationSource = new CancellationTokenSource();
		Duty = dutyState;
#if DDH_TW
		// The run recorder only starts once the duty floor runtime exists.
		// Keep pre-entry entrance/fallback diagnostics in the exportable TW journal.
		RecordDiagnostic = (type, data) => DeepDungeon.Fsd.Dalamud.TwTrace.Emit(type, data);
#endif
		CanSelectNewCombatTarget = IsNewCombatTargetAllowed;
		Ui = new DeepDungeonUi();
		SaveSlots = new SaveSlotManager();
		Navigator = new NavigatorVNavAdapter();
		CombatAssist = new CombatAssistPolicy();
		RunOptions defaults = new RunOptions
		{
			OpenGold = configuration.NecromancerAutoOpenGoldChest,
			OpenSilver = configuration.NecromancerAutoOpenSilverChest,
			OpenBronze = configuration.NecromancerAutoOpenBronzeChest,
			BandedEnabled = configuration.NecromancerAutoBandedFarmEnabled,
			LeaveMode = LeaveModeUiMapping.FromUiIndex(configuration.NecromancerAutoLeaveMode),
			LeaveAfterMinutes = Math.Max(0, configuration.NecromancerAutoLeaveAfterMinutes)
		};
		RunOptions = new RunOptionsProvider(defaults);
		ChestInteraction = new FsdChestInteraction(configuration, RunOptions)
        {
            CollectRevealed = options => FloorWorkPolicyBuilder.Build(FarmingPlan, options)
                .WithIntuition(FarmingPlan,Configuration.SearchHoardWithIntuitionOnly,Knowledge.Floor).CollectRevealed
        };
	}

	internal bool TeamTreasureLeader => FarmingPlan is { IsTeam: true, TeamMember: false, Mode: FarmingMode.Hoard };

	// While searching, the leader may shoot nearby enemies but must not leave the hoard route.
    internal bool ProtectHoardRoute => TeamTreasureLeader && Knowledge.Floor?.HoardAcquired != true;

    internal bool IsPullExcluded(IBattleChara target)
	{
		var name = target.Name?.TextValue;
		bool builtIn = !MobPullPolicy.CanInitiate(FarmingPlan?.Mode, Duty.DungeonId, Duty.Floor, target.NameId, name)
            || (target.NameId == 12223 && Duty.DungeonId == 3 &&
                MobPullPolicy.AvoidUnhealableDrone(Duty.DungeonId, Duty.Floor, target.NameId,
                    FloorExplorationController.HasLocalPlayerStatus(1094u)));
		return Duty.IsBossFloor || Configuration == null ? builtIn :
			Configuration.Strategies.Excluded(name, target.NameId, builtIn);
	}

	internal readonly PartyReturn Rescue = new();
    internal readonly ManualIntervention Manual = new();
    internal void ForgetPreparation()
    {
        _preparedCombatTarget=0;
        _rotationWasInCombat=false;
        ClearingTargetId=null;
        LastResortTargetId=0;
    }
    internal readonly PartyBossWait PartyBoss=new();
    internal readonly RevivalWindow Revival = new();
    internal bool PartyRecovery => Revival.InParty && Revival.Applies(Duty.DungeonId,Duty.Floor);
    internal readonly PullFailureHistory FailedPulls=new();
    internal readonly PullResetGuard PullResets = new();
    internal bool CoolingNewPull(IBattleChara actor)
    {
        if (Duty.IsBossFloor) return false;
        bool recovering=Revival.Applies(Duty.DungeonId,Duty.Floor);
        if(!recovering && !FailedPulls.Any && !PullResets.Cooling(actor.GameObjectId,DateTime.UtcNow)) return false;
        ulong id=actor.GameObjectId;
        var now=DateTime.UtcNow;
        if (recovering && !CombatTargetingHelpers.IsEngaged(actor)) return true;
        if (PullResets.Cooling(id,now) && !CombatTargetingHelpers.IsFighting(actor)) return true;
        if (!FailedPulls.Tracked(id) || !FailedPulls.Hold(id,actor.CurrentHp,CombatTargetingHelpers.IsEngaged(actor),
            Configuration.FlexibleDynamicOffsetEnabled,now)) return false;
        if (Service.LocalPlayer is { IsDead:false } pc &&
            FailedPulls.MayProbe(id,pc.Position,actor.Position,CombatPositionNavigation.CurrentYOffset,now) &&
            CombatPositionNavigation.CheckAttack(pc.Position,actor.Position,CombatAssist.GetEngageRange()).Allowed)
        {
            FailedPulls.ClearShot(id);
            RecordDiagnostic?.Invoke("pull-standing-restored",new { floor=Duty.Floor, targetId=id });
            return false;
        }
        return true;
    }

    internal ulong LastResortTargetId { get; set; }

	internal bool MayAttackClearingTarget(IBattleChara target, bool inCombat, bool passageOpen)
	{
		if (target.IsDead || target.CurrentHp == 0 || !target.IsTargetable || IsCombatTargetSuppressed(target.GameObjectId))
			return false;
		if (Duty.IsBossFloor) return IsNewCombatTargetAllowed(target);
		if (inCombat) return CombatTargetingHelpers.IsEngaged(target);
        if (CoolingNewPull(target)) return false;
        if (Rescue.Active)
            return Rescue.Mine && Rescue.Target!=0 && Rescue.Target==target.GameObjectId &&
                ClearingTargetId==Rescue.Target && !IsPullExcluded(target);
        if (HasHoardBlocker) return ClearingTargetId == target.GameObjectId && CanClearHoardBlocker(target);
        if (passageOpen) return CombatTargetingHelpers.IsEngaged(target);
		return IsNewCombatTargetAllowed(target) || (target.GameObjectId != 0 && target.GameObjectId == LastResortTargetId
			&& ClearingTargetId == target.GameObjectId && !ProtectHoardRoute &&
            MobPullPolicy.QuotaEligible(Duty.DungeonId,target.NameId));
	}

	internal bool IsNewCombatTargetAllowed(IBattleChara target)
	{
		if (CoolingNewPull(target)) return false;
        if ((ProtectHoardRoute && !Duty.IsBossFloor) || IsPullExcluded(target))
		{
			return CombatTargetingHelpers.IsEngaged(target);
		}
		return true;
	}

	public void Cancel()
	{
		try
		{
			CancellationSource.Cancel();
		}
		catch
		{
		}
	}

	public void ResetAttemptState()
	{
        EntryView.Clear();
        PullResets.Reset();
        FailedPulls.Reset();
        Revival.Reset();
        PartyBoss.Reset();
        Grips.BeginAttempt();
		Manual.Reset();
        PendingSummit = null;
        Rescue.Reset();
        SummitLoopRequested = null;
        TerminalRewardsRequired = TerminalRoomObserved = TerminalRewardVerified = false;
		TerminalReviewRequested = TerminalStayRequested = false;
        _preparedCombatTarget = 0;
		StatusIsError = false;
		StatusLine = string.Empty;
		DutyCompletionObserved = false;
		DutyCompletionSequence = 0L;
		DutyFailureObserved = false;
		ClearSuppressedCombatTargets();
	}

	public void Dispose()
	{
		Rescue.Reset();
        Knowledge.Reset();
		Cancel();
		try
		{
			Entrance.Dispose();
			Grips.Dispose();
			(Navigator as IDisposable)?.Dispose();
		}
		catch (Exception value)
		{
			try
			{
				Service.Log.Error($"[RunContext] Failed to dispose navigator: {value}");
			}
			catch
			{
			}
		}
		try
		{
			CancellationSource.Dispose();
		}
		catch (Exception value2)
		{
			try
			{
				Service.Log.Error($"[RunContext] Failed to dispose cancellation source: {value2}");
			}
			catch
			{
			}
		}
	}

	public void MarkDutyCompleted()
	{
		if (!DutyFailureObserved)
		{
			DutyCompletionObserved = true;
			DutyCompletionSequence++;
		}
	}

	internal bool TryHoldFailedAttempt(string reason)
	{
		FarmingPlan? farmingPlan = FarmingPlan;
		if ((object)farmingPlan == null || !farmingPlan.HoldOnFailure)
		{
			return false;
		}
		StatusLine = reason + "；探索已停止，保留副本与存档，等待现场观察。";
		StatusIsError = true;
		Navigator.CancelAll();
		Service.Log.Warning($"[Farming] Diagnostic attempt held: floor={Duty.Floor}, reason={reason}");
		return true;
	}

	public void MarkDutyFailed()
	{
		DutyFailureObserved = true;
		DutyCompletionObserved = false;
	}

	public void SuppressCombatTarget(ulong targetId, TimeSpan? ttl = null)
	{
		if (targetId == 0L)
		{
			return;
		}
		lock (_suppressedCombatTargetsLock)
		{
			PruneSuppressedCombatTargetsLocked();
			_suppressedCombatTargets[targetId] = DateTime.UtcNow + (ttl ?? TimeSpan.FromSeconds(20L));
		}
	}

	public bool IsCombatTargetSuppressed(ulong targetId)
	{
		if (targetId == 0L)
		{
			return false;
		}
		lock (_suppressedCombatTargetsLock)
		{
			PruneSuppressedCombatTargetsLocked();
			return _suppressedCombatTargets.ContainsKey(targetId);
		}
	}

	public void ClearSuppressedCombatTargets()
	{
		lock (_suppressedCombatTargetsLock)
		{
			_suppressedCombatTargets.Clear();
		}
	}

	private void PruneSuppressedCombatTargetsLocked()
	{
		if (_suppressedCombatTargets.Count == 0)
		{
			return;
		}
		DateTime utcNow = DateTime.UtcNow;
		Span<ulong> span = stackalloc ulong[Math.Min(_suppressedCombatTargets.Count, 32)];
		int num = 0;
		foreach (KeyValuePair<ulong, DateTime> suppressedCombatTarget in _suppressedCombatTargets)
		{
			if (!(suppressedCombatTarget.Value > utcNow))
			{
				if (num >= span.Length)
				{
					break;
				}
				span[num++] = suppressedCombatTarget.Key;
			}
		}
		for (int i = 0; i < num; i++)
		{
			_suppressedCombatTargets.Remove(span[i]);
		}
	}
}
