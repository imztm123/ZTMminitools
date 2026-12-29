using System;

namespace DeepDungeon.Fsd.Dalamud;

internal interface IDeepDungeonScopeEvents
{
	event Action<uint> TerritoryChanged;

	event Action Login;

	event Action<int, int> Logout;
}

internal sealed class ClientStateScopeEvents : IDeepDungeonScopeEvents, IDisposable
{
	private event Action<uint>? _territoryChanged;

	private event Action? _login;

	private event Action<int, int>? _logout;

	private bool _bound;

	private bool _disposed;

	internal ClientStateScopeEvents()
	{
		if (Service.ClientState == null)
		{
			return;
		}
		ClientStateEventCompat.SubscribeTerritoryChanged(Service.ClientState, OnTerritoryChanged);
		Service.ClientState.Login += OnLogin;
		Service.ClientState.Logout += OnLogout;
		_bound = true;
	}

	public event Action<uint> TerritoryChanged
	{
		add
		{
			_territoryChanged += value;
		}
		remove
		{
			_territoryChanged -= value;
		}
	}

	public event Action Login
	{
		add
		{
			_login += value;
		}
		remove
		{
			_login -= value;
		}
	}

	public event Action<int, int> Logout
	{
		add
		{
			_logout += value;
		}
		remove
		{
			_logout -= value;
		}
	}

	private void OnTerritoryChanged(uint territoryId)
	{
		_territoryChanged?.Invoke(territoryId);
	}

	private void OnTerritoryChangedApi13(ushort territoryId) => OnTerritoryChanged(territoryId);

	private void OnLogin()
	{
		_login?.Invoke();
	}

	private void OnLogout(int type, int code)
	{
		_logout?.Invoke(type, code);
	}

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}
		_disposed = true;
		if (_bound)
		{
			ClientStateEventCompat.UnsubscribeTerritoryChanged(Service.ClientState, OnTerritoryChanged);
			Service.ClientState.Login -= OnLogin;
			Service.ClientState.Logout -= OnLogout;
			_bound = false;
		}
		_territoryChanged = null;
		_login = null;
		_logout = null;
	}
}
