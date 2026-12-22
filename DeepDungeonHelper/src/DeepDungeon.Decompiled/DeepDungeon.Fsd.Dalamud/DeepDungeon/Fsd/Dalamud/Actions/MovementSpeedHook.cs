using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Hooking;
using DeepDungeon.Fsd.Dalamud;
using GameCharacter = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;

namespace DeepDungeon.Fsd.Dalamud.Actions;

internal interface IMovementSpeedHook : IDisposable
{
	bool IsAvailable { get; }

	bool TryInitialize(out string failure);

	void SetPermission(Func<bool>? permission);

	void SetSpeedIncrease(float increase);

	void SetObjectToken(MovementObjectToken? token);
}

internal enum MovementDetourDiagnosticState
{
	NonLocal,
	Guarded,
	PermissionDenied,
	Applied
}

internal sealed class MovementSpeedHook : IMovementSpeedHook
{
	private const string SpeedAddress = "40 57 48 83 EC ?? 48 8B F9 48 8B 49 ?? 48 8B 01 FF 90 ?? ?? ?? ?? 48 85 C0 75";

	private static readonly HashSet<uint> MovementGuardStatuses = new HashSet<uint>
	{
		14u, 67u, 181u, 240u, 436u, 484u, 502u, 623u, 674u, 709u, 1073u, 1107u, 1114u, 1141u,
		1147u, 1259u, 1344u, 1394u, 1595u, 1790u, 1796u, 1935u, 2099u, 2158u, 2391u, 2551u, 2662u, 2731u,
		3167u, 3284u, 3472u, 3473u, 4341u, 3548u, 3943u, 3948u, 4334u
	};

	private unsafe delegate float SpeedDelegate(long a1);

	private Hook<SpeedDelegate>? _speedHook;

	private Func<bool>? _permission;

	private float _speedIncrease;

	private MovementObjectToken? _objectToken;

	private static int _nextHookId;

	private static readonly int RepresentationContainerOffset = (int)Marshal.OffsetOf<GameCharacter>(nameof(GameCharacter.RepresentationContainer));

	private readonly int _hookId = Interlocked.Increment(ref _nextHookId);

	private bool _disposed;

	private bool _diagnosticsEnabled;

	private int DetourCount;

	private DateTime LastDetourLogAtUtc;

	public bool IsAvailable => _speedHook != null && _speedHook.IsEnabled;

	internal bool DiagnosticsEnabled => _diagnosticsEnabled;

	public unsafe bool TryInitialize(out string failure)
	{
		failure = string.Empty;
		if (_disposed)
		{
			failure = "movement-speed-hook-disposed";
			return false;
		}
		if (_speedHook != null)
		{
			return true;
		}
		try
		{
			nint speedAddress = Service.Scanner.ScanText(SpeedAddress);
			if (speedAddress == IntPtr.Zero)
			{
				failure = "movement-speed-signature-not-found";
				CleanupHook();
				return false;
			}
			_speedHook = Service.GameInteropProvider.HookFromAddress<SpeedDelegate>(speedAddress, SpeedDetour);
			_speedHook.Enable();
			if (!_speedHook.IsEnabled)
			{
				failure = "movement-speed-hook-not-enabled";
				CleanupHook();
				return false;
			}
			return true;
		}
		catch (Exception ex)
		{
			failure = ex.GetType().Name + ": " + ex.Message;
			CleanupHook();
			return false;
		}
	}

	public void SetPermission(Func<bool>? permission)
	{
		bool enabled = permission != null;
		if (enabled && !_diagnosticsEnabled)
		{
			DetourCount = 0;
			LastDetourLogAtUtc = DateTime.MinValue;
		}
		_diagnosticsEnabled = enabled;
		_permission = permission;
	}

	public void SetSpeedIncrease(float increase)
	{
		_speedIncrease = float.IsFinite(increase) ? Math.Clamp(increase, 0f, 5f) : 0.70f;
	}

	public void SetObjectToken(MovementObjectToken? token)
	{
		_objectToken = token;
	}

	private unsafe float SpeedDetour(long a1)
	{
		Hook<SpeedDelegate>? hook = _speedHook;
		if (hook == null)
		{
			return 0f;
		}
		if (_disposed)
		{
			return InvokeSpeedOnce(hook, a1);
		}
		bool localRepresentation = IsCurrentLocalPointer(a1);
		bool guarded = ShouldGuardMovement();
		bool allowed = false;
		if (localRepresentation && !guarded)
		{
			try
			{
				allowed = _permission?.Invoke() == true;
			}
			catch
			{
				allowed = false;
			}
		}
		float original;
		try
		{
			original = hook.Original(a1);
		}
		catch
		{
			return 0f;
		}
		float result = original;
		if (localRepresentation && !guarded && allowed)
		{
			try
			{
				result = original + _speedIncrease;
			}
			catch
			{
				result = original;
			}
		}
		if (_diagnosticsEnabled)
		{
			MovementDetourDiagnosticState diagnosticState = !localRepresentation
				? MovementDetourDiagnosticState.NonLocal
				: (guarded ? MovementDetourDiagnosticState.Guarded : (allowed ? MovementDetourDiagnosticState.Applied : MovementDetourDiagnosticState.PermissionDenied));
			LogDetourDiagnostic(diagnosticState, localRepresentation, guarded, allowed, original, result);
		}
		return result;
	}

	private void LogDetourDiagnostic(MovementDetourDiagnosticState diagnosticState, bool localRepresentation, bool guarded, bool allowed, float original, float result)
	{
		DetourCount++;
		DateTime now = DateTime.UtcNow;
		if (!ShouldEmitDetourDiagnostic(DetourCount, LastDetourLogAtUtc, diagnosticState, now))
		{
			return;
		}
		LastDetourLogAtUtc = now;
		string message = $"[MovementSpeed] detour hook={_hookId} count={DetourCount} state={diagnosticState} localRepresentation={localRepresentation} guard={guarded} permission={allowed} increase={_speedIncrease:F2} original={original:F3} result={result:F3}";
		SafeLog(() => Service.Log?.Info(message));
	}

	internal static void SafeLog(Action? logAction)
	{
		try
		{
			logAction?.Invoke();
		}
		catch
		{
		}
	}

	private static unsafe float InvokeSpeedOnce(Hook<SpeedDelegate> hook, long a1)
	{
		try
		{
			return hook.Original(a1);
		}
		catch
		{
			return 0f;
		}
	}

	private bool IsCurrentLocalPointer(long a1)
	{
		MovementObjectToken? token = _objectToken;
		if (!token.HasValue)
		{
			return false;
		}
		try
		{
			IPlayerCharacter? localPlayer = Service.LocalPlayer;
			if (localPlayer == null
				|| (long)localPlayer.Address != token.Value.Address
				|| (ulong)localPlayer.GameObjectId != token.Value.GameObjectId)
			{
				return false;
			}
			return IsConfirmedRepresentationPointer(a1, (long)localPlayer.Address, RepresentationContainerOffset);
		}
		catch
		{
			return false;
		}
	}

	internal static bool IsConfirmedLocalPlayer(long actorPointer, long localPlayerPointer)
	{
		return actorPointer != 0L && localPlayerPointer != 0L && actorPointer == localPlayerPointer;
	}

	internal static bool IsConfirmedRepresentationPointer(long representationPointer, long localCharacterPointer, int representationOffset)
	{
		return representationPointer != 0L
			&& localCharacterPointer != 0L
			&& representationOffset > 0
			&& representationPointer == localCharacterPointer + representationOffset;
	}

	internal static bool ShouldEmitDetourDiagnostic(int count, DateTime lastAtUtc, MovementDetourDiagnosticState state, DateTime now)
	{
		_ = state;
		if (count <= 3 || lastAtUtc == DateTime.MinValue)
		{
			return true;
		}
		return now - lastAtUtc >= TimeSpan.FromSeconds(5.0);
	}

	internal static bool IsMovementGuardStatus(uint statusId)
	{
		return MovementGuardStatuses.Contains(statusId);
	}

	private static bool ShouldGuardMovement()
	{
		try
		{
			IPlayerCharacter? localPlayer = Service.LocalPlayer;
			if (localPlayer == null)
			{
				return true;
			}
			foreach (var status in localPlayer.StatusList)
			{
				if (MovementGuardStatuses.Contains(status.StatusId))
				{
					return true;
				}
			}
			return false;
		}
		catch
		{
			return true;
		}
	}

	private void CleanupHook()
	{
		try
		{
			_speedHook?.Disable();
		}
		catch
		{
		}
		try
		{
			_speedHook?.Dispose();
		}
		catch
		{
		}
		_speedHook = null;
	}

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}
		_disposed = true;
		_permission = null;
		_objectToken = null;
		CleanupHook();
	}
}
