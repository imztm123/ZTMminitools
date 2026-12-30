#nullable enable
using System;
using System.Numerics;

namespace DeepDungeon.Fsd.Dalamud.moveHelper;

internal enum RouteState { Idle, Planning, Moving, Failed }

internal interface ITerminalGround
{
    Vector3? Nearest(Vector3 point, float horizontal, float vertical);
}

internal interface IRouteDriver
{
	string Name { get; }
	bool Ready { get; }
	bool Busy { get; }
	bool Start(Vector3 destination, bool fly);
	RouteState Poll(out int remaining);
	bool Stop();
}

// Framework thread only. A route stays with the original driver until stopped or completed.
internal sealed class NavigationRouter(IRouteDriver navex, IRouteDriver mesh, IRouteDriver direct,
	Func<long> clock, Action<string> log)
{
	private IRouteDriver? _owner;
	private long _retryNavex, _retryMesh, _nextPoll, _started;
	private Vector3 _target;
	private bool _fly;
	private bool _stopping;
    private bool _projectedOnly;
    private IRouteDriver? _lastFailedMesh;

    // Entrance and terminal routes use one mesh for both projection and movement.
    // After a rejection, try the other mesh first on the next fresh sample.
    internal (IRouteDriver? First, IRouteDriver? Second) MeshDrivers()
    {
        if (_owner != null) return (_owner == direct ? null : _owner, null);
        var a = Available(navex) ? navex : null;
        var b = Available(mesh) ? mesh : null;
        return _lastFailedMesh == navex ? (b, a) : (a, b);
    }
	// A token belongs to a logical request, including its fallback attempts.
	internal long RequestId { get; private set; }
	// Idle clears the router owner before some Navex versions drop the
	// plan id. Only Navex has a token-checked release; never stop mesh here.
	internal void ReleaseIdlePlan(long request, IRouteDriver? driver)
	{
		if (request == 0 || request != RequestId || _owner != null || driver != navex) return;
		try { if (navex.Busy) navex.Stop(); }
		catch (Exception ex) { log($"Navex idle release: {ex.Message}"); }
	}

	internal void Cancel(long id)
	{
		if (id != 0 && id == RequestId) Stop();
	}

	internal int Remaining { get; private set; }
	internal RouteState State { get; private set; }
	internal bool Active => _owner != null;
	internal IRouteDriver PreferredDriver => _owner ?? (Available(navex) ? navex : Available(mesh) ? mesh : direct);
	internal string Preferred => PreferredDriver.Name;
	internal bool RetryingNavex => _owner == null && clock() < _retryNavex;
	internal bool ExternalReady => PreferredDriver != direct;

	private bool Available(IRouteDriver driver)
	{
		if (clock() < (driver == navex ? _retryNavex : _retryMesh)) return false;
		try { return driver.Ready; } catch { return false; }
	}

	private void BackOff(IRouteDriver driver)
	{
        if (_projectedOnly) { _lastFailedMesh = driver; return; }
		if (driver == navex) _retryNavex = clock() + 10000;
		else if (driver == mesh) _retryMesh = clock() + 10000;
		log($"{driver.Name} 寻路失败，暂时跳过该引擎");
	}

	internal bool Start(Vector3 target, bool fly) => StartCore(target, fly, null);

    internal bool StartProjected(Vector3 target, IRouteDriver provider, bool fly = false)
        => (provider == navex || provider == mesh) && StartCore(target, fly, provider);

    private bool StartCore(Vector3 target, bool fly, IRouteDriver? provider)
	{
		if (!float.IsFinite(target.X) || !float.IsFinite(target.Y) || !float.IsFinite(target.Z)) return false;
		if (!Stop() || ForeignBusy()) return false;
		RequestId++;
		_target = target;
		_fly = fly;
        _projectedOnly = provider != null;
        if (provider != null) return Dispatch(provider);
		return Dispatch(navex) || (!ForeignBusy() && Dispatch(mesh)) || (!fly && !ForeignBusy() && Dispatch(direct));
	}

	internal bool ForeignBusy()
	{
		try { return navex.Busy || mesh.Busy; }
		catch { return true; }
	}

	private bool Dispatch(IRouteDriver driver)
	{
		if (driver != direct && !Available(driver)) return false;
		try
		{
			if (driver.Start(_target, _fly))
			{
				_owner = driver;
                _lastFailedMesh = null;
				_started = clock();
				_nextPoll = _started;
				State = driver == direct ? RouteState.Moving : RouteState.Planning;
				log($"使用 {driver.Name} 前往 {_target:F1}");
				return true;
			}
		}
		catch { }
		if (driver != direct) BackOff(driver);
		return false;
	}

	internal void Tick()
	{
		var driver = _owner;
		if (driver == null) return;
		long now = clock();
		if (_stopping) { Stop(); return; }
		if (driver != direct && now < _nextPoll) return;
		_nextPoll = now + 150;
		RouteState state;
		try
		{
			state = driver.Poll(out int remaining);
			Remaining = Math.Max(0, remaining);
		}
		catch { state = RouteState.Failed; }
		if (state == RouteState.Planning && now - _started >= 12000) state = RouteState.Failed;
		if (state == RouteState.Moving) _started = now;
		if (state is RouteState.Planning or RouteState.Moving) { State = state; return; }
		if (state == RouteState.Idle) { Clear(); return; }
		if (driver != direct) BackOff(driver);
		if (!Stop() || _projectedOnly || driver == direct || ForeignBusy()) return;
		if (driver == navex && Dispatch(mesh)) return;
		if (!_fly && !ForeignBusy()) Dispatch(direct);
	}

	private void Clear()
	{
		_owner = null;
		_stopping = false;
		State = RouteState.Idle;
		Remaining = 0;
	}

	internal bool Stop()
	{
		if (_owner == null) return true;
		_stopping = true;
		try
		{
			if (!_owner.Stop()) return false;
		}
		catch { return false; }
		Clear();
		return true;
	}

	internal void Reset()
	{
		Stop();
		_retryNavex = _retryMesh = 0;
        _lastFailedMesh = null;
	}
}
