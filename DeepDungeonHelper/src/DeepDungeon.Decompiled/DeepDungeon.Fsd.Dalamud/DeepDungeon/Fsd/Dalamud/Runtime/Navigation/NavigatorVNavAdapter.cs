using System;
using System.Numerics;
using Dalamud.Plugin.Ipc;
using DeepDungeon.Fsd.Dalamud.moveHelper;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Navigation;

public sealed class NavigatorVNavAdapter : INavigator, IDisposable
{
	private bool _cancelPending;

	private ICallGateSubscriber<float, object>? _tolerance;

	public bool PathfindAndMoveTo(Vector3 dest, bool alignCamera)
	{
		try
		{
			if (_tolerance == null)
			{
				_tolerance = Service.PluginInterface.GetIpcSubscriber<float, object>("vnavmesh.Path.SetTolerance");
			}
			if (_tolerance.HasAction)
			{
				_tolerance.InvokeAction(0.1f);
			}
			bool flag = VNav.SimpleMove.PathfindAndMoveTo(dest, alignCamera);
			_cancelPending |= flag;
			return flag;
		}
		catch
		{
			return false;
		}
	}

	public bool RepathTo(Vector3 dest, bool alignCamera)
	{
		CancelAll();
		return PathfindAndMoveTo(dest, alignCamera);
	}

	public void CancelAll()
	{
		if (!_cancelPending)
		{
			return;
		}
		_cancelPending = false;
		try
		{
			VNav.Path.Stop();
		}
		catch
		{
		}
	}

	public void Dispose()
	{
		try
		{
			CancelAll();
		}
		catch
		{
		}
	}
}
