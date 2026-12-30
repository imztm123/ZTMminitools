using System;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using DeepDungeon.Fsd.Dalamud.Actions;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

internal sealed class GenericRecoveryPotionHelper : IRecoveryProbe
{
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

	public bool Update(in DeepDungeonStateSnapshot state)
	{
		bool started = false;
		return Update(in state, ref started);
	}

	public unsafe bool Update(in DeepDungeonStateSnapshot state, ref bool useStarted)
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
		uint itemId = GenericRecoveryPotionCatalog.NormalizeGenericRecoveryPotionItemId(_configuration.GenericRecoveryPotionItemId);
		bool hasHq = DeepDungeonLootTracker.TryGetItemCount(itemId, isHq: true, out int hqCount, out string hqError) && hqCount > 0;
		bool hasNq = DeepDungeonLootTracker.TryGetItemCount(itemId, isHq: false, out int nqCount, out string nqError) && nqCount > 0;
		bool hqReady = hasHq && FsdItemExecutor.IsItemReady(itemId, isHq: true);
		bool nqReady = hasNq && FsdItemExecutor.IsItemReady(itemId, isHq: false);
		if (hqReady || nqReady)
		{
			bool useHq = hqReady;
			_nextAttemptAtUtc = utcNow.AddSeconds(2.0);
			useStarted = true;
			bool used = FsdItemExecutor.UseItem(itemId, useHq);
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
				hqStatus = actionManager->GetActionStatus(ActionType.Item, itemId + 1000000u, 3758096384uL, checkRecastActive: true, checkCastingActive: true, null);
				nqStatus = actionManager->GetActionStatus(ActionType.Item, itemId, 3758096384uL, checkRecastActive: true, checkCastingActive: true, null);
			}
			Service.Log.Debug($"[GenericRecoveryPotion] itemId={itemId} hq={hasHq} hqCount={hqCount} hqReady={hqReady} hqStatus={hqStatus} hqError={hqError} nq={hasNq} nqCount={nqCount} nqReady={nqReady} nqStatus={nqStatus} nqError={nqError}");
		}
		return false;
	}

	internal static bool IsBlockedState()
	{
		return Service.Condition[ConditionFlag.BetweenAreas] || Service.Condition[ConditionFlag.BetweenAreas51] || Service.Condition[ConditionFlag.OccupiedInEvent] || Service.Condition[ConditionFlag.OccupiedInQuestEvent] || Service.Condition[ConditionFlag.OccupiedInCutSceneEvent] || Service.Condition[ConditionFlag.WatchingCutscene78] || Service.Condition[ConditionFlag.Casting] || Service.Condition[ConditionFlag.Unconscious] || Service.Condition[ConditionFlag.Mounted];
	}
}
