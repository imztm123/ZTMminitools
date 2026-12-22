using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Actions;

public static class FsdActionExecutor
{
	public readonly record struct CastDiagnostic(bool Accepted, uint RequestedActionId, uint AdjustedActionId, uint? RawStatus, uint? AdjustedStatus, float? AnimationLock, string Result);

	public unsafe static CastDiagnostic CastWithDiagnostics(uint actionId, ulong target)
	{
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		ActionManager* ptr = ActionManager.Instance();
		bool flag = Service.Condition[ConditionFlag.BetweenAreas] || Service.Condition[ConditionFlag.BetweenAreas51];
		uint num = ((ptr != null && actionId != 0) ? ptr->GetAdjustedActionId(actionId) : 0u);
		uint? rawStatus = ((ptr != null && actionId != 0) ? new uint?(ptr->GetActionStatus(ActionType.Action, actionId, target, checkRecastActive: true, checkCastingActive: true, null)) : ((uint?)null));
		uint? adjustedStatus = ((ptr != null && num != 0) ? new uint?(ptr->GetActionStatus(ActionType.Action, num, target, checkRecastActive: true, checkCastingActive: true, null)) : ((uint?)null));
		float? num2 = ((ptr != null) ? new float?(ptr->AnimationLock) : ((float?)null));
		bool flag2 = Cast(actionId, target);
		string result;
		if (flag2)
		{
			result = "native-call-accepted";
		}
		else if (MechanicExecutionState.ActionsBlocked)
		{
			result = "mechanic-action-restriction";
		}
		else if (localPlayer == null || localPlayer.Address == 0)
		{
			result = "player-unavailable";
		}
		else if (localPlayer.IsDead)
		{
			result = "player-dead";
		}
		else if (actionId != 0)
		{
			if (flag)
			{
				result = "transition";
			}
			else if (ptr == null)
			{
				result = "action-manager-unavailable";
			}
			else
			{
				result = ((num2 > 0.05f) ? "animation-lock" : "native-call-rejected");
			}
		}
		else
		{
			result = "no-action";
		}
		return new CastDiagnostic(flag2, actionId, num, rawStatus, adjustedStatus, num2, result);
	}

	public static bool Cast(uint actionId, ulong target = 3758096384uL)
	{
		return TryUseAction(ActionType.Action, actionId, target, requireReady: false);
	}

	public unsafe static bool TryUseAction(ActionType actionType, uint actionId, ulong target, bool requireReady)
	{
		if (MechanicExecutionState.ActionsBlocked)
		{
			return false;
		}
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null || localPlayer.Address == 0 || localPlayer.IsDead || actionId == 0)
		{
			return false;
		}
		if (Service.Condition[ConditionFlag.BetweenAreas] || Service.Condition[ConditionFlag.BetweenAreas51])
		{
			return false;
		}
		ActionManager* ptr = ActionManager.Instance();
		if (ptr == null || ptr->AnimationLock > 0.05f)
		{
			return false;
		}
		if (requireReady && ptr->GetActionStatus(actionType, actionId, 3758096384uL, checkRecastActive: true, checkCastingActive: true, null) != 0)
		{
			return false;
		}
		if (actionType != ActionType.Item)
		{
			return ptr->UseAction(actionType, actionId, target, 0u, ActionManager.UseActionMode.None, 0u, null);
		}
		return ptr->UseAction(actionType, actionId, target, 65535u, ActionManager.UseActionMode.None, 0u, null);
	}
}
