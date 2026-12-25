using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Game.ClientState.Objects.SubKinds;
using DeepDungeon.Fsd.Core;
using Dalamud.Hooking;
using FFXIVClientStructs.Expansion.FFXIV.Client.Game;
using FFXIVClientStructs.Expansion.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using OmenTools;
using OmenTools.Info.Models;
using OmenTools.Interop.Game.Models;

namespace DeepDungeon.Fsd.Dalamud.Utilities;

public sealed class DirectMovementController : IDisposable
{
	private sealed class Backend : IDisposable
	{
		private unsafe delegate byte InputEnabled(void* self);

		private unsafe delegate void Walk(void* self, float* left, float* forward, float* turn, byte* strafe, byte* unknown, byte additive);

		private unsafe delegate void Fly(void* self, FlyInput* result);

		private unsafe delegate byte InputActive(void* self, byte flags);

		[StructLayout(LayoutKind.Explicit, Size = 24)]
		private struct FlyInput
		{
			[FieldOffset(0)]
			public float Forward;

			[FieldOffset(4)]
			public float Left;

			[FieldOffset(8)]
			public float Up;
		}

		private unsafe static readonly Walk WalkCallback = Marshal.GetDelegateForFunctionPointer<Walk>((nint)(delegate* unmanaged<void*, float*, float*, float*, byte*, byte*, byte, void>)(&WalkEntry));

		private unsafe static readonly Fly FlyCallback = Marshal.GetDelegateForFunctionPointer<Fly>((nint)(delegate* unmanaged<void*, FlyInput*, void>)(&FlyEntry));

		private unsafe static readonly InputActive GateCallback = Marshal.GetDelegateForFunctionPointer<InputActive>((nint)(delegate* unmanaged<void*, byte, byte>)(&GateEntry));

		private readonly Hook<Walk> walk;

		private readonly Hook<Fly> fly;

		public long InputObservedAt;

		private readonly InputEnabled enabled1;

		private readonly InputEnabled enabled2;

		private Hook<InputActive>? gate;

		private unsafe float* forcedDirection;

		private bool directionResolved;

		private Exception? gateError;

		public bool ControlsAvailable { get; private set; }

		[UnmanagedCallersOnly]
		private unsafe static void WalkEntry(void* self, float* left, float* forward, float* turn, byte* strafe, byte* unknown, byte additive)
		{
			backend.OnWalk(self, left, forward, turn, strafe, unknown, additive);
		}

		[UnmanagedCallersOnly]
		private unsafe static void FlyEntry(void* self, FlyInput* result)
		{
			backend.OnFly(self, result);
		}

		[UnmanagedCallersOnly]
		private unsafe static byte GateEntry(void* self, byte flags)
		{
			return backend.OnInputActive(self, flags);
		}

		public Backend()
		{
			Service.Log.Debug($"[DirectMovement] Input callback entries: walk=0x{Marshal.GetFunctionPointerForDelegate(WalkCallback):X}, fly=0x{Marshal.GetFunctionPointerForDelegate(FlyCallback):X}, gate=0x{Marshal.GetFunctionPointerForDelegate(GateCallback):X}");
			enabled1 = new CompSig("E8 ?? ?? ?? ?? 84 C0 75 10 38 43 3C").GetDelegate<InputEnabled>();
			enabled2 = new CompSig("E8 ?? ?? ?? ?? 84 C0 75 03 88 47 3F").GetDelegate<InputEnabled>();
			walk = new CompSig("E8 ?? ?? ?? ?? 80 7B 3E 00 48 8D 3D").GetHook(WalkCallback);
			try
			{
				fly = new CompSig("E8 ?? ?? ?? ?? 0F B6 0D ?? ?? ?? ?? B8").GetHook(FlyCallback);
			}
			catch
			{
				walk.Dispose();
				throw;
			}
		}

		public void Enable()
		{
			walk.Enable();
			fly.Enable();
		}

		public void EnableObservation()
		{
			walk.Enable();
		}

		public void Disable()
		{
			UpdateDirectionGate();
			if (inputSuppressors.Count <= 0)
			{
				fly.Disable();
				if (inputObservers.Count == 0)
				{
					walk.Disable();
				}
			}
		}

		public void UpdateDirectionGate()
		{
			if (gate != null)
			{
				if (steeringObservers.Count > 0 || owner != null || inputSuppressors.Count > 0)
				{
					gate.Enable();
				}
				else
				{
					gate.Disable();
				}
			}
		}

		public void PrepareDirectionGate()
		{
			if (gateError != null)
			{
				throw new InvalidOperationException("Movement stop/arrow input gate is unavailable.", gateError);
			}
			try
			{
				if (gate == null)
				{
					gate = new CompSig("E8 ?? ?? ?? ?? 84 C0 74 09 84 DB 74 1A").GetHook(GateCallback);
				}
			}
			catch (Exception ex)
			{
				gateError = ex;
				throw;
			}
		}

		public void EnableDirectionGate()
		{
			PrepareDirectionGate();
			gate.Enable();
		}

		public unsafe bool TryReadForcedDirection(out float radians)
		{
			if (!directionResolved)
			{
				directionResolved = true;
				if (Service.Scanner.TryGetStaticAddressFromSig("F3 0F 11 0D ?? ?? ?? ?? 48 85 DB", out var result))
				{
					forcedDirection = (float*)result;
				}
			}
			radians = ((forcedDirection == null) ? float.NaN : (*forcedDirection));
			if (float.IsFinite(radians))
			{
				return MathF.Abs(radians) <= 6.2931857f;
			}
			return false;
		}

		public unsafe bool TryWriteForcedDirection(float radians)
		{
			if (!TryReadForcedDirection(out var _))
			{
				return false;
			}
			*forcedDirection = MathF.IEEERemainder(radians, (float)Math.PI * 2f);
			return true;
		}

		private unsafe byte OnInputActive(void* self, byte flags)
		{
			Action<DirectInputTimingStage, long, long> nativeTimingRecorded = NativeTimingRecorded;
			if (nativeTimingRecorded == null)
			{
				return OnInputActiveCore(self, flags);
			}
			long timestamp = Stopwatch.GetTimestamp();
			nativeTimingRecorded(DirectInputTimingStage.Gate, timestamp, 0L);
			try
			{
				return OnInputActiveCore(self, flags);
			}
			finally
			{
				nativeTimingRecorded(DirectInputTimingStage.Gate, timestamp, Stopwatch.GetTimestamp());
			}
		}

		private unsafe byte OnInputActiveCore(void* self, byte flags)
		{
			if (inputSuppressors.Count > 0)
			{
				return 0;
			}
			foreach (DirectMovementController steeringObserver in steeringObservers)
			{
				steeringObserver.beforeSteeringInput?.Invoke();
			}
			DirectMovementController current = Current;
			if (current != null && current.hold)
			{
				return 0;
			}
			Vector3? vector = current?.steeringWorldInput;
			if (vector.HasValue)
			{
				Vector3 valueOrDefault = vector.GetValueOrDefault();
				PlayerMoveControllerWalk* ptr = PlayerMoveControllerWalk.Instance();
				if (ptr != null)
				{
					ptr->MovementDirectionWorld = valueOrDefault;
					ptr->RotationDirection = 0f;
				}
			}
			bool? flag = current?.directionalInput;
			if (flag.HasValue)
			{
				bool valueOrDefault2 = flag == true;
				return valueOrDefault2 ? ((byte)1) : ((byte)0);
			}
			Action<DirectInputTimingStage, long, long> nativeTimingRecorded = NativeTimingRecorded;
			if (nativeTimingRecorded == null)
			{
				return gate.Original(self, flags);
			}
			long timestamp = Stopwatch.GetTimestamp();
			nativeTimingRecorded(DirectInputTimingStage.GateOriginal, timestamp, 0L);
			try
			{
				return gate.Original(self, flags);
			}
			finally
			{
				nativeTimingRecorded(DirectInputTimingStage.GateOriginal, timestamp, Stopwatch.GetTimestamp());
			}
		}

		private unsafe void OnWalk(void* self, float* left, float* forward, float* turn, byte* strafe, byte* unknown, byte additive)
		{
			long timestamp = Stopwatch.GetTimestamp();
			DirectMovementController current = Current;
			NativeTimingRecorded?.Invoke(DirectInputTimingStage.Walk, timestamp, 0L);
			try
			{
				OnWalkCore(self, left, forward, turn, strafe, unknown, additive);
			}
			finally
			{
				long timestamp2 = Stopwatch.GetTimestamp();
				if (current != null)
				{
					current.MaximumWalkInputSeconds = Math.Max(current.MaximumWalkInputSeconds, Stopwatch.GetElapsedTime(timestamp, timestamp2).TotalSeconds);
				}
				NativeTimingRecorded?.Invoke(DirectInputTimingStage.Walk, timestamp, timestamp2);
			}
		}

		private unsafe void OnWalkCore(void* self, float* left, float* forward, float* turn, byte* strafe, byte* unknown, byte additive)
		{
			Action<DirectInputTimingStage, long, long> nativeTimingRecorded = NativeTimingRecorded;
			if (nativeTimingRecorded == null)
			{
				walk.Original(self, left, forward, turn, strafe, unknown, additive);
			}
			else
			{
				long timestamp = Stopwatch.GetTimestamp();
				nativeTimingRecorded(DirectInputTimingStage.WalkOriginal, timestamp, 0L);
				try
				{
					walk.Original(self, left, forward, turn, strafe, unknown, additive);
				}
				finally
				{
					nativeTimingRecorded(DirectInputTimingStage.WalkOriginal, timestamp, Stopwatch.GetTimestamp());
				}
			}
			if (inputSuppressors.Count > 0)
			{
				*left = (*forward = (*turn = 0f));
				DirectMovementController current = Current;
				if (current != null)
				{
					current.LastAppliedInput = Vector2.Zero;
				}
			}
			else
			{
				if (additive != 0)
				{
					return;
				}
				ControlsAvailable = enabled1(self) != 0 && enabled2(self) != 0;
				InputObservedAt = Stopwatch.GetTimestamp();
				double lastInputTimestamp = (double)Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
				foreach (DirectMovementController inputObserver in inputObservers)
				{
					inputObserver.LastUserInput = new Vector2(*left, *forward);
					inputObserver.LastInputTimestamp = lastInputTimestamp;
				}
				DirectMovementController current3 = Current;
				if (current3 == null)
				{
					return;
				}
				current3.LastUserInput = new Vector2(*left, *forward);
				if (current3.CancelOnManualInput && (*left != 0f || *forward != 0f || (current3.facingInput.HasValue && *turn != 0f)) && (!current3.directionalInput.HasValue || current3.ObserveUserInput))
				{
					current3.WasCancelledByUser = true;
					current3.Release();
					return;
				}
				current3.LastInputTimestamp = (double)Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
				current3.BeforeWalkInput?.Invoke();
				if (Current != current3)
				{
					return;
				}
				Func<bool>? canWriteWalkInput = current3.CanWriteWalkInput;
				if (canWriteWalkInput != null && !canWriteWalkInput())
				{
					current3.Release();
					*left = (*forward = (*turn = 0f));
					return;
				}
				if (current3.hold)
				{
					*left = (*forward = (*turn = 0f));
					current3.LastAppliedInput = Vector2.Zero;
					current3.AfterWalkInput?.Invoke();
					return;
				}
				if (current3.steeringWorldInput.HasValue)
				{
					*left = (*forward = (*turn = 0f));
					current3.LastAppliedInput = Vector2.Zero;
					current3.AfterWalkInput?.Invoke();
					return;
				}
				if (!ControlsAvailable)
				{
					current3.LastAppliedInput = new Vector2(*left, *forward);
					return;
				}
				float? facingInput = current3.facingInput;
				if (facingInput.HasValue)
				{
					float valueOrDefault = facingInput.GetValueOrDefault();
					IPlayerCharacter localPlayer = Service.LocalPlayer;
					if (localPlayer != null)
					{
						float num = MathF.IEEERemainder(valueOrDefault - localPlayer.Rotation, (float)Math.PI * 2f);
						Framework* ptr = Framework.Instance();
						float num2 = ((ptr != null) ? ptr->FrameDeltaTime : (1f / 60f));
						*left = (*forward = 0f);
						*turn = ((Math.Abs(num) <= 0.015f) ? 0f : Math.Clamp(num / Math.Max(0.02f, 2f * num2), -1f, 1f));
						current3.LastAppliedInput = Vector2.Zero;
						current3.AfterWalkInput?.Invoke();
						return;
					}
				}
				if (!current3.IsAutoMove && (*left != 0f || *forward != 0f))
				{
					return;
				}
				Vector2? ordinaryWorldInput = current3.ordinaryWorldInput;
				if (ordinaryWorldInput.HasValue)
				{
					Vector2 valueOrDefault2 = ordinaryWorldInput.GetValueOrDefault();
					IPlayerCharacter localPlayer2 = Service.LocalPlayer;
					if (localPlayer2 != null)
					{
						float radians = ((DService.Instance().GameConfig.UiControl.TryGetUInt("MoveMode", out var value) && value == 1) ? (((CameraExtra*)CameraManager.Instance()->GetActiveCamera())->DirH + (float)Math.PI) : localPlayer2.Rotation);
						Vector2 lastAppliedInput = (Angle.FromDirection(valueOrDefault2) - new Angle(radians)).ToDirection();
						*left = lastAppliedInput.X;
						*forward = lastAppliedInput.Y;
						current3.LastAppliedInput = lastAppliedInput;
						current3.AfterWalkInput?.Invoke();
						return;
					}
				}
				Vector3 destination = current3.destination;
				IPlayerCharacter localPlayer3 = Service.LocalPlayer;
				if (localPlayer3 != null)
				{
					destination.Y = localPlayer3.Position.Y;
				}
				long timestamp2 = Stopwatch.GetTimestamp();
				bool flag = Angle.TryGetDirectionToDestination(destination, allowVertical: false, out (Angle, Angle) direction, current3.Precision);
				current3.MaximumDirectionSeconds = Math.Max(current3.MaximumDirectionSeconds, Stopwatch.GetElapsedTime(timestamp2).TotalSeconds);
				if (flag)
				{
					Vector2 vector = direction.Item1.ToDirection();
					vector *= Math.Clamp(current3.InputScale, 0f, 1f);
					if (current3.ClampFinalStep)
					{
						IPlayerCharacter localPlayer4 = Service.LocalPlayer;
						if (localPlayer4 != null)
						{
							float num3 = Vector2.Distance(new Vector2(localPlayer4.Position.X, localPlayer4.Position.Z), new Vector2(destination.X, destination.Z));
							PlayerMoveControllerWalk* ptr2 = PlayerMoveControllerWalk.Instance();
							Framework* ptr3 = Framework.Instance();
							float num4 = ((ptr2 != null && ptr3 != null) ? (Math.Max(ptr2->CurrentSpeed, ptr2->BaseMovementSpeed) * ptr3->FrameDeltaTime) : 0f);
							float num5 = Math.Clamp(current3.InputScale, 0f, 1f);
							if (num4 > 0.001f && num5 > 0f && num3 < num4 * num5)
							{
								vector *= num3 / (num4 * num5);
							}
						}
					}
					*left = vector.X;
					*forward = vector.Y;
				}
				else if (current3.IsAutoMove)
				{
					*left = (*forward = 0f);
				}
				current3.LastAppliedInput = new Vector2(*left, *forward);
				if (flag || current3.IsAutoMove)
				{
					current3.AfterWalkInput?.Invoke();
				}
			}
		}

		private unsafe void OnFly(void* self, FlyInput* result)
		{
			Action<DirectInputTimingStage, long, long> nativeTimingRecorded = NativeTimingRecorded;
			if (nativeTimingRecorded == null)
			{
				OnFlyCore(self, result);
				return;
			}
			long timestamp = Stopwatch.GetTimestamp();
			nativeTimingRecorded(DirectInputTimingStage.Fly, timestamp, 0L);
			try
			{
				OnFlyCore(self, result);
			}
			finally
			{
				nativeTimingRecorded(DirectInputTimingStage.Fly, timestamp, Stopwatch.GetTimestamp());
			}
		}

		private unsafe void OnFlyCore(void* self, FlyInput* result)
		{
			Action<DirectInputTimingStage, long, long> nativeTimingRecorded = NativeTimingRecorded;
			if (nativeTimingRecorded == null)
			{
				fly.Original(self, result);
			}
			else
			{
				long timestamp = Stopwatch.GetTimestamp();
				nativeTimingRecorded(DirectInputTimingStage.FlyOriginal, timestamp, 0L);
				try
				{
					fly.Original(self, result);
				}
				finally
				{
					nativeTimingRecorded(DirectInputTimingStage.FlyOriginal, timestamp, Stopwatch.GetTimestamp());
				}
			}
			if (inputSuppressors.Count > 0)
			{
				result->Left = (result->Forward = (result->Up = 0f));
				return;
			}
			DirectMovementController current = Current;
			if (current != null)
			{
				(Angle, Angle) direction;
				if (current.hold)
				{
					result->Left = (result->Forward = (result->Up = 0f));
				}
				else if ((current.IsAutoMove || (result->Left == 0f && result->Forward == 0f && result->Up == 0f)) && Angle.TryGetDirectionToDestination(current.destination, allowVertical: true, out direction, current.Precision))
				{
					Vector2 vector = direction.Item1.ToDirection();
					result->Left = vector.X;
					result->Forward = vector.Y;
					result->Up = direction.Item2.Rad;
				}
			}
		}

		public void Dispose()
		{
			gate?.Dispose();
			fly.Dispose();
			walk.Dispose();
		}
	}

	private static Backend? backend;

	private static Exception? initializationError;

	private static DirectMovementController? owner;

	private static int instances;

	private static readonly HashSet<DirectMovementController> inputObservers = new HashSet<DirectMovementController>();

	private static readonly HashSet<DirectMovementController> steeringObservers = new HashSet<DirectMovementController>();

	private static readonly HashSet<DirectMovementController> inputSuppressors = new HashSet<DirectMovementController>();

	private bool disposed;

	private long validUntil;

	private Vector3 destination;

	private bool hold;

	private bool? directionalInput;

	private Vector3? steeringWorldInput;

	private Vector2? ordinaryWorldInput;

	private float? facingInput;

	private Action? beforeSteeringInput;

	public bool SuppressInput
	{
		get
		{
			return inputSuppressors.Contains(this);
		}
		set
		{
			ObjectDisposedException.ThrowIf(disposed, this);
			if (value)
			{
				EnsureBackend();
				backend.PrepareDirectionGate();
				inputSuppressors.Add(this);
				backend.Enable();
				backend.UpdateDirectionGate();
			}
			else if (inputSuppressors.Remove(this))
			{
				if (owner == null)
				{
					backend?.Disable();
				}
				else
				{
					backend?.UpdateDirectionGate();
				}
			}
		}
	}

	public bool ObserveUserInput
	{
		get
		{
			return inputObservers.Contains(this);
		}
		set
		{
			ObjectDisposedException.ThrowIf(disposed, this);
			if (value)
			{
				EnsureBackend();
				inputObservers.Add(this);
				backend.EnableObservation();
				return;
			}
			inputObservers.Remove(this);
			if (owner == null)
			{
				backend?.Disable();
			}
		}
	}

	public bool IsAutoMove { get; set; } = true;

	public float Precision { get; set; } = 0.01f;

	public bool ClampFinalStep { get; set; }

	public float InputScale { get; set; } = 1f;

	public bool CancelOnManualInput { get; set; }

	public bool WasCancelledByUser { get; private set; }

	public Vector2 LastUserInput { get; private set; }

	public Vector2 LastAppliedInput { get; private set; }

	public double LastInputTimestamp { get; private set; }

	public double MaximumWalkInputSeconds { get; private set; }

	public double MaximumDirectionSeconds { get; private set; }

	public Action? BeforeSteeringInput
	{
		get
		{
			return beforeSteeringInput;
		}
		set
		{
			ObjectDisposedException.ThrowIf(disposed, this);
			if (value != null)
			{
				EnsureBackend();
				backend.PrepareDirectionGate();
				steeringObservers.Add(this);
			}
			else
			{
				steeringObservers.Remove(this);
			}
			beforeSteeringInput = value;
			backend?.UpdateDirectionGate();
		}
	}

	public Action? BeforeWalkInput { get; set; }

	public Func<bool>? CanWriteWalkInput { get; set; }

	public Action? AfterWalkInput { get; set; }

	public static string? ActiveOwner => Current?.Name;
	public const string OffsetSyncPulseOwner = "offset:sync-pulse";
	private static readonly object OffsetPulseGate = new();
	private static DirectMovementController? offsetPulse;
	private static DateTime offsetPulseStartedUtc;
	private static int offsetPulseFrames;
	private static Vector3 offsetPulseStart;
	private static float offsetPulsePrevious = float.NaN;
	private static float offsetPulseNext = float.NaN;
	private static DateTime _lastOffsetSyncPulseUtc;
	private static DateTime offsetPulseRequestedUtc;
	private static Vector3 offsetPulseRequestPos;
	private static bool offsetPulseRequestPosCaptured;
	private static readonly OffsetSyncPulseMachine OffsetPulseMachine = new();

	public static bool IsOffsetSyncPulseActive => offsetPulse != null && offsetPulse.Enabled;

	public static void RequestOffsetSyncPulse(float previousEffective, float newEffective)
	{
		lock (OffsetPulseGate) OffsetPulseMachine.Request(previousEffective, newEffective, DateTime.UtcNow);
	}

	/// <summary>Must be called on the main framework update thread.</summary>
	public static void TickOffsetSyncPulse(Vector3 playerPos, bool isCasting, bool manualInput, bool pathActive, bool playerDead, DateTime nowUtc)
	{
		lock (OffsetPulseGate)
		{
			bool ownerConflict = ActiveOwner != null && ActiveOwner != OffsetSyncPulseOwner;
			OffsetSyncPulseTickAction action = OffsetPulseMachine.Tick(playerPos, isCasting, manualInput, pathActive, ownerConflict, playerDead, nowUtc);
			if (action == OffsetSyncPulseTickAction.Start)
			{
				if (ActiveOwner == null && InputHooksReady)
				{
					BossKiteSpeedPauseBridge.Acquire(BossKiteSpeedPauseBridge.OffsetSyncSpeedLease);
					DirectMovementController? pulse = null;
					try
					{
						float rotation = Service.LocalPlayer?.Rotation ?? 0f;
						Vector3 forward = new Vector3(MathF.Sin(rotation), 0f, MathF.Cos(rotation));
						pulse = new DirectMovementController(OffsetSyncPulseOwner) { CancelOnManualInput = true };
						pulse.DesiredPosition = playerPos + forward * (OffsetSyncPulsePolicy.MaxPulseDistance * 0.5f);
						pulse.Enabled = true;
						offsetPulse = pulse;
						offsetPulseStartedUtc = nowUtc;
						offsetPulseFrames = 0;
						offsetPulseStart = playerPos;
						_lastOffsetSyncPulseUtc = nowUtc;
					}
					catch (Exception ex)
					{
						Service.Log.Warning("[OffsetSyncPulse] start failed: " + ex.Message);
						try { pulse?.Dispose(); } catch { }
						BossKiteSpeedPauseBridge.Release(BossKiteSpeedPauseBridge.OffsetSyncSpeedLease);
						OffsetPulseMachine.Stop();
					}
				}
				else
				{
					OffsetPulseMachine.Stop();
				}
			}
			else if (action == OffsetSyncPulseTickAction.Stop)
			{
				StopOffsetSyncPulse();
			}
		}
	}

	public static void StopOffsetSyncPulse()
	{
		lock (OffsetPulseGate)
		{
			OffsetPulseMachine.Stop();
			DirectMovementController? pulse = offsetPulse;
			offsetPulse = null;
			if (pulse != null)
			{
				try { pulse.Enabled = false; }
				finally { try { pulse.Dispose(); } catch { } }
			}
			BossKiteSpeedPauseBridge.Release(BossKiteSpeedPauseBridge.OffsetSyncSpeedLease);
		}
	}

	public static bool InputHooksReady => backend != null;

	public static bool? ObservedInputAllowed
	{
		get
		{
			Backend backend = DirectMovementController.backend;
			if (backend == null || !(Stopwatch.GetElapsedTime(backend.InputObservedAt).TotalSeconds < 0.1))
			{
				return null;
			}
			return backend.ControlsAvailable;
		}
	}

	public static string? InitializationFailure => initializationError?.GetBaseException().Message;

	public bool? DirectionalInputAllowed
	{
		get
		{
			if (!Enabled)
			{
				return null;
			}
			return directionalInput;
		}
	}

	public bool ControlsAvailable
	{
		get
		{
			if (Enabled)
			{
				return backend?.ControlsAvailable ?? false;
			}
			return false;
		}
	}

	public string Name { get; }

	public bool Enabled
	{
		get
		{
			if (!disposed)
			{
				return Current == this;
			}
			return false;
		}
		set
		{
			ObjectDisposedException.ThrowIf(disposed, this);
			if (!value)
			{
				Release();
				return;
			}
			DirectMovementController current = Current;
			if (current != null && current != this)
			{
				if (current.Name == OffsetSyncPulseOwner)
				{
					StopOffsetSyncPulse();
				}
				else
				{
					throw new InvalidOperationException("Direct movement is owned by " + current.Name + ".");
				}
			}
			EnsureBackend();
			owner = this;
			Refresh();
			try
			{
				backend.Enable();
			}
			catch
			{
				Release();
				throw;
			}
		}
	}

	public Vector3 DesiredPosition
	{
		get
		{
			return destination;
		}
		set
		{
			if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z))
			{
				throw new ArgumentException("Invalid movement destination.");
			}
			destination = value;
			hold = false;
			directionalInput = null;
			steeringWorldInput = null;
			ordinaryWorldInput = null;
			facingInput = null;
			Refresh();
		}
	}

	private static DirectMovementController? Current
	{
		get
		{
			DirectMovementController directMovementController = owner;
			if (directMovementController == null || directMovementController.disposed || Stopwatch.GetTimestamp() > directMovementController.validUntil)
			{
				return null;
			}
			return directMovementController;
		}
	}

	public static event Action<DirectInputTimingStage, long, long>? NativeTimingRecorded;

	public unsafe static bool TryReadNativeMotion(out DirectNativeMotion motion)
	{
		motion = default;
		try
		{
			PlayerMoveControllerWalk* ptr = PlayerMoveControllerWalk.Instance();
			if (ptr == null || ptr->Parent == null)
			{
				return false;
			}
			motion = new DirectNativeMotion(ptr->CurrentSpeed, ptr->GetTargetSpeed(), ptr->BaseMovementSpeed, ptr->MovementDirectionWorld, ptr->Parent->VerticalVelocity, ptr->IsJumping, ptr->IsMovementInput);
			return float.IsFinite(motion.Speed) && motion.Speed >= 0f && float.IsFinite(motion.TargetSpeed);
		}
		catch
		{
			return false;
		}
	}

	public DirectMovementController(string name = "direct movement")
	{
		Name = name;
		instances++;
	}

	public void PrepareDirectionalInput()
	{
		ObjectDisposedException.ThrowIf(disposed, this);
		EnsureBackend();
		backend.PrepareDirectionGate();
	}

	public void Refresh()
	{
		validUntil = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 4;
	}

	public void Hold()
	{
		hold = true;
		steeringWorldInput = null;
		ordinaryWorldInput = null;
		facingInput = null;
		directionalInput = false;
		Refresh();
		Enabled = true;
		backend.EnableDirectionGate();
	}

	public void SetDirectionalInput(Vector3 target, bool allow)
	{
		DesiredPosition = target;
		hold = !allow;
		directionalInput = allow;
		Refresh();
		Enabled = true;
		backend.EnableDirectionGate();
	}

	public void SetWorldDirectionalInput(Vector2 direction)
	{
		if (!float.IsFinite(direction.X) || !float.IsFinite(direction.Y) || direction == Vector2.Zero)
		{
			throw new ArgumentException("Ordinary movement requires a finite world direction.");
		}
		ordinaryWorldInput = Vector2.Normalize(direction);
		facingInput = null;
		steeringWorldInput = null;
		hold = false;
		directionalInput = true;
		Refresh();
		Enabled = true;
		backend.EnableDirectionGate();
	}

	public void SetFacingInput(float heading)
	{
		if (!float.IsFinite(heading))
		{
			throw new ArgumentException("Facing requires a finite heading.");
		}
		facingInput = heading;
		steeringWorldInput = null;
		ordinaryWorldInput = null;
		hold = false;
		directionalInput = true;
		Refresh();
		Enabled = true;
		backend.EnableDirectionGate();
	}

	public void SetSteeringInput(Vector3 target, Vector2 direction)
	{
		SetDirectionalInput(target, allow: true);
		if (!float.IsFinite(direction.X) || !float.IsFinite(direction.Y) || direction == Vector2.Zero)
		{
			throw new ArgumentException("Steering requires a finite world direction.");
		}
		direction = Vector2.Normalize(direction);
		steeringWorldInput = new Vector3(direction.X, 0f, direction.Y);
	}

	public bool TryReadForcedDirection(out float radians)
	{
		EnsureBackend();
		return backend.TryReadForcedDirection(out radians);
	}

	public bool TryWriteForcedDirection(float radians)
	{
		if (Enabled && float.IsFinite(radians))
		{
			return backend.TryWriteForcedDirection(radians);
		}
		return false;
	}

	public void ClearCancellation()
	{
		WasCancelledByUser = false;
	}

	public void Release()
	{
		if (owner == this)
		{
			owner = null;
			hold = false;
			directionalInput = null;
			steeringWorldInput = null;
			ordinaryWorldInput = null;
			facingInput = null;
			backend?.Disable();
		}
	}

	public void Dispose()
	{
		if (!disposed)
		{
			SuppressInput = false;
			BeforeSteeringInput = null;
			ObserveUserInput = false;
			Release();
			disposed = true;
			if (--instances == 0)
			{
				backend?.Dispose();
				backend = null;
				initializationError = null;
			}
		}
	}

	private static void EnsureBackend()
	{
		if (backend != null)
		{
			return;
		}
		if (initializationError != null)
		{
			throw new InvalidOperationException("Direct movement input is unavailable for this client.", initializationError);
		}
		try
		{
			backend = new Backend();
		}
		catch (Exception ex)
		{
			Exception exception = (initializationError = ex);
			Service.Log.Error(exception, "[DirectMovement] Shared input hook initialization failed.");
			throw;
		}
	}
}
