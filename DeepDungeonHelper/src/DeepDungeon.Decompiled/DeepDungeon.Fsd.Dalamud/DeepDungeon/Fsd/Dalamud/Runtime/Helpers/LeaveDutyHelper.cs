using System;
using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

public static class LeaveDutyHelper
{
	public unsafe static bool TryRequestLeaveDuty()
	{
		try
		{
			AgentInterface* agentByInternalId = AgentModule.Instance()->GetAgentByInternalId(AgentId.ContentsFinderMenu);
			if (agentByInternalId == null)
			{
				return false;
			}
			AtkValue* ptr = (AtkValue*)Marshal.AllocHGlobal(sizeof(AtkValue));
			AtkValue* ptr2 = CreateSingleIntParam(0);
			if (ptr2 == null)
			{
				Marshal.FreeHGlobal(new IntPtr(ptr));
				return false;
			}
			try
			{
				agentByInternalId->ReceiveEvent(ptr, ptr2, 1u, 0uL);
				return true;
			}
			finally
			{
				Marshal.FreeHGlobal(new IntPtr(ptr2));
				Marshal.FreeHGlobal(new IntPtr(ptr));
			}
		}
		catch
		{
			return false;
		}
	}

	private unsafe static AtkValue* CreateSingleIntParam(int value)
	{
		try
		{
			AtkValue* ptr = (AtkValue*)Marshal.AllocHGlobal(sizeof(AtkValue));
			if (ptr == null)
			{
				return null;
			}
			ptr->Type = AtkValueType.Int;
			ptr->Int = value;
			return ptr;
		}
		catch
		{
			return null;
		}
	}
}
