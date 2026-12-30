using System;
using System.Collections.Generic;
using Dalamud.Hooking;

namespace DeepDungeon.Fsd.Dalamud.Actions;

internal interface IForceMovementHook : IDisposable
{
	bool IsAvailable { get; }

	bool TryInitialize(out string failure);

	void SetPermission(Func<bool>? permission);
}

internal sealed partial class ForceMovementHook : IForceMovementHook
{
	private const string MovePermissionAddress = "48 89 5C 24 ?? 48 89 6C 24 ?? 48 89 74 24 ?? 48 89 7C 24 ?? 41 54 41 56 41 57 48 83 EC ?? 33 DB 41 8B E9 48 39 1D";

	private static readonly HashSet<uint> AllowedIds = new HashSet<uint>
	{
		96u, 97u, 98u, 99u, 0x3E9u, 0x3EEu, 0x3EFu, 0x3F0u
	};

	private unsafe delegate long MovePermissionDelegate(long a1, uint a2, int a3, int a4);

	private Hook<MovePermissionDelegate>? _hook;

	private Func<bool>? _permission;

	private bool _diagnosticsEnabled;

	private bool _disposed;

	private int _detourCount;

	private DateTime _lastDetourLogAtUtc;

	public bool IsAvailable => _hook != null && _hook.IsEnabled;

	internal bool DiagnosticsEnabled => _diagnosticsEnabled;

	public unsafe bool TryInitialize(out string failure)
	{
		failure = string.Empty;
		if (_disposed)
		{
			failure = "force-movement-hook-disposed";
			return false;
		}
		if (_hook != null)
		{
			return true;
		}
        string stage="resolve";
		try
		{
			nint address = Service.Scanner.ScanText(MovePermissionAddress);
            TwTrace.Emit("tw-force-state",new {stage="signature",resolved=address!=0},"force-signature","resolved",true);
			if (address == IntPtr.Zero)
			{
				failure = "force-movement-signature-not-found";
				CleanupHook();
				return false;
			}
			stage="install";
            _hook = Service.GameInteropProvider.HookFromAddress<MovePermissionDelegate>(address, MovePermissionDetour);
			stage="enable";
            _hook.Enable();
			TwTrace.Emit("tw-force-state",new {stage="hook",installed=true,enabled=_hook.IsEnabled},"force-install","installed",true);
            if (!_hook.IsEnabled)
			{
				failure = "force-movement-hook-not-enabled";
				CleanupHook();
				return false;
			}
			return true;
		}
		catch (Exception ex)
		{
			TwTrace.Emit("tw-force-state",new {stage="initialization-failed",operation=stage,resolved=stage!="resolve",installed=_hook!=null,
                error=ex.GetType().Name},"force-failed",ex.GetType().Name,true);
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
			_detourCount = 0;
			_lastDetourLogAtUtc = DateTime.MinValue;
		}
		_diagnosticsEnabled = enabled;
		_permission = permission;
	}

	private unsafe long MovePermissionDetour(long a1, uint a2, int a3, int a4)
	{
		Hook<MovePermissionDelegate>? hook = _hook;
		if (hook == null)
		{
			return 0L;
		}
		if (!AllowedIds.Contains(a2))
		{
			long passthroughResult;
			try
			{
				passthroughResult = hook.Original(a1, a2, a3, a4);
			}
			catch
			{
				return 0L;
			}
			LogDetour(applied: false, a2);
			return passthroughResult;
		}
		bool allowed = false;
		try
		{
			allowed = _permission?.Invoke() == true;
		}
		catch
		{
			allowed = false;
		}
		if (allowed)
		{
			LogDetour(applied: true, a2);
			return 1L;
		}
		long result;
		try
		{
			result = hook.Original(a1, a2, a3, a4);
		}
		catch
		{
			return 0L;
		}
		LogDetour(applied: false, a2);
		return result;
	}

	partial void ObservePermission(bool applied,uint action);

    private void LogDetour(bool applied, uint a2)
    {
        ObservePermission(applied,a2);
		if (!_diagnosticsEnabled)
		{
			return;
		}
		_detourCount++;
		DateTime now = DateTime.UtcNow;
		if (!ShouldEmitDetourDiagnostic(_detourCount, _lastDetourLogAtUtc, now))
		{
			return;
		}
		_lastDetourLogAtUtc = now;
		string message = $"[ForceMovement] detour count={_detourCount} applied={applied} id={a2}";
		SafeLog(() => Service.Log?.Info(message));
	}

	internal static bool ShouldEmitDetourDiagnostic(int count, DateTime lastAtUtc, DateTime now)
	{
		if (count <= 3 || lastAtUtc == DateTime.MinValue)
		{
			return true;
		}
		return now - lastAtUtc >= TimeSpan.FromSeconds(5.0);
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

	private void CleanupHook()
	{
		try
		{
			_hook?.Disable();
		}
		catch
		{
		}
		try
		{
			_hook?.Dispose();
		}
		catch
		{
		}
		_hook = null;
	}

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}
		_disposed = true;
		_diagnosticsEnabled = false;
		_permission = null;
		CleanupHook();
	}
}
