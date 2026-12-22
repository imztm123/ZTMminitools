using System;

namespace DeepDungeon.Fsd.Dalamud;

internal readonly record struct MovementObjectToken(long Address, ulong GameObjectId, long Session);

internal sealed class MovementObjectIdentityTracker
{
	private long _session;

	private long _address;

	private ulong _gameObjectId;

	private bool _observed;

	private long _scopeSession;

	public MovementObjectToken? Observe(long address, ulong gameObjectId, bool present, long scopeSession = 0L)
	{
		if (!present || address == 0L)
		{
			_observed = false;
			return null;
		}
		if (!_observed || _address != address || _gameObjectId != gameObjectId || _scopeSession != scopeSession)
		{
			_session++;
			_address = address;
			_gameObjectId = gameObjectId;
			_scopeSession = scopeSession;
			_observed = true;
		}
		return new MovementObjectToken(address, gameObjectId, _session);
	}
}
