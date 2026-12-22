using System;
using Dalamud.Game.ClientState.Objects.SubKinds;
using DeepDungeon.Fsd.Dalamud.Utilities;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Encounter;

internal sealed class MechanicExecutionController(EncounterMechanicHost host) : IDisposable
{
	private readonly DirectMovementController _movement = new DirectMovementController("mechanic restriction");

	private readonly MechanicActionGate _actions = new MechanicActionGate(host);

	private DateTime _nextCancel;

	private ulong _restoreAutosTarget;

	internal bool CapturesActionCalls => _actions.CapturesActionCalls;

	public unsafe void Update(ExecutionRestrictions restrictions, DateTime now)
	{
		ExecutionRestrictions restrictions2 = MechanicExecutionState.Restrictions;
		MechanicExecutionState.Publish(restrictions);
		_actions.ActionsBlocked = MechanicExecutionState.ActionsBlocked;
		if (restrictions2 != restrictions)
		{
			Service.Log.Info($"[Encounter] execution restrictions: {restrictions2} -> {restrictions}");
		}
		bool flag = (restrictions & ExecutionRestrictions.Movement) != 0;
		if (_movement.SuppressInput != flag)
		{
			_movement.SuppressInput = flag;
		}
		ActionManager* ptr = ActionManager.Instance();
		UIState* ptr2 = UIState.Instance();
		if ((restrictions & ExecutionRestrictions.Actions) != 0)
		{
			if (ptr != null)
			{
				ptr->ActionQueued = false;
			}
			if (ptr2 != null && ptr2->WeaponState.AutoAttackState.Get())
			{
				if ((restrictions2 & ExecutionRestrictions.Actions) == 0)
				{
					_restoreAutosTarget = Service.TargetManager.Target?.GameObjectId ?? 0;
				}
				_actions.ActionsBlocked = false;
				try
				{
					ptr2->WeaponState.AutoAttackState.Set(newState: false);
				}
				finally
				{
					_actions.ActionsBlocked = true;
				}
			}
		}
		else if (_restoreAutosTarget != 0L)
		{
			if (ptr2 != null)
			{
				IPlayerCharacter localPlayer = Service.LocalPlayer;
				if (localPlayer != null && !localPlayer.IsDead && Service.TargetManager.Target?.GameObjectId == _restoreAutosTarget)
				{
					ptr2->WeaponState.AutoAttackState.Set(newState: true);
				}
			}
			_restoreAutosTarget = 0uL;
		}
		if ((restrictions & ExecutionRestrictions.CancelCast) != 0)
		{
			if (ptr2 != null)
			{
				IPlayerCharacter? localPlayer2 = Service.LocalPlayer;
				if (localPlayer2 != null && localPlayer2.IsCasting && now >= _nextCancel)
				{
					ptr2->Hotbar.CancelCast();
					_nextCancel = now.AddMilliseconds(250.0);
				}
			}
		}
		else
		{
			_nextCancel = default;
		}
	}

	public void Dispose()
	{
		MechanicExecutionState.Publish(ExecutionRestrictions.None);
		_actions.ActionsBlocked = false;
		_actions.Dispose();
		_movement.Dispose();
	}
}
