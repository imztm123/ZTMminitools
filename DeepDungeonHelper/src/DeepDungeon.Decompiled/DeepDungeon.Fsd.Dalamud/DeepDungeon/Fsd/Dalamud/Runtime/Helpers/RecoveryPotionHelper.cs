using System;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Statuses;
using DeepDungeon.Fsd.Dalamud.Actions;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

internal sealed class RecoveryPotionHelper : IRecoveryProbe
{
	private readonly FsdSettings _configuration;

	private DateTime _nextAttemptAtUtc = DateTime.MinValue;

	private DateTime _nextUnavailableLogAtUtc = DateTime.MinValue;

	public RecoveryPotionHelper(FsdSettings configuration)
	{
		_configuration = configuration;
	}

	public bool Update(in DeepDungeonStateSnapshot state)
	{
		bool started = false;
		return Update(in state, ref started);
	}

	public unsafe bool Update(in DeepDungeonStateSnapshot state, ref bool useStarted)
	{
		if (!_configuration.AutoUseRecoveryPotion || MechanicExecutionState.ActionsBlocked)
		{
			return false;
		}
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null || localPlayer.IsDead || localPlayer.MaxHp == 0 || Service.Condition[ConditionFlag.Casting] || Service.Condition[ConditionFlag.BetweenAreas] || Service.Condition[ConditionFlag.BetweenAreas51])
		{
			return false;
		}
		DateTime utcNow = DateTime.UtcNow;
		if (utcNow < _nextAttemptAtUtc)
		{
			return false;
		}
		float num = (float)localPlayer.CurrentHp / (float)localPlayer.MaxHp * 100f;
		DeepDungeonStateSnapshot deepDungeonStateSnapshot = state;
		if ((!deepDungeonStateSnapshot.IsInDuty || deepDungeonStateSnapshot.DungeonId != 4 || deepDungeonStateSnapshot.Floor != 99 || !Service.Condition[ConditionFlag.InCombat] || !HasDarkEcho(localPlayer.StatusList)) && num >= (float)_configuration.RecoveryPotionHpThresholdPercent)
		{
			return false;
		}
		if (HasActiveRecoveryBuff(localPlayer.StatusList))
		{
			_nextAttemptAtUtc = utcNow.AddMilliseconds(500.0);
			return false;
		}
		if (!DeepDungeonHelper.TryGetRecoveryPotionForCurrentDungeon(out uint itemId, out string potionName))
		{
			return false;
		}
		if (!FsdItemExecutor.IsItemReady(itemId))
		{
			_nextAttemptAtUtc = utcNow.AddMilliseconds(500.0);
			if (utcNow >= _nextUnavailableLogAtUtc)
			{
				_nextUnavailableLogAtUtc = utcNow.AddSeconds(5.0);
				ActionManager* ptr = ActionManager.Instance();
				int? value = (DeepDungeonLootTracker.TryGetItemCount(itemId, out int count, out potionName) ? new int?(count) : ((int?)null));
				uint? value2 = ((ptr != null) ? new uint?(ptr->GetActionStatus(ActionType.Item, itemId, 3758096384uL, checkRecastActive: true, checkCastingActive: true, null)) : ((uint?)null));
				bool value3 = ptr != null && ptr->IsActionOffCooldown(ActionType.Item, itemId);
				Service.Log.Debug($"[RecoveryPotion] Potion {itemId} is not ready for use; stock={value}; status={value2}; nativeOffCooldown={value3}");
			}
			return false;
		}
		_nextAttemptAtUtc = utcNow.AddSeconds(3.0);
		useStarted = true;
		if (!FsdItemExecutor.UseItem(itemId))
		{
			_nextAttemptAtUtc = utcNow.AddSeconds(1.0);
			return false;
		}
		return true;
	}

	private static bool HasActiveRecoveryBuff(StatusList statuses)
	{
		foreach (IStatus status in statuses)
		{
			if (IsRecoveryBuffStatus(status.StatusId, status.RemainingTime))
			{
				return true;
			}
		}
		return false;
	}

	internal static bool IsRecoveryBuffStatus(uint statusId, float remainingTime)
	{
		return statusId == 648u && remainingTime >= 3f;
	}

	private static bool HasDarkEcho(StatusList statuses)
	{
		foreach (IStatus status in statuses)
		{
			if (status.StatusId == 4559)
			{
				return true;
			}
		}
		return false;
	}
}
