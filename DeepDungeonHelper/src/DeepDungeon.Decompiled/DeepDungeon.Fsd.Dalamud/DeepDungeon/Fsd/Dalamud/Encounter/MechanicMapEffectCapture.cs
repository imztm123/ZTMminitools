using System;
using System.Collections.Concurrent;
using System.Threading;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game.Network;
using MasterPlayer.MechanicRuntime;
using OmenTools.Interop.Game.Models;

namespace DeepDungeon.Fsd.Dalamud.Encounter;

internal sealed class MechanicMapEffectCapture : IDisposable
{
	private unsafe delegate void ProcessMapEffect(void* framework, MapEffectPacket* packet);

	private readonly Hook<ProcessMapEffect> _hook;

	private readonly ConcurrentQueue<(byte Index, uint State)> _pending = new ConcurrentQueue<(byte, uint)>();

	private int _count;

	private ushort _territory;

	private long _dropped;

	private long _reportedDropped;

	public string? Failure { get; private set; }

	public unsafe MechanicMapEffectCapture()
	{
		_hook = new CompSig("48 89 5C 24 ?? 57 48 83 EC ?? 48 8B F9 48 8B DA 48 8B 89 58 01 00 00 48 85 C9 74 ?? 48 8B 01 FF 50 18 84 C0").GetHook<ProcessMapEffect>(Receive);
		try
		{
			_hook.Enable();
		}
		catch
		{
			_hook.Dispose();
			throw;
		}
	}

	private unsafe void Receive(void* framework, MapEffectPacket* packet)
	{
		try
		{
			if (packet != null)
			{
				if (Interlocked.Increment(ref _count) > 512)
				{
					Interlocked.Decrement(ref _count);
					Interlocked.Increment(ref _dropped);
				}
				else
				{
					_pending.Enqueue((packet->Index, (uint)(packet->State | (packet->TimelineIndex << 16))));
				}
			}
		}
		finally
		{
			_hook.Original(framework, packet);
		}
	}

	public void Drain(MechanicWorldFeed feed, ushort territory, bool loggedIn)
	{
		bool flag = !loggedIn || territory != _territory;
		if (flag)
		{
			Failure = null;
			_reportedDropped = Interlocked.Read(in _dropped);
		}
		_territory = territory;
		(byte, uint) result;
		while (_pending.TryDequeue(out result))
		{
			Interlocked.Decrement(ref _count);
			if (!flag)
			{
				feed.ApplyEvent(new MechanicEventMapEffect(result.Item1, result.Item2));
			}
		}
		long num = Interlocked.Read(in _dropped);
		if (num != _reportedDropped)
		{
			_reportedDropped = num;
			Failure = $"MapEffect capture lost events (count={num}).";
			Service.Log.Warning($"[Encounter] map capture dropped events: {num}");
		}
	}

	public void Dispose()
	{
		_hook.Dispose();
		(byte, uint) result;
		while (_pending.TryDequeue(out result))
		{
			Interlocked.Decrement(ref _count);
		}
	}
}
