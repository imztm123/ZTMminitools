using System;
using System.Collections.Generic;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud;

internal sealed class DeepDungeonScopeService : IDisposable
{
	private readonly object _sync = new object();

	private readonly DeepDungeonScopeGate _gate;

	private readonly HashSet<DeepDungeonScopeConsumer> _consumers = new HashSet<DeepDungeonScopeConsumer>();

	private readonly IDeepDungeonScopeEvents? _events;

	private readonly bool _ownsEvents;

	private bool _eventsBound;

	private bool _disposed;

	private long _sessionGeneration;

	// Published on the framework thread. Packet callbacks only read this flag;
	// they must not walk the duty controller or mutate shared authorization.
	private volatile bool _heightOffsetAllowed;
	internal bool HeightOffsetAllowed => _heightOffsetAllowed;

	internal void RefreshHeightPermission(in DeepDungeonStateSnapshot state)
	{
		_heightOffsetAllowed = !_disposed && state.IsValid && state.IsInDeepDungeonTerritory &&
			state.IsInDuty && !state.IsTransitioning && state.FloorKind is (DeepDungeonFloorKind.Mob or DeepDungeonFloorKind.Boss) &&
			_gate.TryEvaluate(in state, out _, out _);
	}

	internal int ConsumerCount
	{
		get
		{
			lock (_sync)
			{
				return _consumers.Count;
			}
		}
	}

	internal bool EventsBound => _eventsBound;

	internal bool HasEngineSnapshot => _gate.HasEngineSnapshot;

	internal long EngineSnapshotRevision => _gate.EngineSnapshotRevision;

	internal long SessionGeneration => _sessionGeneration;

	internal DeepDungeonScopeService(bool bindEvents = true, IDeepDungeonScopeEvents? events = null, IDeepDungeonLiveSnapshotSource? liveSource = null)
	{
		_gate = new DeepDungeonScopeGate(liveSource);
		if (bindEvents)
		{
			_events = events;
			if (_events == null && Service.ClientState != null)
			{
				_events = new ClientStateScopeEvents();
				_ownsEvents = true;
			}
			BindEvents();
		}
		else
		{
			_events = events;
		}
	}

	internal void BindEvents()
	{
		if (_disposed || _eventsBound || _events == null)
		{
			return;
		}
		_events.TerritoryChanged += OnTerritoryChanged;
		_events.Login += OnLogin;
		_events.Logout += OnLogout;
		_eventsBound = true;
	}

	internal DeepDungeonScopeConsumer AcquireConsumer(string name, bool allowResultTravel = false)
	{
		ArgumentNullException.ThrowIfNull(name, "name");
		lock (_sync)
		{
			if (_disposed)
			{
				return new DeepDungeonScopeConsumer(null, name);
			}
			DeepDungeonScopeConsumer consumer = new DeepDungeonScopeConsumer(this, name, allowResultTravel);
			_consumers.Add(consumer);
			return consumer;
		}
	}

	internal void ReleaseConsumer(DeepDungeonScopeConsumer consumer)
	{
		lock (_sync)
		{
			_consumers.Remove(consumer);
		}
	}

	internal void Update(in DeepDungeonStateSnapshot engineSnapshot)
	{
		if (_disposed)
		{
			return;
		}
		_gate.ObserveEngineSnapshot(in engineSnapshot);
	}

	internal bool TryEvaluate(in DeepDungeonStateSnapshot engineSnapshot, out DeepDungeonStateSnapshot liveSnapshot, out string reason, bool allowResultTravel = false)
	{
		if (_disposed)
		{
			liveSnapshot = default(DeepDungeonStateSnapshot);
			reason = "scope-service-disposed";
			return false;
		}
		return _gate.TryEvaluate(in engineSnapshot, out liveSnapshot, out reason, allowResultTravel);
	}

	internal bool TryEvaluateCurrent(out DeepDungeonStateSnapshot liveSnapshot, out string reason, bool allowResultTravel = false)
	{
		if (_disposed)
		{
			liveSnapshot = default(DeepDungeonStateSnapshot);
			reason = "scope-service-disposed";
			return false;
		}
		return _gate.TryEvaluateCurrent(out liveSnapshot, out reason, allowResultTravel);
	}

	internal bool TryAuthorizeManual(out DeepDungeonStateSnapshot liveSnapshot, out string reason, bool allowResultTravel = false)
	{
		if (_disposed)
		{
			liveSnapshot = default(DeepDungeonStateSnapshot);
			reason = "scope-service-disposed";
			return false;
		}
		return _gate.TryAuthorizeManual(out liveSnapshot, out reason, allowResultTravel);
	}

	internal void Invalidate(string reason)
	{
		if (!_disposed)
		{
			_heightOffsetAllowed = false;
			_sessionGeneration++;
			_gate.Invalidate(reason);
		}
	}

	internal void NoteSessionEvent()
	{
		if (!_disposed)
		{
			_gate.NoteSessionEvent();
		}
	}

	internal bool EvaluateReadOnlyForTests(in DeepDungeonStateSnapshot engineSnapshot, in DeepDungeonStateSnapshot liveSnapshot, uint territoryId, out string reason)
	{
		if (_disposed)
		{
			reason = "scope-service-disposed";
			return false;
		}
		return _gate.EvaluateReadOnly(in engineSnapshot, in liveSnapshot, territoryId, out reason);
	}

	internal bool IsInvalidated => _gate.IsInvalidated;

	private void OnTerritoryChanged(uint territoryId)
	{
		Invalidate("territory-changed");
		NoteSessionEvent();
	}

	private void OnLogin()
	{
		Invalidate("login");
		NoteSessionEvent();
	}

	private void OnLogout(int type, int code)
	{
		Invalidate("logout");
	}

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}
		_heightOffsetAllowed = false;
		_disposed = true;
		if (_eventsBound && _events != null)
		{
			_events.TerritoryChanged -= OnTerritoryChanged;
			_events.Login -= OnLogin;
			_events.Logout -= OnLogout;
			_eventsBound = false;
		}
		if (_ownsEvents && _events is IDisposable disposable)
		{
			disposable.Dispose();
		}
		lock (_sync)
		{
			_consumers.Clear();
		}
	}
}

internal sealed class DeepDungeonScopeConsumer : IDisposable
{
	private DeepDungeonScopeService? _service;

	internal string Name { get; }

	private readonly bool _allowResultTravel;
    internal DeepDungeonScopeConsumer(DeepDungeonScopeService? service, string name, bool allowResultTravel = false)
	{
		_service = service;
		Name = name;
        _allowResultTravel = allowResultTravel;
	}

	internal bool TryEvaluate(in DeepDungeonStateSnapshot engineSnapshot, out DeepDungeonStateSnapshot liveSnapshot, out string reason)
	{
		DeepDungeonScopeService? service = _service;
		if (service == null)
		{
			liveSnapshot = default(DeepDungeonStateSnapshot);
			reason = "scope-consumer-released";
			return false;
		}
		return service.TryEvaluate(in engineSnapshot, out liveSnapshot, out reason, _allowResultTravel);
	}

	internal bool TryEvaluateCurrent(out DeepDungeonStateSnapshot liveSnapshot, out string reason)
	{
		DeepDungeonScopeService? service = _service;
		if (service == null)
		{
			liveSnapshot = default(DeepDungeonStateSnapshot);
			reason = "scope-consumer-released";
			return false;
		}
		return service.TryEvaluateCurrent(out liveSnapshot, out reason, _allowResultTravel);
	}

	internal bool TryAuthorizeManual(out DeepDungeonStateSnapshot liveSnapshot, out string reason)
	{
		DeepDungeonScopeService? service = _service;
		if (service == null)
		{
			liveSnapshot = default(DeepDungeonStateSnapshot);
			reason = "scope-consumer-released";
			return false;
		}
		return service.TryAuthorizeManual(out liveSnapshot, out reason, _allowResultTravel);
	}



	public void Dispose()
	{
		DeepDungeonScopeService? service = _service;
		_service = null;
		service?.ReleaseConsumer(this);
	}
}
