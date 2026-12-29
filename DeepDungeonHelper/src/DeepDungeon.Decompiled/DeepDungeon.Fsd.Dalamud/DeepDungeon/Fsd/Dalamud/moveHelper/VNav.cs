using System;
using System.Numerics;
using Dalamud.Plugin.Ipc;

namespace DeepDungeon.Fsd.Dalamud.moveHelper;

// Keep existing DDH callers and both legacy vnavmesh namespaces behind one dispatcher.
public static class VNav
{
	private static readonly NavexDriver Navex = new();
	private static readonly NavigationRouter Router = new(Navex, new MeshDriver(), new DirectDriver(),
		() => Environment.TickCount64, message => Service.Log.Info("[DDH/Nav] " + message));

	internal static NavigationRouter TerminalRouter => Router;
	internal static long RequestId => Router.RequestId;
	internal static void Cancel(long id) => Router.Cancel(id);
	internal static void Tick() => Router.Tick();
	internal static void Reset() => Router.Reset();
	internal static (string Name, bool External, string Reason) Inspect()
	{
		var provider = Router.PreferredDriver;
		if (provider == Navex) return (provider.Name, true, "");
		string reason = Router.RetryingNavex
			? L10n.Text("Navex 上次寻路失败，稍后自动重试。", "Navex failed to route. Retrying shortly.")
			: Navex.Probe().Message;
		return (provider.Name, provider is MeshDriver, reason);
	}
	internal static Vector3? NearestGround(Vector3 point)
	{
		try { return Navex.Nearest(point); } catch { return null; }
	}
	public static bool NavmeshReady() => Router.ExternalReady;

	public static class SimpleMove
	{
		public static bool PathfindInProgress() => Router.State == RouteState.Planning ||
			(!Router.Active && VNavMeshIpc.SimpleMove.PathfindInProgress());
		public static bool PathfindAndMoveTo(Vector3 dest, bool fly = false) => Router.Start(dest, fly);
	}

	public static class Path
	{
		public static void Stop() => Router.Stop();
		public static bool IsRunning() => Router.Active ? Router.State == RouteState.Moving :
			Navex.Busy || VNavMeshIpc.Path.IsRunning();
		public static int NumWaypoints() => Router.Active ? Router.Remaining : VNavMeshIpc.Path.NumWaypoints();
	}

	public static class Nav
	{
		public static void PathfindCancelAll() => Router.Stop();
	}
}

internal static class VNavMeshIpc
{
	public static class SimpleMove
	{
		public static bool PathfindInProgress()
		{
			try
			{
				ICallGateSubscriber<bool> ipcSubscriber = Service.PluginInterface.GetIpcSubscriber<bool>("vnavmesh.SimpleMove.PathfindInProgress");
				if (ipcSubscriber == null || !ipcSubscriber.HasFunction)
				{
					ICallGateSubscriber<bool> ipcSubscriber2 = Service.PluginInterface.GetIpcSubscriber<bool>("vnav.SimpleMove.PathfindInProgress");
					if (ipcSubscriber2 == null || !ipcSubscriber2.HasFunction)
					{
						return false;
					}
					return ipcSubscriber2.InvokeFunc();
				}
				return ipcSubscriber.InvokeFunc();
			}
			catch
			{
				return false;
			}
		}

		public static bool PathfindAndMoveTo(Vector3 dest, bool fly = false)
		{
			try
			{
				ICallGateSubscriber<Vector3, bool, bool> callGateSubscriber = TryGetFuncAny<Vector3, bool, bool>(new string[4] { "vnavmesh.SimpleMove.PathfindAndMoveTo", "vnav.SimpleMove.PathfindAndMoveTo", "vnavmesh.Nav.PathfindAndMoveTo", "vnav.Nav.PathfindAndMoveTo" });
				ICallGateSubscriber<Vector3, bool, object> callGateSubscriber2 = ((callGateSubscriber == null) ? TryGetActionAny<Vector3, bool>(new string[4] { "vnavmesh.SimpleMove.PathfindAndMoveTo", "vnav.SimpleMove.PathfindAndMoveTo", "vnavmesh.Nav.PathfindAndMoveTo", "vnav.Nav.PathfindAndMoveTo" }) : null);
				if (callGateSubscriber == null && callGateSubscriber2 == null)
				{
					Service.Log.Debug("[vnav] SimpleMove.PathfindAndMoveTo not available (IPC not registered).");
					return false;
				}
				if (!NavmeshReady())
				{
					return false;
				}
				if (callGateSubscriber != null)
				{
					return callGateSubscriber.InvokeFunc(dest, fly);
				}
				callGateSubscriber2.InvokeAction(dest, fly);
				return true;
			}
			catch (Exception value)
			{
				Service.Log.Debug($"[vnav] SimpleMove.PathfindAndMoveTo failed: {value}");
				return false;
			}
		}
	}

	public static class Nav
	{
		public static void PathfindCancelAll()
		{
			try
			{
				ICallGateSubscriber<object> callGateSubscriber = TryGetAction("vnavmesh.Nav.PathfindCancelAll", "vnav.Nav.PathfindCancelAll");
				if (callGateSubscriber != null)
				{
					callGateSubscriber.InvokeAction();
				}
				else
				{
					Service.Log.Debug("[vnav] Nav.PathfindCancelAll not available (IPC not registered).");
				}
			}
			catch (Exception value)
			{
				Service.Log.Debug($"[vnav] Nav.PathfindCancelAll failed: {value}");
			}
		}
	}

	public static class Path
	{
		public static void Stop()
		{
			try
			{
				ICallGateSubscriber<object> ipcSubscriber = Service.PluginInterface.GetIpcSubscriber<object>("vnavmesh.Path.Stop");
				if (ipcSubscriber != null && ipcSubscriber.HasAction)
				{
					ipcSubscriber.InvokeAction();
					return;
				}
				ICallGateSubscriber<object> ipcSubscriber2 = Service.PluginInterface.GetIpcSubscriber<object>("vnav.Path.Stop");
				if (ipcSubscriber2 != null && ipcSubscriber2.HasAction)
				{
					ipcSubscriber2.InvokeAction();
				}
				else
				{
					Nav.PathfindCancelAll();
				}
			}
			catch (Exception value)
			{
				Service.Log.Debug($"[vnav] Path.Stop failed: {value}");
			}
		}

		public static bool IsRunning()
		{
			try
			{
				ICallGateSubscriber<bool> ipcSubscriber = Service.PluginInterface.GetIpcSubscriber<bool>("vnavmesh.Path.IsRunning");
				if (ipcSubscriber == null || !ipcSubscriber.HasFunction)
				{
					ICallGateSubscriber<bool> ipcSubscriber2 = Service.PluginInterface.GetIpcSubscriber<bool>("vnav.Path.IsRunning");
					if (ipcSubscriber2 == null || !ipcSubscriber2.HasFunction)
					{
						return false;
					}
					return ipcSubscriber2.InvokeFunc();
				}
				return ipcSubscriber.InvokeFunc();
			}
			catch
			{
				return false;
			}
		}

		public static int NumWaypoints()
		{
			try
			{
				ICallGateSubscriber<int> ipcSubscriber = Service.PluginInterface.GetIpcSubscriber<int>("vnavmesh.Path.NumWaypoints");
				if (ipcSubscriber == null || !ipcSubscriber.HasFunction)
				{
					ICallGateSubscriber<int> ipcSubscriber2 = Service.PluginInterface.GetIpcSubscriber<int>("vnav.Path.NumWaypoints");
					if (ipcSubscriber2 == null || !ipcSubscriber2.HasFunction)
					{
						return 0;
					}
					return ipcSubscriber2.InvokeFunc();
				}
				return ipcSubscriber.InvokeFunc();
			}
			catch
			{
				return 0;
			}
		}
	}

	private static ICallGateSubscriber<T1, T2, object>? TryGetActionAny<T1, T2>(params string[] names)
	{
		foreach (string name in names)
		{
			try
			{
				ICallGateSubscriber<T1, T2, object> ipcSubscriber = Service.PluginInterface.GetIpcSubscriber<T1, T2, object>(name);
				if (ipcSubscriber.HasAction)
				{
					return ipcSubscriber;
				}
			}
			catch
			{
			}
		}
		return null;
	}

	private static ICallGateSubscriber<object>? TryGetActionAny(params string[] names)
	{
		foreach (string name in names)
		{
			try
			{
				ICallGateSubscriber<object> ipcSubscriber = Service.PluginInterface.GetIpcSubscriber<object>(name);
				if (ipcSubscriber.HasAction)
				{
					return ipcSubscriber;
				}
			}
			catch
			{
			}
		}
		return null;
	}

	private static ICallGateSubscriber<T1, T2, TRet>? TryGetFuncAny<T1, T2, TRet>(params string[] names)
	{
		foreach (string name in names)
		{
			try
			{
				ICallGateSubscriber<T1, T2, TRet> ipcSubscriber = Service.PluginInterface.GetIpcSubscriber<T1, T2, TRet>(name);
				if (ipcSubscriber.HasFunction)
				{
					return ipcSubscriber;
				}
			}
			catch
			{
			}
		}
		return null;
	}

	private static ICallGateSubscriber<T1, T2, object>? TryGetAction<T1, T2>(string a, string b)
	{
		try
		{
			ICallGateSubscriber<T1, T2, object> ipcSubscriber = Service.PluginInterface.GetIpcSubscriber<T1, T2, object>(a);
			if (ipcSubscriber.HasAction)
			{
				return ipcSubscriber;
			}
		}
		catch
		{
		}
		try
		{
			ICallGateSubscriber<T1, T2, object> ipcSubscriber2 = Service.PluginInterface.GetIpcSubscriber<T1, T2, object>(b);
			if (ipcSubscriber2.HasAction)
			{
				return ipcSubscriber2;
			}
		}
		catch
		{
		}
		return null;
	}

	private static ICallGateSubscriber<object>? TryGetAction(string a, string b)
	{
		return TryGetActionAny(a, b);
	}

	private static ICallGateSubscriber<bool>? TryGetIsReady()
	{
		try
		{
			ICallGateSubscriber<bool> ipcSubscriber = Service.PluginInterface.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady");
			if (ipcSubscriber.HasFunction)
			{
				return ipcSubscriber;
			}
		}
		catch
		{
		}
		try
		{
			ICallGateSubscriber<bool> ipcSubscriber2 = Service.PluginInterface.GetIpcSubscriber<bool>("vnav.Nav.IsReady");
			if (ipcSubscriber2.HasFunction)
			{
				return ipcSubscriber2;
			}
		}
		catch
		{
		}
		return null;
	}

	public static bool NavmeshReady()
	{
		try
		{
			ICallGateSubscriber<bool> callGateSubscriber = TryGetIsReady();
			return callGateSubscriber != null && callGateSubscriber.HasFunction && callGateSubscriber.InvokeFunc();
		}
		catch
		{
			return false;
		}
	}
}
