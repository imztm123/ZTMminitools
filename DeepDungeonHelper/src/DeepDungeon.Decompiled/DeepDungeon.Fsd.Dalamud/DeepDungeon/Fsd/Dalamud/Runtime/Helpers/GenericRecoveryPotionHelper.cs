using System;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using DeepDungeon.Fsd.Dalamud.Actions;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

internal sealed class GenericRecoveryPotionHelper
{
	private const uint GenericRecoveryPotionItemId = 47701u;

	private readonly FsdSettings _configuration;

	private DateTime _nextAttemptAtUtc = DateTime.MinValue;

	private DateTime _nextUnavailableLogAtUtc = DateTime.MinValue;

	public GenericRecoveryPotionHelper(FsdSettings configuration)
	{
		_configuration = configuration;
	}

	public void DeferAttempt(DateTime untilUtc)
	{
		if (untilUtc > _nextAttemptAtUtc)
		{
			_nextAttemptAtUtc = untilUtc;
		}
	}

	public unsafe bool Update(in DeepDungeonStateSnapshot state)
	{
		if (!_configuration.AutoUseGenericRecoveryPotion || MechanicExecutionState.ActionsBlocked)
		{
			return false;
		}
		if (!state.IsValid || !state.IsInDuty || state.IsTransitioning || !DeepDungeonHelper.IsInDeepDungeon())
		{
			return false;
		}
		if (IsBlockedState())
		{
			return false;
		}
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null || localPlayer.IsDead || localPlayer.MaxHp == 0)
		{
			return false;
		}
		DateTime utcNow = DateTime.UtcNow;
		if (utcNow < _nextAttemptAtUtc)
		{
			return false;
		}
		float hpPercent = (float)localPlayer.CurrentHp / (float)localPlayer.MaxHp * 100f;
		if (hpPercent >= (float)_configuration.GenericRecoveryPotionHpThresholdPercent)
		{
			return false;
		}
		bool hasHq = DeepDungeonLootTracker.TryGetItemCount(GenericRecoveryPotionItemId, isHq: true, out int hqCount, out string hqError) && hqCount > 0;
		bool hasNq = DeepDungeonLootTracker.TryGetItemCount(GenericRecoveryPotionItemId, isHq: false, out int nqCount, out string nqError) && nqCount > 0;
		bool hqReady = hasHq && FsdItemExecutor.IsItemReady(GenericRecoveryPotionItemId, isHq: true);
		bool nqReady = hasNq && FsdItemExecutor.IsItemReady(GenericRecoveryPotionItemId, isHq: false);
		if (hqReady || nqReady)
		{
			bool useHq = hqReady;
			_nextAttemptAtUtc = utcNow.AddSeconds(2.0);
			bool used = FsdItemExecutor.UseItem(GenericRecoveryPotionItemId, useHq);
			if (!used)
			{
				_nextAttemptAtUtc = utcNow.AddSeconds(1.0);
			}
			return used;
		}
		_nextAttemptAtUtc = utcNow.AddMilliseconds(500.0);
		if (utcNow >= _nextUnavailableLogAtUtc)
		{
			_nextUnavailableLogAtUtc = utcNow.AddSeconds(5.0);
			ActionManager* actionManager = ActionManager.Instance();
			uint? hqStatus = null;
			uint? nqStatus = null;
			if (actionManager != null)
			{
				hqStatus = actionManager->GetActionStatus(ActionType.Item, GenericRecoveryPotionItemId + 1000000u, 3758096384uL, checkRecastActive: true, checkCastingActive: true, null);
				nqStatus = actionManager->GetActionStatus(ActionType.Item, GenericRecoveryPotionItemId, 3758096384uL, checkRecastActive: true, checkCastingActive: true, null);
			}
			Service.Log.Debug($"[GenericRecoveryPotion] hq={hasHq} hqCount={hqCount} hqReady={hqReady} hqStatus={hqStatus} hqError={hqError} nq={hasNq} nqCount={nqCount} nqReady={nqReady} nqStatus={nqStatus} nqError={nqError}");
		}
		return false;
	}

	private static bool IsBlockedState()
	{
		return Service.Condition[ConditionFlag.BetweenAreas] || Service.Condition[ConditionFlag.BetweenAreas51] || Service.Condition[ConditionFlag.OccupiedInEvent] || Service.Condition[ConditionFlag.OccupiedInQuestEvent] || Service.Condition[ConditionFlag.OccupiedInCutSceneEvent] || Service.Condition[ConditionFlag.WatchingCutscene78] || Service.Condition[ConditionFlag.Casting] || Service.Condition[ConditionFlag.Unconscious] || Service.Condition[ConditionFlag.Mounted];
	}
}
