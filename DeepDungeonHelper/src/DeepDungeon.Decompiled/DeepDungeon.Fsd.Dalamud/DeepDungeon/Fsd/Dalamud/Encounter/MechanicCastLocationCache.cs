using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game.Network;

namespace DeepDungeon.Fsd.Dalamud.Encounter;

internal sealed class MechanicCastLocationCache : IDisposable
{
	private readonly record struct Observation(uint Actor, uint Action, ushort Spell, byte Type, Vector3 Position, float Rotation, DateTime ObservedAt, float Duration, float LastElapsed = float.NaN);

	private const int Capacity = 512;

	private readonly ConcurrentQueue<Observation> _pending = new ConcurrentQueue<Observation>();

	private readonly Dictionary<uint, Observation> _casts = new Dictionary<uint, Observation>();

	private readonly List<uint> _expired = new List<uint>();

	private readonly Hook<ActorCastPacketHandler>? _hook;

	private int _pendingCount;

	private ushort _territory;

	private DateTime _nextPrune;

	private long _faults;

	private long _reportedFaults;

	internal bool HookActive => _hook?.IsEnabled == true;
    public string? Failure { get; private set; }

	public unsafe MechanicCastLocationCache()
	{
		try
		{
			nint handleActorCastPacket = ActorCastPacketCompat.TryGetAddress();
			if (handleActorCastPacket == IntPtr.Zero)
			{
				throw new InvalidOperationException("ActorCast handler is unavailable.");
			}
			_hook = Service.GameInteropProvider.HookFromAddress<ActorCastPacketHandler>(handleActorCastPacket, Receive);
			_hook.Enable();
		}
		catch (Exception innerException)
		{
			_hook?.Dispose();
			_hook = null;
			Failure = "ActorCast capture unavailable: " + innerException.Message;
			try { Service.Log?.Warning("[DDH TW][Packet] ActorCast capture unavailable; cast location cache degrades independently: " + innerException.Message); } catch { }
		}
	}

	private unsafe void Receive(uint entityId, ActorCastPacket* packet)
	{
		bool flag = false;
		try
		{
			if (packet != null && float.IsFinite(packet->CastTime) && !(packet->CastTime < 0f))
			{
				if (Interlocked.Increment(ref _pendingCount) > 512)
				{
					Interlocked.Decrement(ref _pendingCount);
					Interlocked.Increment(ref _faults);
					return;
				}
				flag = true;
				TwRuntimeProbe.ObserveActorCast(entityId, packet);
				Span<ushort> positionInt = packet->PositionInt;
				_pending.Enqueue(new Observation(entityId, packet->ActionId, packet->SpellId, packet->ActionType, new Vector3(Coordinate(positionInt[0]), Coordinate(positionInt[1]), Coordinate(positionInt[2])), (float)(int)packet->RotationInt * 9.5875264E-05f - (float)Math.PI, DateTime.UtcNow, packet->CastTime));
				flag = false;
			}
		}
		catch
		{
			if (flag)
			{
				Interlocked.Decrement(ref _pendingCount);
			}
			Interlocked.Increment(ref _faults);
		}
		finally
		{
			_hook.Original(entityId, packet);
		}
	}

	private static float Coordinate(ushort value)
	{
		return (float)(int)value * (2000f / 65535f) - 1000f;
	}

	public void BeginFrame(ushort territory, DateTime now, bool loggedIn)
	{
		if (_hook != null) Failure = null;
        bool flag = territory != _territory;
		_territory = territory;
		Observation result;
		if (flag || !loggedIn)
		{
			_casts.Clear();
			_reportedFaults = Interlocked.Read(in _faults);
			while (_pending.TryDequeue(out result))
			{
				Interlocked.Decrement(ref _pendingCount);
			}
			_nextPrune = now;
			return;
		}
		Observation result2;
		while (_pending.TryDequeue(out result2))
		{
			Interlocked.Decrement(ref _pendingCount);
			if (_casts.Count < 512 || _casts.ContainsKey(result2.Actor))
			{
				_casts[result2.Actor] = result2;
			}
			else
			{
				Interlocked.Increment(ref _faults);
			}
		}
		long num = Interlocked.Read(in _faults);
		if (num != _reportedFaults)
		{
			Failure = $"ActorCast capture lost or failed to copy events (count={num}).";
		}
		if (now < _nextPrune)
		{
			return;
		}
		_nextPrune = now.AddSeconds(1.0);
		long num2 = Interlocked.Read(in _faults);
		if (num2 != _reportedFaults)
		{
			_reportedFaults = num2;
			Service.Log.Warning($"[Encounter] cast capture faults: {num2}");
		}
		_expired.Clear();
		foreach (KeyValuePair<uint, Observation> cast in _casts)
		{
			cast.Deconstruct(out var key, out result);
			uint item = key;
			Observation observation = result;
			if ((now - observation.ObservedAt).TotalSeconds > (double)(observation.Duration + 2f))
			{
				_expired.Add(item);
			}
		}
		foreach (uint item2 in _expired)
		{
			_casts.Remove(item2);
		}
	}

	public bool TryGet(uint actor, uint action, byte actionType, DateTime now, float elapsed, out Vector3 position, out float rotation)
	{
		position = default;
		rotation = 0f;
		if (!_casts.TryGetValue(actor, out var value) || value.Type != actionType || (value.Action != action && value.Spell != action) || (now - value.ObservedAt).TotalSeconds > (double)(value.Duration + 2f) || elapsed + 0.1f < value.LastElapsed)
		{
			return false;
		}
		_casts[actor] = value with
		{
			LastElapsed = elapsed
		};
		position = value.Position;
		rotation = value.Rotation;
		return true;
	}

	public void RememberFallback(uint actor, uint action, byte type, DateTime now, float elapsed, float duration, Vector3 position, float rotation)
	{
		if (_casts.Count < 512 || _casts.ContainsKey(actor))
		{
			_casts[actor] = new Observation(actor, action, 0, type, position, rotation, now.AddSeconds(0f - elapsed), duration, elapsed);
		}
	}

	public void Forget(uint actor)
	{
		if (_casts.TryGetValue(actor, out var value) && float.IsFinite(value.LastElapsed))
		{
			_casts.Remove(actor);
		}
	}

	public void Dispose()
	{
		_hook?.Dispose();
		Observation result;
		while (_pending.TryDequeue(out result))
		{
			Interlocked.Decrement(ref _pendingCount);
		}
		_casts.Clear();
	}
}
