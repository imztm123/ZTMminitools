using System;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud;

internal static class GameInteraction
{
	public static bool InteractWith(IGameObject? obj, float maxDistance = 3f, bool force = false)
	{
		string failure;
		return InteractWith(obj, maxDistance, force, out failure);
	}

	public static bool InteractWith(IGameObject? obj, float maxDistance, bool force, out string failure)
	{
		bool dispatched;
		return InteractWith(obj, maxDistance, force, out failure, out dispatched);
	}

	public static bool InteractWith(IGameObject? obj, float maxDistance, bool force, out string failure, out bool dispatched)
	{
		GameInteractionTrace trace;
		return InteractWith(obj, maxDistance, force, out failure, out dispatched, out trace);
	}

	public static bool InteractWith(IGameObject? obj, float maxDistance, bool force, out string failure, out bool dispatched, out GameInteractionTrace trace)
	{
		dispatched = false;
		failure = "object-unavailable";
		trace = default;
		try
		{
			if (obj == null)
			{
				return false;
			}
			IPlayerCharacter localPlayer = Service.LocalPlayer;
			if (localPlayer == null)
			{
				failure = "player-unavailable";
				return false;
			}
			float num = obj.Position.X - localPlayer.Position.X;
			float num2 = obj.Position.Z - localPlayer.Position.Z;
			float num3 = MathF.Sqrt(num * num + num2 * num2);
			if (!force && num3 > maxDistance)
			{
				failure = "horizontal-range-rejected";
				return false;
			}
			return InteractWith(obj.GameObjectId, force, out failure, out dispatched, out trace);
		}
		catch (Exception ex)
		{
			Service.Log.Error($"[GameInteraction] InteractWith(IGameObject) error: {ex}");
			failure = "exception:" + ex.Message;
			return false;
		}
	}

	public static bool InteractWith(ulong gameObjectId, bool force = false)
	{
		string failure;
		bool dispatched;
		GameInteractionTrace trace;
		return InteractWith(gameObjectId, force, out failure, out dispatched, out trace);
	}

	private unsafe static bool InteractWith(ulong gameObjectId, bool force, out string failure, out bool dispatched, out GameInteractionTrace trace)
	{
		dispatched = false;
		failure = "player-unavailable";
		trace = default;
		try
		{
			if (MechanicExecutionState.ActionsBlocked)
			{
				failure = "mechanic-action-restriction";
				return false;
			}
			IPlayerCharacter localPlayer = Service.LocalPlayer;
			if (localPlayer == null)
			{
				return false;
			}
			GameObjectManager* ptr = GameObjectManager.Instance();
			if (ptr == null)
			{
				failure = "object-manager-unavailable";
				return false;
			}
			GameObject* objectByGameObjectId = ptr->Objects.GetObjectByGameObjectId(gameObjectId);
			if (objectByGameObjectId == null)
			{
				failure = "native-target-unavailable";
				return false;
			}
			trace = trace with
			{
				NativeKind = (byte)objectByGameObjectId->ObjectKind
			};
			GameObject* address = (GameObject*)localPlayer.Address;
			if (address == null)
			{
				failure = "native-player-unavailable";
				return false;
			}
			if (!force && objectByGameObjectId->ObjectKind != ObjectKind.Treasure)
			{
				bool flag = EventFramework.Instance()->CheckInteractRange(address, objectByGameObjectId, 1, logErrorsToUser: false);
				trace = trace with
				{
					RangeAllowed = flag
				};
				if (!flag)
				{
					failure = "native-interaction-range-rejected";
					return false;
				}
			}
			trace = trace with
			{
				NativeCallEntered = true
			};
			ulong num = TargetSystem.Instance()->InteractWithObject(objectByGameObjectId);
			trace = trace with
			{
				RawReturn = num
			};
			dispatched = true;
			failure = ((num == 0L) ? "native-interaction-returned-zero" : string.Empty);
			return num != 0;
		}
		catch (Exception ex)
		{
			Service.Log.Error($"[GameInteraction] InteractWith(id) error: {ex}");
			failure = "exception:" + ex.Message;
			return false;
		}
	}

	internal unsafe static string DescribePlayerInteractionState()
	{
		bool value = Service.Condition[ConditionFlag.InCombat];
		bool value2 = Service.Condition[ConditionFlag.Casting];
		bool value3 = Service.Condition[ConditionFlag.OccupiedInEvent];
		bool value4 = Service.LocalPlayer != null;
		ActionManager* ptr = ActionManager.Instance();
		return $"playerPresent={value4} inCombat={value} casting={value2} occupiedInEvent={value3} animationLock={((ptr != null) ? ptr->AnimationLock.ToString("0.###") : "unknown")} actionQueued={((ptr != null) ? ptr->ActionQueued.ToString() : "unknown")} queuedActionId={((ptr != null) ? ptr->QueuedActionId.ToString() : "unknown")} castActionId={((ptr != null) ? ptr->CastActionId.ToString() : "unknown")} castTimeElapsed={((ptr != null) ? ptr->CastTimeElapsed.ToString("0.###") : "unknown")} castTimeTotal={((ptr != null) ? ptr->CastTimeTotal.ToString("0.###") : "unknown")}";
	}
}
