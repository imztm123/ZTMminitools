using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Actions;

public static class FsdItemExecutor
{
	public unsafe static bool IsItemReady(uint baseItemId, bool isHq = false)
	{
		uint num = ResolveItemId(baseItemId, isHq);
		ActionManager* ptr = ActionManager.Instance();
		if (num != 0 && ptr != null && ptr->GetActionStatus(ActionType.Item, num, 3758096384uL, checkRecastActive: true, checkCastingActive: true, null) == 0)
		{
			return ptr->IsActionOffCooldown(ActionType.Item, num);
		}
		return false;
	}

	public static bool UseItem(uint baseItemId, bool isHq = false)
	{
		uint num = ResolveItemId(baseItemId, isHq);
		if (num != 0)
		{
			return FsdActionExecutor.TryUseAction(ActionType.Item, num, 3758096384uL, requireReady: true);
		}
		return false;
	}

	public unsafe static bool UsePomander(InstanceContentDeepDungeon* director, uint slot)
	{
		if (director == null || MechanicExecutionState.ActionsBlocked)
		{
			return false;
		}
		director->UsePomander(slot);
		return true;
	}

	public unsafe static bool UseStone(InstanceContentDeepDungeon* director, uint slot)
	{
		if (director == null || MechanicExecutionState.ActionsBlocked)
		{
			return false;
		}
		director->UseStone(slot);
		return true;
	}

	private static uint ResolveItemId(uint baseItemId, bool isHq)
	{
		if (baseItemId != 0)
		{
			if (!isHq)
			{
				return baseItemId;
			}
			return baseItemId + 1000000;
		}
		return 0u;
	}
}
