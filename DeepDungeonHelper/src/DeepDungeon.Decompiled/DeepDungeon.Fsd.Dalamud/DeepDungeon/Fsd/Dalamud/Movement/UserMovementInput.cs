using System;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace DeepDungeon.Fsd.Dalamud.Movement;

internal static class UserMovementInput
{
	internal unsafe static bool IsActive
	{
		get
		{
			UIInputData* ptr = UIInputData.Instance();
			if (ptr == null)
			{
				return false;
			}
			if (!ptr->IsInputIdDown(InputId.MOVE_FORE) && !ptr->IsInputIdDown(InputId.MOVE_BACK) && !ptr->IsInputIdDown(InputId.MOVE_LEFT) && !ptr->IsInputIdDown(InputId.MOVE_RIGHT) && !ptr->IsInputIdDown(InputId.MOVE_STRIFE_L) && !ptr->IsInputIdDown(InputId.MOVE_STRIFE_R) && Math.Abs(ptr->GamepadInputs.LeftStickX) <= 10)
			{
				return Math.Abs(ptr->GamepadInputs.LeftStickY) > 10;
			}
			return true;
		}
	}
}
