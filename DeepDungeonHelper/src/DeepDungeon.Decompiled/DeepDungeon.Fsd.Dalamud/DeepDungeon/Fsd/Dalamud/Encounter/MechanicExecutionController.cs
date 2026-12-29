using System;
using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Movement;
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

    internal readonly record struct FacingSample(float FirstBefore, float FrameBefore,
        float? LastRequested, float? FollowingFrame, int FaceCalls, int RotationCalls, bool MovementInputSeen);
    internal FacingSample? Facing { get; private set; }
    private bool _sampleNextFrame;
    private DateTime _nextNativeFace;
    private bool _fearRefresh;
    internal static bool RefreshFearFacing(uint? action,float? remaining,bool refreshed,bool manual) =>
        action==32896 && !refreshed && !manual && remaining is >0 and <=0.85f;

    internal static bool NeedsFacing(float observed, float desired) =>
        float.IsFinite(observed) && float.IsFinite(desired) &&
        MathF.Abs(MathF.IEEERemainder(observed-desired,MathF.Tau)) > 0.04f;

    internal static Vector3 FacingPoint(Vector3 player, float heading) =>
        player + new Vector3(MathF.Sin(heading),0,MathF.Cos(heading))*5f;

	internal bool CapturesActionCalls => _actions.CapturesActionCalls;

	public unsafe void Update(ExecutionRestrictions restrictions, DateTime now, float? gazeHeading = null)
	{
		ExecutionRestrictions restrictions2 = MechanicExecutionState.Restrictions;
        bool wasGazing = _actions.GazeActive;
        _actions.GazeActive = gazeHeading.HasValue;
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
		if ((restrictions & ExecutionRestrictions.Actions) != 0 || gazeHeading.HasValue)
		{
			if (ptr != null && ptr->ActionQueued &&
                MechanicActionGate.Blocked(_actions.ActionsBlocked, gazeHeading.HasValue, ptr->QueuedActionType))
			{
				ptr->ActionQueued = false;
			}
			if (ptr2 != null && ptr2->WeaponState.AutoAttackState.Get())
			{
				if (!wasGazing && (restrictions2 & ExecutionRestrictions.Actions) == 0)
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
					_actions.ActionsBlocked = MechanicExecutionState.ActionsBlocked;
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
		if ((restrictions & ExecutionRestrictions.CancelCast) != 0 || gazeHeading.HasValue)
		{
			if (ptr2 != null)
			{
				IPlayerCharacter? localPlayer2 = Service.LocalPlayer;
				if (localPlayer2 != null && localPlayer2.IsCasting && now >= _nextCancel &&
                    ((restrictions & ExecutionRestrictions.CancelCast) != 0 || (ActionType)localPlayer2.CastActionType == ActionType.Action))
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
        // The readback must precede any new write. Do not treat a same-frame
        // rotation read as confirmation or seize the movement controller.
        if (gazeHeading is float heading && Service.LocalPlayer is { IsDead:false } player &&
            player.Address != 0 && float.IsFinite(player.Rotation))
        {
            float before = player.Rotation;
            bool manual = UserMovementInput.IsActive;
            var sample = wasGazing && Facing.HasValue ? Facing.Value :
                new FacingSample(before,before,null,null,0,0,false);
            sample = sample with { FrameBefore=before, MovementInputSeen=sample.MovementInputSeen || manual };
            if (_sampleNextFrame && wasGazing) sample=sample with { FollowingFrame=before };
            _sampleNextFrame=false;
            var gaze=host.GazeTurn;
            bool refresh=host.FearReceiptUtc==null &&
                RefreshFearFacing(gaze?.Action,gaze?.Remaining,_fearRefresh,manual);
            if (!manual && (NeedsFacing(before,heading) || refresh))
            {
                if (gaze?.Action is 32915 or 32896 && ptr!=null && now>=_nextNativeFace)
                {
                    var aim=FacingPoint(player.Position,heading);
                    ptr->AutoFaceTargetPosition(&aim,0xE0000000uL);
                    _nextNativeFace=now.AddMilliseconds(100);
                    if (refresh) _fearRefresh=true;
                    sample=sample with { FaceCalls=sample.FaceCalls+1 };
                }
                // AutoFaceTargetPosition respects the game's auto-face setting.
                if (NeedsFacing(player.Rotation,heading))
                {
                    var character = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)player.Address;
                    character->SetRotation(heading);
                    sample=sample with { RotationCalls=sample.RotationCalls+1 };
                }
                sample=sample with { LastRequested=heading };
                _sampleNextFrame=true;
            }
            Facing=sample;
        }
        else
        {
            _sampleNextFrame=false;
            _nextNativeFace=default;
            _fearRefresh=false;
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
