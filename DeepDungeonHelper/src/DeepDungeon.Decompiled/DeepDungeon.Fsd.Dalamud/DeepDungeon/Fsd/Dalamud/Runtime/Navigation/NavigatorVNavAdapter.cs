using System;
using System.Numerics;
using DeepDungeon.Fsd.Dalamud.moveHelper;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Navigation;

public sealed class NavigatorVNavAdapter : INavigator, IDisposable
{
	private long _requestId;

	public bool PathfindAndMoveTo(Vector3 dest, bool alignCamera)
	{
		bool started = VNav.SimpleMove.PathfindAndMoveTo(dest, alignCamera);
		if (started) _requestId = VNav.RequestId;
		return started;
	}

	public bool RepathTo(Vector3 dest, bool alignCamera)
	{
		CancelAll();
		return PathfindAndMoveTo(dest, alignCamera);
	}

	public void CancelAll()
	{
		if (_requestId == 0)
		{
			return;
		}
		long id = _requestId;
		_requestId = 0;
		try
		{
			VNav.Cancel(id);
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
