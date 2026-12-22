using System;
using System.Diagnostics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace DeepDungeon.Fsd.Dalamud.Actions;

internal interface IAntiKnockbackHook : IDisposable
{
	bool IsAvailable { get; }

	bool TryInitialize(out string failure);

	void SetPermission(Func<bool>? permission);
}

internal sealed class AntiKnockbackHook : IAntiKnockbackHook
{
	private const string AntiKnockAddress = "48 ?? ?? 57 48 ?? ?? ?? ?? ?? ?? 0f 29 70 ?? 0f ?? ??";

	private unsafe delegate long AntiKnockDelegate(long actor_ptr, float angle, float dis, float knock_time, byte a5, long a6);

	private Hook<AntiKnockDelegate>? _hook;

	private Func<bool>? _permission;

	private bool _disposed;

	private static readonly long DiagnosticIntervalTicks = 5L * Stopwatch.Frequency;

	private long _lastNonLocalLog;

	private long _lastInterceptLog;

	private long _lastPermissionFalseLog;

	public bool IsAvailable => _hook != null && _hook.IsEnabled;

	public unsafe bool TryInitialize(out string failure)
	{
		failure = string.Empty;
		if (_disposed)
		{
			failure = "hook-disposed";
			return false;
		}
		if (_hook != null)
		{
			return true;
		}
		try
		{
			nint address = Service.Scanner.ScanText(AntiKnockAddress);
			if (address == IntPtr.Zero)
			{
				failure = "anti-knock-signature-not-found";
				return false;
			}
			_hook = Service.GameInteropProvider.HookFromAddress<AntiKnockDelegate>(address, Detour);
			_hook.Enable();
			if (_hook.IsEnabled)
			{
				return true;
			}
			failure = "anti-knock-hook-not-enabled";
			_hook.Dispose();
			_hook = null;
			return false;
		}
		catch (Exception ex)
		{
			failure = ex.GetType().Name + ": " + ex.Message;
			_hook?.Dispose();
			_hook = null;
			return false;
		}
	}

	public void SetPermission(Func<bool>? permission)
	{
		_permission = permission;
	}

	private unsafe long Detour(long actor_ptr, float angle, float dis, float knock_time, byte a5, long a6)
	{
		Hook<AntiKnockDelegate>? hook = _hook;
		if (hook == null)
		{
			return 0L;
		}
		bool localPlayerMatches = IsLocalPlayer(actor_ptr, out long localPlayerPointer);
		if (!localPlayerMatches)
		{
			long delta = actor_ptr - localPlayerPointer;
			LogThrottled(ref _lastNonLocalLog, $"non-local actor=0x{actor_ptr:X} local=0x{localPlayerPointer:X} delta={delta}");
		}
		return ExecuteWithSingleFallback(
			localPlayerMatches,
			_permission,
			() => hook.Original(actor_ptr, angle, dis, knock_time, a5, a6),
			() => hook.Original(actor_ptr, angle, 0f, 0f, a5, a6),
			ReportError,
			allowed => ReportPermissionDecision(allowed, dis, knock_time));
	}

	private void ReportPermissionDecision(bool allowed, float dis, float knock_time)
	{
		if (allowed)
		{
			LogThrottled(ref _lastInterceptLog, $"intercept local-player original dis={dis} knock_time={knock_time} -> 0/0");
		}
		else
		{
			LogThrottled(ref _lastPermissionFalseLog, $"local-player permission=false passthrough dis={dis} knock_time={knock_time}");
		}
	}

	private void LogThrottled(ref long lastLogTimestamp, string message)
	{
		long now = Stopwatch.GetTimestamp();
		if (lastLogTimestamp != 0L && now - lastLogTimestamp < DiagnosticIntervalTicks)
		{
			return;
		}
		lastLogTimestamp = now;
		ReportSafely(ReportError, "diagnostic: " + message);
	}

	internal static long ExecuteWithSingleFallback(bool localPlayerMatches, Func<bool>? permission, Func<long> original, Func<long> immune, Action<string>? reportError, Action<bool>? onPermission = null)
	{
		if (!localPlayerMatches)
		{
			return InvokeOnce(original, reportError);
		}
		bool allowed = false;
		try
		{
			allowed = permission?.Invoke() == true;
		}
		catch (Exception ex)
		{
			ReportSafely(reportError, "permission: " + ex.GetType().Name + ": " + ex.Message);
			return InvokeOnce(original, reportError);
		}
		NotifyPermission(onPermission, allowed);
		return InvokeOnce(allowed ? immune : original, reportError);
	}

	private static void NotifyPermission(Action<bool>? onPermission, bool allowed)
	{
		try
		{
			onPermission?.Invoke(allowed);
		}
		catch
		{
		}
	}

	private static long InvokeOnce(Func<long> invocation, Action<string>? reportError)
	{
		try
		{
			return invocation();
		}
		catch (Exception ex)
		{
			ReportSafely(reportError, "execute: " + ex.GetType().Name + ": " + ex.Message);
			return 0L;
		}
	}

	private static void ReportSafely(Action<string>? reportError, string message)
	{
		try
		{
			reportError?.Invoke(message);
		}
		catch
		{
		}
	}

	private static void ReportError(string message)
	{
		try
		{
			if (Service.Log != null)
			{
				Service.Log.Debug("[AntiKnockback] " + message);
			}
		}
		catch
		{
		}
	}

	internal static bool IsConfirmedLocalPlayer(long actorPointer, long localPlayerPointer)
	{
		return actorPointer != 0L && localPlayerPointer != 0L && actorPointer == localPlayerPointer;
	}

	private static bool IsLocalPlayer(long actorPointer, out long localPlayerPointer)
	{
		localPlayerPointer = 0L;
		try
		{
			IPlayerCharacter? localPlayer = Service.LocalPlayer;
			if (localPlayer == null)
			{
				return false;
			}
			localPlayerPointer = (long)localPlayer.Address;
			return IsConfirmedLocalPlayer(actorPointer, localPlayerPointer);
		}
		catch
		{
			return false;
		}
	}

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}
		_disposed = true;
		_permission = null;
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
}
