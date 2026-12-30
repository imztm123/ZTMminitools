#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Dalamud.Utilities;
using PlanInfo = (int State, int PathStatus, int Step, int Total, int Action, System.Numerics.Vector3? Destination, System.Collections.Generic.List<System.Numerics.Vector3> Points);

namespace DeepDungeon.Fsd.Dalamud.moveHelper;

internal enum NavexState { Absent, GroundLoading, MissingIpc, IpcError, Ready }

internal readonly record struct NavexProbe(NavexState State, string Detail = "")
{
	internal bool Ready => State == NavexState.Ready;

	// The installed-plugin list can lag a reload. A vnavmesh-only installation may
	// also provide the Navex namespace, so leave that case to the mesh driver.
	internal static NavexProbe Evaluate(bool listed, bool meshOnly, bool? ground, bool move,
		bool current, bool info, bool release, bool cancel)
	{
		if (meshOnly || (!listed && ground == null)) return new(NavexState.Absent);
		if (ground == null) return new(NavexState.MissingIpc, "Nav.IsGroundReady");
		if (!move) return new(NavexState.MissingIpc, "Move.To");
		if (!current) return new(NavexState.MissingIpc, "Move.CurrentPlanID");
		if (!info) return new(NavexState.MissingIpc, "Plan.GetInfo");
		if (!release && !cancel) return new(NavexState.MissingIpc, "Plan.Release / Plan.Cancel");
		return new(ground.Value ? NavexState.Ready : NavexState.GroundLoading);
	}

	internal string Message => State switch
	{
		NavexState.MissingIpc => L10n.Text(
			$"Navex 已加载，但缺少接口 {Detail}。若刚切换导航插件，请只启用 Navex 并重启游戏。",
			$"Navex loaded but {Detail} is missing. After switching providers, enable only Navex and restart the game."),
		NavexState.GroundLoading => L10n.Text("Navex 地面网格尚未就绪。", "Navex ground mesh is not ready."),
		NavexState.IpcError => L10n.Text($"Navex 接口调用失败（{Detail}）。", $"Navex IPC failed ({Detail})."),
		_ => ""
	};
}

// Navex 1.0.5.0 PluginIPC: Move.To returns a plan handle, not a success flag.
internal enum FlightMesh { Unavailable, Loading, Ready }

internal interface IFlightRouteDriver
{
    FlightMesh FlightAvailability { get; }
}

internal sealed class NavexDriver : IRouteDriver, ITerminalGround, IFlightRouteDriver
{
	private ulong _plan;
	internal object? LastProbe { get; private set; }
	private long _checkAt;
	private bool _listed, _meshOnly;
	public string Name => "Navex";
	private static global::Dalamud.Plugin.IDalamudPluginInterface Api => Service.PluginInterface;

	private void RefreshProviders()
	{
		long now = Environment.TickCount64;
		if (now < _checkAt) return;
		_checkAt = now + 1000;
		bool mesh = false, navex = false;
		foreach (var plugin in Api.InstalledPlugins)
		{
			if (!plugin.IsLoaded) continue;
			if (string.Equals(plugin.InternalName, "Navex", StringComparison.OrdinalIgnoreCase)) navex = true;
			if (string.Equals(plugin.InternalName, "vnavmesh", StringComparison.OrdinalIgnoreCase)) mesh = true;
		}
		_listed = navex;
		_meshOnly = mesh && !navex;
	}

	private static ulong Current()
	{
		var channel = Api.GetIpcSubscriber<ulong>("Navex.Move.CurrentPlanID");
		return channel.HasFunction ? channel.InvokeFunc() : 0;
	}

	internal NavexProbe Probe()
	{
		try
		{
			RefreshProviders();
			if (_meshOnly) return new(NavexState.Absent);
			var ground = Api.GetIpcSubscriber<bool>("Navex.Nav.IsGroundReady");
			bool? ready = ground.HasFunction ? ground.InvokeFunc() : null;
			if (ready == null)
			{
				var all = Api.GetIpcSubscriber<bool>("Navex.Nav.IsReady");
				if (all.HasFunction && all.InvokeFunc()) ready = true;
			}
			if (!_listed && ready == null) return new(NavexState.Absent);
			return NavexProbe.Evaluate(_listed, _meshOnly, ready,
				Api.GetIpcSubscriber<Vector3, int, float, ulong>("Navex.Move.To").HasFunction,
				Api.GetIpcSubscriber<ulong>("Navex.Move.CurrentPlanID").HasFunction,
				Api.GetIpcSubscriber<ulong, PlanInfo>("Navex.Plan.GetInfo").HasFunction,
				Api.GetIpcSubscriber<ulong, object>("Navex.Plan.Release").HasAction,
				Api.GetIpcSubscriber<ulong, bool>("Navex.Plan.Cancel").HasFunction);
		}
		catch (Exception ex) { return new(NavexState.IpcError, ex.GetType().Name); }
	}

    internal static int NavigationMode(bool fly) => fly ? 2 : 1;

    internal static FlightMesh FlightState(bool? supported,bool? ready) =>
        supported!=true || ready==null ? FlightMesh.Unavailable :
        ready==true ? FlightMesh.Ready : FlightMesh.Loading;

    public FlightMesh FlightAvailability
    {
        get
        {
            try
            {
                var support=Api.GetIpcSubscriber<bool>("Navex.Nav.IsFlightSupported");
                var ready=Api.GetIpcSubscriber<bool>("Navex.Nav.IsFlightReady");
                return FlightState(support.HasFunction ? support.InvokeFunc() : null,
                    ready.HasFunction ? ready.InvokeFunc() : null);
            }
            catch { return FlightMesh.Unavailable; }
        }
    }

	public bool Ready => Probe().Ready;

	public bool Busy
	{
		get { try { RefreshProviders(); return !_meshOnly && Current() != 0; } catch { return false; } }
	}

	public bool Start(Vector3 destination, bool fly)
	{
		try
		{
            if(fly && FlightAvailability!=FlightMesh.Ready)return false;
            int mode=NavigationMode(fly);
            _plan = Api.GetIpcSubscriber<Vector3, int, float, ulong>("Navex.Move.To")
                .InvokeFunc(destination,mode,0.1f);
            LastProbe = new { planId = _plan, phase = "submitted",mode };
			return _plan != 0;
		}
		catch (Exception ex)
		{
			_plan = 0;
			try { Service.Log?.Debug("[DDH/Nav] Navex start IPC unavailable; falling back: " + ex.Message); } catch { }
			return false;
		}
	}

	internal static RouteState Interpret(int state) => state switch
	{
		1 or 2 => RouteState.Planning,
		3 or 4 => RouteState.Moving,
		8 or 9 => RouteState.Failed,
		_ => RouteState.Idle // arrival, cancel, manual input or map change
	};

	public RouteState Poll(out int remaining)
	{
		remaining = 0;
		try
		{
			var current = Current();
			LastProbe = new { planId = _plan, currentPlanId = current, phase = "replaced" };
			if (current != 0 && current != _plan) return RouteState.Idle;
			var info = Api.GetIpcSubscriber<ulong, PlanInfo>("Navex.Plan.GetInfo").InvokeFunc(_plan);
			LastProbe = new { planId = _plan, currentPlanId = current, info.State, info.PathStatus, info.Step, info.Total };
			var state = Interpret(info.State);
			if (current == 0 && state != RouteState.Failed) return RouteState.Idle;
			remaining = info.Total - info.Step;
			return state;
		}
		catch (Exception ex)
		{
			LastProbe = new { planId = _plan, pollError = ex.GetType().Name };
			try { Service.Log?.Debug("[DDH/Nav] Navex poll IPC unavailable; treating route as idle: " + ex.Message); } catch { }
			return RouteState.Idle;
		}
	}

	public bool Stop()
	{
		try
		{
			// Release only our plan. Unlike a global stop this cannot interrupt another plugin's route.
			if (_plan != 0 && Current() == _plan)
			{
				var release = Api.GetIpcSubscriber<ulong, object>("Navex.Plan.Release");
				if (release.HasAction) release.InvokeAction(_plan);
				else Api.GetIpcSubscriber<ulong, bool>("Navex.Plan.Cancel").InvokeFunc(_plan);
				if (Current() == _plan) return false;
			}
		}
		catch (Exception ex)
		{
			try { Service.Log?.Debug("[DDH/Nav] Navex stop IPC unavailable; clearing local plan: " + ex.Message); } catch { }
		}
		_plan = 0;
		return true;
	}

	internal Vector3? Nearest(Vector3 point) => Nearest(point, 0.25f, 4f);

    public Vector3? Nearest(Vector3 point, float horizontal, float vertical)
	{
		try
		{
			if (!Ready) return null;
			return Api.GetIpcSubscriber<Vector3, Vector3, Vector3?>("Navex.Query.Ground.NearestPoint")
				.InvokeFunc(point, new Vector3(horizontal, vertical, horizontal));
		}
		catch (Exception ex)
		{
			try { Service.Log?.Debug("[DDH/Nav] Navex ground query unavailable: " + ex.Message); } catch { }
			return null;
		}
	}
}

internal sealed class MeshDriver : IRouteDriver, ITerminalGround
{
    public Vector3? Nearest(Vector3 point, float horizontal, float vertical)
    {
        foreach (string channel in new[] { "vnavmesh.Query.Mesh.NearestPoint", "vnav.Query.Mesh.NearestPoint" })
        {
            var query = Service.PluginInterface.GetIpcSubscriber<Vector3, float, float, Vector3?>(channel);
            if (query.HasFunction) return query.InvokeFunc(point, horizontal, vertical);
        }
        return null;
    }

	public string Name => "vnavmesh";
	public bool Ready => VNavMeshIpc.NavmeshReady();
	public bool Busy => VNavMeshIpc.Path.IsRunning() || VNavMeshIpc.SimpleMove.PathfindInProgress();
	public bool Start(Vector3 destination, bool fly)
	{
		try
		{
			var tolerance = Service.PluginInterface.GetIpcSubscriber<float, object>("vnavmesh.Path.SetTolerance");
			if (tolerance.HasAction) tolerance.InvokeAction(0.1f);
		}
		catch { } // optional
		return VNavMeshIpc.SimpleMove.PathfindAndMoveTo(destination, fly);
	}
	public RouteState Poll(out int remaining)
	{
		remaining = VNavMeshIpc.Path.NumWaypoints();
		if (VNavMeshIpc.Path.IsRunning()) return RouteState.Moving;
		if (VNavMeshIpc.SimpleMove.PathfindInProgress()) return RouteState.Planning;
		return RouteState.Idle;
	}
	public bool Stop()
	{
		if (VNavMeshIpc.SimpleMove.PathfindInProgress()) VNavMeshIpc.Nav.PathfindCancelAll();
		VNavMeshIpc.Path.Stop();
		return !Busy;
	}
}

// Outside NPC approaches keep OutsideApproachController's own grace period and distance limits.
// In a dungeon only take short, unobstructed segments; never steer through an unknown wall.
internal sealed class DirectDriver : IRouteDriver
{
	private DirectMovementController? _controller;
	private Vector3 _last, _target;
	private long _until, _progress;
	public string Name => L10n.Text("原生直线", "Direct");
	public bool Ready => DeepDungeonHelper.IsInDeepDungeon() && !DutyState.IsClientTransitioning;
	public bool Busy => _controller?.Enabled == true;

	internal static float Distance(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));

	public bool Start(Vector3 destination, bool fly)
	{
		if (fly || !Ready || Service.LocalPlayer is not { IsDead: false } player) return false;
		_last = player.Position;
		if (Distance(_last, destination) > 20 || CombatPositionNavigation.Sight(_last, destination, 0, out _) != CombatSight.Clear)
			return false;
		_target = destination;
		_progress = Environment.TickCount64;
		_until = _progress + 8000;
		try
		{
			_controller = new DirectMovementController("DDH direct fallback")
				{ CancelOnManualInput = true, Precision = 0.1f, DesiredPosition = destination };
			_controller.Enabled = true;
			if (_controller.ControlsAvailable) return true;
		}
		catch { }
		Stop();
		return false;
	}

	public RouteState Poll(out int remaining)
	{
		remaining = 1;
		long now = Environment.TickCount64;
		if (_controller == null || !_controller.Enabled || _controller.WasCancelledByUser ||
			!Ready || Service.LocalPlayer is not { IsDead: false } player || now >= _until ||
			Distance(player.Position, _target) <= 0.1f || now - _progress >= 1800)
		{
			Stop();
			return RouteState.Idle;
		}
		if (Distance(player.Position, _last) >= 0.25f) { _progress = now; _last = player.Position; }
		_controller.Refresh();
		return RouteState.Moving;
	}

	public bool Stop()
	{
		_controller?.Dispose();
		_controller = null;
		return true;
	}
}
