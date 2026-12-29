using System;
using System.Numerics;
using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

public static class NativeDisplacementReader
{
	[StructLayout(LayoutKind.Explicit, Size = 100)]
	private struct MotionRecord
	{
		[FieldOffset(0)]
		public Vector3 Target;

		[FieldOffset(36)]
		public float Duration;

		[FieldOffset(44)]
		public int Mode;

		[FieldOffset(63)]
		public byte Active;

		[FieldOffset(84)]
		public float Distance;

		[FieldOffset(88)]
		public float Progress;

		[FieldOffset(96)]
		public byte Curve;
	}

	public unsafe static NativeDisplacementObservation? Capture(Character* character, DateTime now)
	{
		if (character == null)
		{
			return null;
		}
		FFXIVClientStructs.FFXIV.Client.Game.Control.MoveControl.MoveController* ptr = NativeMoveControlCompat.Get(character);
		if (ptr == null)
		{
			return null;
		}
		if (ptr->OwnerObject != character)
		{
			return null;
		}
		MotionRecord motionRecord = *(MotionRecord*)((byte*)ptr + 448);
		if (motionRecord.Active == 0 || motionRecord.Mode != 3 || motionRecord.Curve != 3 || !float.IsFinite(motionRecord.Duration) || motionRecord.Duration <= 0f || !float.IsFinite(motionRecord.Progress) || motionRecord.Progress < 0f || motionRecord.Progress >= 1f || !float.IsFinite(motionRecord.Distance) || motionRecord.Distance < 0f || !float.IsFinite(motionRecord.Target.X) || !float.IsFinite(motionRecord.Target.Z))
		{
			return null;
		}
		return NativeDisplacementObservation.FromNativeRecord(new Vector2(motionRecord.Target.X, motionRecord.Target.Z), now, motionRecord.Duration, motionRecord.Progress, motionRecord.Distance);
	}
}
