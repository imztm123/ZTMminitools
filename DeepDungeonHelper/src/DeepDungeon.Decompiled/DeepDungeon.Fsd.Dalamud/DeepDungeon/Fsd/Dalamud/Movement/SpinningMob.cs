using System;
using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Config;
using DeepDungeon.Fsd.Dalamud.Utilities;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using MasterPlayer.MechanicRuntime;
using OmenTools;

namespace DeepDungeon.Fsd.Dalamud.Movement;

public sealed class SpinningMob : IDisposable
{
	public const float DefaultOrbitDistance = 1.25f;

	private const float MinOrbitDistance = 0.4f;

	private const float FastOrbitDistance = 0.65f;

	private const float SlowOrbitDistance = 2.05f;

	private const float ApproachBlendBand = 1f;

	private const float RadialCorrectionGain = 1.6f;

	private const float OutwardCorrectionGain = 2.2f;

	private const float MaxOutwardWeight = 1f;

	private const float CenterEscapeThreshold = 0.05f;

	private const float CloseApproachReselectThreshold = 2.5f;

	private const float TargetMovingSpeedThreshold = 0.8f;

	private const double TargetVelocityWindowSeconds = 0.15;

	private const double TargetRotationWindowSeconds = 0.25;

	private const float TargetRotationLockEpsilon = 0.04f;

	private const float RearHoldCenterDeg = 175f;

	private const float RearHoldDeadbandDeg = 12f;

	private const float RearHoldOrbitRadius = 1.45f;

	private const float PhaseRampUpStartDeg = 185f;

	private const float PhaseRampUpEndDeg = 250f;

	private const float PhaseHoldEndDeg = 300f;

	private const float PhaseRampDownEndDeg = 330f;

	private readonly DirectMovementController _movement = new DirectMovementController("spinning mob");

	private bool _isActive;

	private object? _updateOwner;

	private bool _disposed;

	private ulong _targetId;

	private IGameObject? _target;

	private float _orbitDistance = 1.25f;

	private bool _adaptivePhase = true;

	private float _spinSign = 1f;

	private bool _hasEnteredCloseApproach;

	private bool _hasPrevTargetPos;

	private bool _isTargetMoving;

	private Vector2 _prevTargetPos;

	private long _lastUpdateTimestamp;

	private bool _hasPrevTargetRot;

	private float _prevTargetRot;

	private long _lastRotSampleTimestamp;

	private bool _isTargetRotationLocked;

	private Vector2 _lastDirection = Vector2.UnitX;

	private long _lastSpinTick;

	private long _nextGapLog;

	private bool _wasCasting;
#if DDH_TW
    private TwOrbit _twOrbit;
#endif

	public bool IsActive => _isActive;

	public IGameObject? CurrentTarget => _target;

	public float OrbitDistance => _orbitDistance;

	public bool WasCancelledByUser { get; private set; }

	public static event Action<long, long>? OrbitTimingRecorded;

	internal static void RecordOrbitTiming(long start, long end)
	{
		OrbitTimingRecorded?.Invoke(start, end);
	}

	public bool Toggle(IGameObject? target, float distance = 1.25f, bool adaptivePhase = true)
	{
		if (_isActive)
		{
			Stop();
			return false;
		}
		return Start(target, distance, adaptivePhase);
	}

	public bool Start(IGameObject? target, float distance = 1.25f, bool adaptivePhase = true)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (target == null || target.IsDead)
		{
			Service.Log.Warning("[SpinningMob] Cannot start: no living target specified.");
			return false;
		}
		float num = (float.IsFinite(distance) ? MathF.Max(0.4f, distance) : 1.25f);
		_target = target;
		_updateOwner = null;
		_targetId = target.GameObjectId;
		_orbitDistance = num;
		_adaptivePhase = adaptivePhase;
		_isActive = true;
		_hasPrevTargetPos = false;
		_isTargetMoving = false;
		_lastUpdateTimestamp = 0L;
		_hasPrevTargetRot = false;
		_lastRotSampleTimestamp = 0L;
		_isTargetRotationLocked = false;
		_lastSpinTick = (_nextGapLog = 0L);
		_wasCasting = false;
		WasCancelledByUser = false;
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer != null)
		{
			Vector2 radial = new Vector2(localPlayer.Position.X - target.Position.X, localPlayer.Position.Z - target.Position.Z);
			_spinSign = ChooseSpinSign(radial, target.Rotation);
			_hasEnteredCloseApproach = radial.Length() <= 2.5f;
		}
		else
		{
			_spinSign = 1f;
			_hasEnteredCloseApproach = false;
		}
		#if DDH_TW
        if (_twOrbit!=null) _spinSign=_twOrbit.Bind(_targetId,_spinSign);
#endif
        _movement.ClearCancellation();
		_movement.ObserveUserInput = true;
		_movement.CancelOnManualInput = true;
		RecordSpinDiagnostic("started", 0.0);
		Service.Log.Info(adaptivePhase ? $"[SpinningMob] Started approach & phase-locked orbit for '{target.Name.TextValue}' (id={_targetId}) in [{0.65f:F2}m, {2.05f:F2}m], spinSign={_spinSign:+#;-#;0}" : $"[SpinningMob] Started approach & orbit for '{target.Name.TextValue}' (id={_targetId}) at fixed radius {num:F2}m, spinSign={_spinSign:+#;-#;0}");
		return true;
	}

	public void Stop(bool userCancelled = false)
	{
		if (_isActive)
		{
			Service.Log.Info(userCancelled ? "[SpinningMob] Stopped: user movement input detected." : "[SpinningMob] Stopped orbiting.");
		}
		WasCancelledByUser = userCancelled;
		_isActive = false;
#if DDH_TW
        var stoppedOrbit=_twOrbit;
        ulong previousTarget=_targetId;
        _twOrbit = null;
#endif
		_updateOwner = null;
		_target = null;
		_targetId = 0uL;
        ReleaseMovement();
#if DDH_TW
        try { stoppedOrbit?.Pause(previousTarget,userCancelled ? "manual-input" : "owner-released"); }
        catch { /* Optional diagnostics cannot prevent release. */ }
#endif
	}

	public void Update()
	{
		if (_updateOwner == null)
		{
			TryUpdateMovement();
		}
	}

	internal bool IsOwnedBy(object owner)
	{
		if (_isActive)
		{
			return _updateOwner == owner;
		}
		return false;
	}

	internal bool StartOwned(IGameObject target, object owner)
	{
		if (_isActive) return false;
#if DDH_TW
        _twOrbit = (owner as SpinBossMovementStrategy)?.AutomaticOrbit;
#endif
        if (!Start(target))
        {
#if DDH_TW
            _twOrbit=null;
#endif
            return false;
        }
        _updateOwner = owner;
		return true;
	}

	internal bool TryUpdateOwned(object owner)
	{
		if (IsOwnedBy(owner))
		{
			return TryUpdateMovement();
		}
		return false;
	}

	internal void StopOwned(object owner)
	{
		if (IsOwnedBy(owner))
		{
			Stop();
		}
	}

	private bool TryUpdateMovement()
	{
		if (_disposed || !_isActive)
		{
			return false;
		}
		if (_movement.WasCancelledByUser || UserMovementInput.IsActive)
		{
			Stop(userCancelled: true);
			return false;
		}
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null || localPlayer.IsDead)
		{
			Stop();
			return false;
		}
		long timestamp = Stopwatch.GetTimestamp();
		double num = ((_lastSpinTick == 0L) ? 0.0 : Stopwatch.GetElapsedTime(_lastSpinTick, timestamp).TotalMilliseconds);
		_lastSpinTick = timestamp;
		if (num >= 150.0 && timestamp >= _nextGapLog)
		{
			_nextGapLog = timestamp + Stopwatch.Frequency;
			RecordSpinDiagnostic("long-update-gap", num);
		}
		if (Service.Condition[ConditionFlag.BetweenAreas] || Service.Condition[ConditionFlag.BetweenAreas51])
		{
			Stop();
			return false;
		}
		IGameObject gameObject = ResolveLiveTarget();
		if (gameObject == null || gameObject.IsDead)
		{
			Stop();
			return false;
		}
		_target = gameObject;
		if (MechanicExecutionState.MovementBlocked)
		{
#if DDH_TW
            _twOrbit?.Pause(_targetId,"movement-blocked");
#endif
			_movement.Release();
			return false;
		}
		string activeOwner = DirectMovementController.ActiveOwner;
		if (activeOwner != null && activeOwner != _movement.Name)
		{
#if DDH_TW
            _twOrbit?.Pause(_targetId,"other-owner");
#endif
			return false;
		}
		Vector2 vector = new Vector2(localPlayer.Position.X, localPlayer.Position.Z);
		Vector2 vector2 = new Vector2(gameObject.Position.X, gameObject.Position.Z);
		Vector2 radial = vector - vector2;
		float num2 = radial.Length();
		long timestamp2 = Stopwatch.GetTimestamp();
		if (!_hasPrevTargetPos)
		{
			_prevTargetPos = vector2;
			_hasPrevTargetPos = true;
			_lastUpdateTimestamp = timestamp2;
		}
		else
		{
			double num3 = (double)(timestamp2 - _lastUpdateTimestamp) / (double)Stopwatch.Frequency;
			if (num3 >= 0.15)
			{
				float num4 = Vector2.Distance(vector2, _prevTargetPos) / (float)num3;
				_isTargetMoving = num4 > 0.8f;
				_prevTargetPos = vector2;
				_lastUpdateTimestamp = timestamp2;
			}
		}
		if (!_hasEnteredCloseApproach && num2 <= 2.5f)
		{
#if DDH_TW
            if (_twOrbit==null)
#endif
                _spinSign = ChooseSpinSign(radial, gameObject.Rotation);
            _hasEnteredCloseApproach = true;
		}
		if (!_hasPrevTargetRot)
		{
			_prevTargetRot = gameObject.Rotation;
			_hasPrevTargetRot = true;
			_lastRotSampleTimestamp = timestamp2;
		}
		else
		{
			float num5 = MathF.Abs(WrapSignedAngle(gameObject.Rotation - _prevTargetRot));
			if (_isTargetRotationLocked)
			{
				if (num5 >= 0.04f)
				{
					_isTargetRotationLocked = false;
					_prevTargetRot = gameObject.Rotation;
					_lastRotSampleTimestamp = timestamp2;
#if DDH_TW
                    if (_twOrbit==null)
#endif
                        _spinSign = ChooseSpinSign(radial, gameObject.Rotation);
				}
			}
			else if ((double)(timestamp2 - _lastRotSampleTimestamp) / (double)Stopwatch.Frequency >= 0.25)
			{
				if (num5 < 0.04f)
				{
					_isTargetRotationLocked = true;
				}
				_prevTargetRot = gameObject.Rotation;
				_lastRotSampleTimestamp = timestamp2;
			}
		}
		bool flag = gameObject is IBattleChara battleChara && battleChara.IsCasting;
		if (flag && !_wasCasting)
		{
			RecordSpinDiagnostic("boss-started-cast", num);
		}
		_wasCasting = flag;
		bool isLegacyMoveMode = DService.Instance().GameConfig.UiControl.TryGetUInt("MoveMode", out var value) && value == 1;
#if DDH_TW
        float radius = _isTargetMoving && _adaptivePhase ? FastOrbitDistance : ComputeTargetRadius(radial, num2, gameObject.Rotation);
        if (_twOrbit is { } orbit)
        {
            float phase = WrapPositiveAngle(_spinSign * (MathF.Atan2(radial.X,radial.Y)-gameObject.Rotation)) * (180f/MathF.PI);
            float raw = radius;
            if (_isTargetRotationLocked || _isTargetMoving || !_adaptivePhase || flag) orbit.Reset();
            else radius = orbit.Radius(vector,num2,phase,raw,num);
            orbit.Observe(_targetId,radial,gameObject.Rotation,phase,_spinSign,raw,radius,
                flag ? ((IBattleChara)gameObject).CastActionId : 0,_isTargetMoving,_isTargetRotationLocked,
                isLegacyMoveMode,_movement.ControlsAvailable,num,activeOwner);
        }
#endif
		// The rear-hold correction may reverse the tangent or stop completely.
        // Automatic TW orbit keeps using the normal, signed movement vector.
        if (
#if DDH_TW
            _twOrbit==null &&
#endif
            _adaptivePhase && !_isTargetMoving && num2 <= 2.5f && (flag || _isTargetRotationLocked))
		{
			if (TryComputeRearHoldDirection(radial, num2, localPlayer.Rotation, gameObject.Rotation, isLegacyMoveMode, out var direction))
			{
				_lastDirection = direction;
				_movement.ObserveUserInput = true;
				_movement.CancelOnManualInput = true;
				_movement.SetWorldDirectionalInput(direction);
				return _movement.ControlsAvailable;
			}
			_movement.Release();
			return true;
		}
#if !DDH_TW
		float radius = ((_isTargetMoving && _adaptivePhase) ? 0.65f : ComputeTargetRadius(radial, num2, gameObject.Rotation));
#endif
		Vector2 worldDirectionalInput = (_lastDirection = ComputeDesiredWorldDirection(radial, num2, localPlayer.Rotation, radius, _spinSign, isLegacyMoveMode));
		_movement.ObserveUserInput = true;
		_movement.CancelOnManualInput = true;
		_movement.SetWorldDirectionalInput(worldDirectionalInput);
		return _movement.ControlsAvailable;
	}

	private IGameObject? ResolveLiveTarget()
	{
		if (_targetId == 0L)
		{
			return null;
		}
		return Service.GameObjects.SearchById(_targetId);
	}

	private unsafe void RecordSpinDiagnostic(string reason, double updateGapMs)
	{
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		GameConfigSection settings;
		if (localPlayer != null)
		{
			IGameObject target = _target;
			if (target != null)
			{
				Vector2 vector = new Vector2(localPlayer.Position.X - target.Position.X, localPlayer.Position.Z - target.Position.Z);
				float num = MathF.Atan2(vector.X, vector.Y);
				Framework* ptr = Framework.Instance();
				settings = DService.Instance().GameConfig.System;
				Service.Log.Info("[SpinningMob.Diagnostic] " + JsonSerializer.Serialize(new
				{
					reason = reason,
					updateGapMs = updateGapMs,
					targetId = _targetId,
					distance = vector.Length(),
					phaseDegrees = WrapSignedAngle(num - target.Rotation) * (180f / (float)Math.PI),
					spinSign = _spinSign,
					targetMoving = _isTargetMoving,
					rotationLocked = _isTargetRotationLocked,
					targetRotation = target.Rotation,
					playerRotation = localPlayer.Rotation,
					playerCasting = localPlayer.IsCasting,
					bossCasting = (target as IBattleChara)?.IsCasting,
					bossAction = (target as IBattleChara)?.CastActionId,
					owner = DirectMovementController.ActiveOwner,
					frameSeconds = ((ptr == null) ? ((float?)null) : new float?(ptr->FrameDeltaTime)),
					windowInactive = ((ptr == null) ? ((bool?)null) : new bool?(ptr->WindowInactive)),
					fpsLimit = Setting("Fps"),
					backgroundLimit = Setting("FPSInActive"),
					idleLimit = Setting("FPSDownAFK")
				}));
			}
		}
		uint? Setting(string name)
		{
			if (!settings.TryGetUInt(name, out var value))
			{
				return null;
			}
			return value;
		}
	}

	private static float ChooseSpinSign(Vector2 radial, float targetRotation)
	{
		if (radial.LengthSquared() <= 0.0025000002f)
		{
			return 1f;
		}
		if (!(WrapSignedAngle(MathF.Atan2(radial.X, radial.Y) - targetRotation) >= 0f))
		{
			return -1f;
		}
		return 1f;
	}

	private float ComputeTargetRadius(Vector2 radial, float dist, float targetRotation)
	{
		if (!_adaptivePhase)
		{
			return _orbitDistance;
		}
		if (dist <= 0.05f || dist > 2.5f)
		{
			return 0.65f;
		}
		float num = MathF.Atan2(radial.X, radial.Y);
		float num2 = WrapPositiveAngle(_spinSign * (num - targetRotation)) * (180f / (float)Math.PI);
		if (num2 <= 185f)
		{
			return 0.65f;
		}
		if (num2 <= 250f)
		{
			float num3 = (num2 - 185f) / 65f;
			return 0.65f + num3 * 1.4f;
		}
		if (num2 <= 300f)
		{
			return 2.05f;
		}
		if (num2 <= 330f)
		{
			float num4 = (num2 - 300f) / 30f;
			return 2.05f - num4 * 1.4f;
		}
		return 0.65f;
	}

	private static float WrapSignedAngle(float angle)
	{
		return MathF.IEEERemainder(angle, (float)Math.PI * 2f);
	}

	private static float WrapPositiveAngle(float angle)
	{
		float num = angle % ((float)Math.PI * 2f);
		if (!(num < 0f))
		{
			return num;
		}
		return num + (float)Math.PI * 2f;
	}

	private bool TryComputeRearHoldDirection(Vector2 radial, float dist, float playerRotation, float targetRotation, bool isLegacyMoveMode, out Vector2 direction)
	{
		if (dist <= 0.05f)
		{
			direction = ComputeDesiredWorldDirection(radial, dist, playerRotation, 1.45f, _spinSign, isLegacyMoveMode);
			return true;
		}
		float num = MathF.Atan2(radial.X, radial.Y);
		float num2 = WrapSignedAngle(targetRotation + _spinSign * 3.054326f - num);
		float num3 = (float)Math.PI / 15f;
		if (MathF.Abs(num2) <= num3 && MathF.Abs(dist - 1.45f) <= 0.45f)
		{
			direction = default;
			return false;
		}
		float spinSign;
		if (MathF.Abs(WrapSignedAngle(num - targetRotation)) < (float)Math.PI / 2f)
		{
			spinSign = ChooseSpinSign(radial, targetRotation);
		}
		else
		{
			spinSign = ((num2 >= 0f) ? 1f : (-1f));
		}
		direction = ComputeDesiredWorldDirection(radial, dist, playerRotation, 1.45f, spinSign, isLegacyMoveMode);
		return true;
	}

	private Vector2 ComputeDesiredWorldDirection(Vector2 radial, float dist, float playerRotation, float radius, float spinSign, bool isLegacyMoveMode)
	{
		if (dist < 0.05f)
		{
			if (_lastDirection.LengthSquared() > 1E-06f)
			{
				return Vector2.Normalize(_lastDirection);
			}
			return new Vector2(MathF.Sin(playerRotation), MathF.Cos(playerRotation));
		}
		Vector2 vector = radial / dist;
		Vector2 vector2 = spinSign * new Vector2(vector.Y, 0f - vector.X);
		if (dist > radius + 1f)
		{
			float num = Math.Clamp(radius / dist, 0f, 1f);
			return Vector2.Normalize(MathF.Sqrt(MathF.Max(0f, 1f - num * num)) * -vector + num * vector2);
		}
		if (dist > radius)
		{
			float num2 = Math.Clamp((dist - radius) * 1.6f, 0f, 1.5f);
			return Vector2.Normalize(vector2 + num2 * -vector);
		}
		if (dist < radius - 0.02f)
		{
			float num3 = Math.Clamp((radius - dist) * 2.2f, 0f, 1f);
			Vector2 vector3 = Vector2.Normalize(vector2 + num3 * vector);
			if (isLegacyMoveMode)
			{
				return vector3;
			}
			Vector2 value = new Vector2(MathF.Sin(playerRotation), MathF.Cos(playerRotation));
			if (Vector2.Dot(vector3, value) >= 0.05f)
			{
				return vector3;
			}
		}
		return vector2;
	}

	private void ReleaseMovement()
	{
		_movement.Release();
		_movement.CancelOnManualInput = false;
		_movement.ObserveUserInput = false;
	}

	public void Dispose()
	{
		if (!_disposed)
		{
			Stop();
			_movement.Dispose();
			_disposed = true;
		}
	}
}
