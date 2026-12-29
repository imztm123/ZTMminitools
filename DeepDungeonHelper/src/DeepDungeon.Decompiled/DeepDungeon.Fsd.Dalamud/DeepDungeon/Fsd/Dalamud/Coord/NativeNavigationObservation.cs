using System;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using DeepDungeon.Fsd.Dalamud.Utilities;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

public sealed class NativeNavigationObservation
{
	internal float? BaseSpeed { get; private set; }
	private readonly NavigationMotionObserver _motion = new NavigationMotionObserver();

	public unsafe NavigationObservation Capture(Vector3 position, DateTime now, bool movementLocked = false, bool pendingKnockback = false)
	{
		Vector2 vector = Vector2.Zero;
		bool flag = false;
		float num = 0f;
		bool flag2;
		BaseSpeed = null;
		if (DirectMovementController.TryReadNativeMotion(out var motion))
		{
			if (float.IsFinite(motion.BaseSpeed) && motion.BaseSpeed > 0) BaseSpeed = motion.BaseSpeed;
			Vector2 value = new Vector2(motion.Direction.X, motion.Direction.Z);
			if (value.LengthSquared() > 1E-06f)
			{
				vector = Vector2.Normalize(value) * motion.Speed;
			}
			flag = motion.HasInput;
			num = motion.TargetSpeed;
			flag2 = !motion.Jumping && Math.Abs(motion.VerticalSpeed) < 0.01f;
		}
		else
		{
			flag2 = false;
		}
		bool? observedInputAllowed = DirectMovementController.ObservedInputAllowed;
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		NativeDisplacementObservation? displacement = ((localPlayer != null) ? NativeDisplacementReader.Capture((Character*)localPlayer.Address, now) : ((NativeDisplacementObservation?)null));
		NavigationMotionObserver motion2 = _motion;
		Vector2 position2 = new Vector2(position.X, position.Z);
		Vector2 nativeVelocity = vector;
		bool hasInput = flag;
		float targetSpeed = num;
		bool canCorrect = flag2 && observedInputAllowed == true && !displacement.HasValue;
		bool pendingKnockback2 = pendingKnockback;
		bool movementLocked2 = movementLocked || observedInputAllowed == false;
		return motion2.Observe(position2, nativeVelocity, hasInput, targetSpeed, now, canCorrect, pendingKnockback2, movementLocked2) with
		{
			Displacement = displacement,
			ForcedMovement = displacement.HasValue
		};
	}

	public void CorrectPosition(Vector2 position)
	{
		_motion.CorrectPosition(position);
	}

	public void Reset()
	{
		_motion.Reset();
	}
}
