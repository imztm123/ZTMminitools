using System;
using DeepDungeon.Fsd.Dalamud.Actions;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

internal sealed class AntiKnockbackController : IDisposable
{
	private static readonly object OwnershipLock = new object();

	private static AntiKnockbackController? _owner;

	private readonly FsdSettings _configuration;

	private readonly DeepDungeonScopeConsumer _scopeConsumer;

	private readonly Func<IAntiKnockbackHook> _hookFactory;

	private readonly Func<bool> _canApply;

	private IAntiKnockbackHook? _hook;

	private bool _ownsGlobal;

	private bool _superseded;

	private bool _disposed;

	private bool _scopeAllowed;

	private string _lastLogKey = string.Empty;

	private string? _unavailableReason;

	private int _logCount;

	public bool IsUnavailable => _unavailableReason != null;

	internal int LogCount => _logCount;

	public string? UnavailableReason => _unavailableReason;

	public bool IsReady => _hook != null && _hook.IsAvailable;

	public bool IsScopeAllowed => _scopeAllowed;

	public bool IsOperationalOwner => _ownsGlobal && !_disposed && !_superseded;

	public AntiKnockbackController(FsdSettings configuration, DeepDungeonScopeService scopeService, Func<IAntiKnockbackHook>? hookFactory = null)
	{
		_configuration = configuration;
		_scopeConsumer = scopeService.AcquireConsumer(nameof(AntiKnockbackController));
		_hookFactory = hookFactory ?? (() => new AntiKnockbackHook());
		_canApply = CanApply;
		lock (OwnershipLock)
		{
			if (_owner == null || _owner._disposed)
			{
				_owner = this;
				_ownsGlobal = true;
			}
			else
			{
				_superseded = true;
			}
		}
	}

	public void Update(in DeepDungeonStateSnapshot state)
	{
		if (_disposed || !EnsureOwnership())
		{
			return;
		}
		if (!_configuration.UseAntiKnockback() || (IsUnavailable && !_configuration.ActiveMovement().AntiKnockback))
		{
			_scopeAllowed = false;
			_hook?.SetPermission(null);
			LogState("disabled");
			return;
		}
		if (_hook == null)
		{
			IAntiKnockbackHook hook;
			try
			{
				hook = _hookFactory();
			}
			catch (Exception ex)
			{
				FailUnavailable(ex.GetType().Name + ": " + ex.Message);
				return;
			}
			if (!hook.TryInitialize(out string failure))
			{
				hook.Dispose();
				FailUnavailable(failure);
				return;
			}
			_hook = hook;
			_unavailableReason = null;
			LogState("initialized");
		}
		_hook.SetPermission(_canApply);
		bool allowed = _scopeConsumer.TryEvaluate(in state, out _, out string scopeReason);
		if (allowed)
		{
			if (!_scopeAllowed)
			{
				LogState("scope-restored");
			}
			_scopeAllowed = true;
			LogState("enabled");
		}
		else
		{
			if (_scopeAllowed)
			{
				LogState("scope-paused", scopeReason);
			}
			_scopeAllowed = false;
		}
	}

	private bool CanApply()
	{
		if (_disposed || _superseded || (!_configuration.UseAntiKnockback() || (IsUnavailable && !_configuration.ActiveMovement().AntiKnockback)))
		{
			return false;
		}
		return _scopeConsumer.TryEvaluateCurrent(out _, out _);
	}

	private bool EnsureOwnership()
	{
		if (_ownsGlobal && !_disposed)
		{
			return true;
		}
		lock (OwnershipLock)
		{
			if (_owner == null || _owner._disposed)
			{
				_owner = this;
				_ownsGlobal = true;
				_superseded = false;
				return true;
			}
			return false;
		}
	}

	private void FailUnavailable(string reason)
	{
		_unavailableReason = reason;
		if (!_configuration.ActiveMovement().AntiKnockback) return;
		_configuration.ActiveMovement().AntiKnockback = false;
		try
		{
			_configuration.Save();
		}
		catch
		{
		}
		LogState("unavailable", reason);
	}

	private void LogState(string state, string? detail = null)
	{
		string key = state + "|" + detail;
		if (string.Equals(_lastLogKey, key, StringComparison.Ordinal))
		{
			return;
		}
		_lastLogKey = key;
		_logCount++;
		try
		{
			if (Service.Log != null)
			{
				Service.Log.Info(detail == null ? "[AntiKnockback] " + state : $"[AntiKnockback] {state} reason={detail}");
			}
		}
		catch
		{
		}
	}

	public void ReportException(Exception exception, string source)
	{
		if (_disposed)
		{
			return;
		}
		try
		{
			if (Service.Log != null)
			{
				Service.Log.Warning($"[AntiKnockback] {source} error: {exception.GetType().Name}: {exception.Message}");
			}
		}
		catch
		{
		}
	}

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}
		_disposed = true;
		if (_ownsGlobal)
		{
			lock (OwnershipLock)
			{
				if (ReferenceEquals(_owner, this))
				{
					_owner = null;
				}
			}
		}
		try
		{
			_hook?.Dispose();
		}
		catch
		{
		}
		_hook = null;
		_scopeConsumer.Dispose();
		LogState("disposed");
	}
}
