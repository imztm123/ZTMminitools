using System;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Navigation;

internal sealed class FsdCameraController
{
	private DateTime _lastTick;

	private Vector3 _lastPosition;

	private float _yaw;

	private float _velocityH;

	private float _velocityV;

	internal bool NorthLocked { get; private set; }

	internal float? ObservedHeading { get; private set; }

	internal float? AppliedHeading { get; private set; }

	internal unsafe void Update(bool active, Vector3? chest, DateTime now, bool orbiting = false)
	{
		NorthLocked = false;
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		CameraManager* ptr = CameraManager.Instance();
		Camera* ptr2 = ((ptr == null) ? null : ptr->GetActiveCamera());
		ObservedHeading = ((ptr2 == null) ? ((float?)null) : new float?(ptr2->DirH));
		AppliedHeading = null;
		if (!active || localPlayer == null || ptr2 == null || ptr->ActiveCameraIndex != 0)
		{
			_lastTick = default;
			_velocityH = (_velocityV = 0f);
			return;
		}
		Vector3 position = localPlayer.Position;
		float dt = ((_lastTick == default(DateTime)) ? 0f : Math.Clamp((float)(now - _lastTick).TotalSeconds, 0f, 0.05f));
		Vector3 vector = ((_lastTick == default(DateTime)) ? Vector3.Zero : (position - _lastPosition));
		if (_lastTick == default(DateTime))
		{
			_yaw = ptr2->DirH;
		}
		_lastPosition = position;
		_lastTick = now;
		if (Camera.GetCameraInputSource() != CameraInputSource.None)
		{
			_yaw = ptr2->DirH;
			_velocityH = (_velocityV = 0f);
			return;
		}
		Vector3 vector2 = (chest.HasValue ? (chest.Value - position) : vector);
		if (orbiting)
		{
			NorthLocked = true;
			_yaw = 0f;
		}
		else if (vector2.X * vector2.X + vector2.Z * vector2.Z > 1E-06f)
		{
			_yaw = Normalize(MathF.Atan2(vector2.X, vector2.Z) + (float)Math.PI);
		}
		float target = ptr2->DirH + Normalize(_yaw - ptr2->DirH);
		ptr2->DirH = Normalize(Smooth(ptr2->DirH, target, ref _velocityH, dt));
		ptr2->DirV = Math.Clamp(Smooth(ptr2->DirV, -0.45f, ref _velocityV, dt), ptr2->DirVMin, ptr2->DirVMax);
		AppliedHeading = ptr2->DirH;
	}

	internal static float Normalize(float angle)
	{
		return MathF.IEEERemainder(angle, (float)Math.PI * 2f);
	}

	internal static float Smooth(float current, float target, ref float velocity, float dt)
	{
		if (dt <= 0f)
		{
			return current;
		}
		float num = 8f * dt;
		float num2 = 1f / (1f + num + 0.48f * num * num + 0.235f * num * num * num);
		float num3 = Math.Clamp(current - target, -(float)Math.PI / 2f, (float)Math.PI / 2f);
		float num4 = current - num3;
		float num5 = (velocity + 8f * num3) * dt;
		velocity = (velocity - 8f * num5) * num2;
		float num6 = num4 + (num3 + num5) * num2;
		if (target - current > 0f == num6 > target)
		{
			velocity = 0f;
			return target;
		}
		return num6;
	}
}
