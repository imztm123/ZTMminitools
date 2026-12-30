using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Objects.SubKinds;
using DeepDungeon.Fsd.Dalamud.Actions;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

internal sealed class MovementSpeedController : IDisposable
{
	private static readonly object OwnershipLock = new object();

	private static MovementSpeedController? _owner;

	private readonly FsdSettings _configuration;

	private readonly DeepDungeonScopeConsumer _scopeConsumer;

	private readonly DeepDungeonScopeService _scopeService;

	private readonly Func<IMovementSpeedHook> _hookFactory;

	private readonly Func<bool> _canApply;

	private readonly MovementObjectIdentityTracker _identityTracker = new MovementObjectIdentityTracker();

	private IMovementSpeedHook? _hook;

	private bool _ownsGlobal;

	private bool _superseded;

	private bool _disposed;

	private bool _scopeAllowed;

	private float _lastSpeedIncrease = float.NaN;

	private readonly Dictionary<string, string> _lastLogKeys = new Dictionary<string, string>();

	private int _logCount;

	private string? _unavailableReason;

	public bool IsUnavailable => _unavailableReason != null;

	public string? UnavailableReason => _unavailableReason;

	public bool IsReady => _hook != null && _hook.IsAvailable;

	public bool IsScopeAllowed => _scopeAllowed;

	public bool IsOperationalOwner => _ownsGlobal && !_disposed && !_superseded;

	internal int LogCount => _logCount;

	public MovementSpeedController(FsdSettings configuration, DeepDungeonScopeService scopeService, Func<IMovementSpeedHook>? hookFactory = null)
	{
		_configuration = configuration;
		_scopeService = scopeService;
		_scopeConsumer = scopeService.AcquireConsumer(nameof(MovementSpeedController), allowResultTravel: true);
		_hookFactory = hookFactory ?? (() => new MovementSpeedHook());
		_canApply = CanApply;
		lock (OwnershipLock)
		{
			if (_owner == null || _owner._disposed)
			{
				_owner = this;
				_ownsGlobal = true;
				LogState("owner-acquired");
			}
			else
			{
				_superseded = true;
				LogState("owner-superseded");
			}
		}
		LogState("config-read", $"enabled={_configuration.ActiveMovement().MovementSpeedEnabled} increase={FsdSettings.NormalizeMovementSpeedIncrease(_configuration.ActiveMovement().MovementSpeedIncrease):F2}");
	}

	public void Update(in DeepDungeonStateSnapshot state, bool suppressBonus = false)
	{
		if (_disposed || !EnsureOwnership())
		{
			return;
		}
		MovementObjectToken? token = ObserveLocalObject();
		_hook?.SetObjectToken(token);
		if (!_configuration.ActiveMovement().MovementSpeedEnabled)
		{
			_scopeAllowed = false;
			_hook?.SetPermission(null);
			LogState("disabled");
			return;
		}
		if (_hook == null)
		{
			IMovementSpeedHook hook;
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
			_lastSpeedIncrease = float.NaN;
			LogState("initialized");
			LogState("hook-ready", _hook.IsAvailable.ToString());
		}
		float speedIncrease = suppressBonus ? 0f : FsdSettings.NormalizeMovementSpeedIncrease(_configuration.ActiveMovement().MovementSpeedIncrease);
		if (!speedIncrease.Equals(_lastSpeedIncrease))
		{
			_lastSpeedIncrease = speedIncrease;
			_hook.SetSpeedIncrease(speedIncrease);
			LogState("value-changed", speedIncrease.ToString("F2"));
		}
		bool allowed = _scopeConsumer.TryEvaluate(in state, out _, out string scopeReason);
		if (allowed && !suppressBonus)
		{
			_hook.SetPermission(_canApply);
			if (!_scopeAllowed)
			{
				LogState("scope-restored");
			}
			_scopeAllowed = true;
			LogState("scope-allowed");
		}
		else
		{
			_hook.SetPermission(null);
			LogState("scope-paused", scopeReason);
			_scopeAllowed = false;
		}
	}

	private bool CanApply()
	{
		if (_disposed || _superseded || !_configuration.ActiveMovement().MovementSpeedEnabled)
		{
			return false;
		}
		if (BossKiteSpeedPauseBridge.IsPaused)
		{
			return false;
		}
		return _scopeConsumer.TryEvaluateCurrent(out _, out _);
	}

	private MovementObjectToken? ObserveLocalObject()
	{
		try
		{
			IPlayerCharacter? localPlayer = Service.LocalPlayer;
			if (localPlayer == null)
			{
				return _identityTracker.Observe(0L, 0UL, present: false);
			}
			return _identityTracker.Observe((long)localPlayer.Address, (ulong)localPlayer.GameObjectId, present: true, _scopeService.SessionGeneration);
		}
		catch
		{
			return _identityTracker.Observe(0L, 0UL, present: false);
		}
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
		_configuration.ActiveMovement().MovementSpeedEnabled = false;
		try
		{
			_configuration.Save();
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
		LogState("unavailable", reason);
	}

	private void LogState(string state, string? detail = null, string category = "MovementSpeed")
	{
		string key = category + "|" + state + "|" + detail;
		if (_lastLogKeys.TryGetValue(category, out string? lastKey) && string.Equals(lastKey, key, StringComparison.Ordinal))
		{
			return;
		}
		_lastLogKeys[category] = key;
		_logCount++;
		try
		{
			if (Service.Log != null)
			{
				Service.Log.Info(detail == null ? "[" + category + "] " + state : "[" + category + "] " + state + " value=" + detail);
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
				Service.Log.Warning("[MovementSpeed] " + source + " error: " + exception.GetType().Name + ": " + exception.Message);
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
			_hook?.SetObjectToken(ObserveLocalObject());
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
		_scopeConsumer.Dispose();
		LogState("disposed");
	}
}
