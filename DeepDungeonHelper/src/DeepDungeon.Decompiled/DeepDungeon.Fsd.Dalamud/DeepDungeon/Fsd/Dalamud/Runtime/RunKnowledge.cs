using System;
using System.Collections.Generic;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal sealed class RunKnowledge
{
	internal const int PomanderSlotCount = 16;

	private readonly int[] _pomanderStock = new int[16];

	private readonly bool[] _pomanderActive = new bool[16];

	private long _inventoryRevision;

	private long _firstReadyTickMs = -1L;

	private int _startingHoardCount = -1;

	private int _latestHoardCount = -1;

	internal FloorKnowledge? Floor { get; private set; }

	internal long InventoryRevision => _inventoryRevision;

	internal int GetPomanderStock(uint slot)
	{
		if (slot >= 16)
		{
			return 0;
		}
		return _pomanderStock[slot];
	}

	internal bool IsPomanderEffectActive(uint slot)
	{
		if (slot < 16)
		{
			return _pomanderActive[slot];
		}
		return false;
	}

	internal bool PomanderAvailable(uint slot)
	{
		if (GetPomanderStock(slot) <= 0)
		{
			return IsPomanderEffectActive(slot);
		}
		return true;
	}

	internal void SetPomanderSnapshot(IReadOnlyList<int> stock, IReadOnlyList<bool> active)
	{
		bool flag = false;
		for (int i = 0; i < 16; i++)
		{
			int num = ((i < stock.Count) ? stock[i] : 0);
			bool flag2 = i < active.Count && active[i];
			if (_pomanderStock[i] != num || _pomanderActive[i] != flag2)
			{
				_pomanderStock[i] = num;
				_pomanderActive[i] = flag2;
				flag = true;
			}
		}
		if (flag)
		{
			_inventoryRevision++;
		}
	}

	internal FloorKnowledge BeginFloor(long generation, uint dungeonId, byte floor, int spawnRoom, int hoardBaseline)
	{
		Floor = new FloorKnowledge(generation, dungeonId, floor, spawnRoom, hoardBaseline);
		if (_firstReadyTickMs < 0 && hoardBaseline >= 0)
		{
			_firstReadyTickMs = Environment.TickCount64;
			_startingHoardCount = hoardBaseline;
			_latestHoardCount = hoardBaseline;
		}
		return Floor;
	}

	internal bool ObserveHoardCount(int count)
	{
		if (_startingHoardCount < 0)
		{
			_firstReadyTickMs = Environment.TickCount64;
			_startingHoardCount = count;
		}
		_latestHoardCount = count;
		return Floor?.ObserveHoardCount(count) ?? false;
	}

	internal double? ObservedHoardRate()
	{
		if (_firstReadyTickMs < 0 || _startingHoardCount < 0)
		{
			return null;
		}
		int collected = _latestHoardCount - _startingHoardCount;
		double elapsedSeconds = (double)(Environment.TickCount64 - _firstReadyTickMs) / 1000.0;
		return HoardRateMath.ObservedHoardRate(collected, elapsedSeconds);
	}

	internal void EndFloor(long generation)
	{
		FloorKnowledge? floor = Floor;
		if (floor != null && floor.Generation == generation)
		{
			Floor = null;
		}
	}

	internal void Reset()
	{
		Floor = null;
		Array.Clear(_pomanderStock);
		Array.Clear(_pomanderActive);
		_inventoryRevision++;
		_firstReadyTickMs = -1L;
		_startingHoardCount = -1;
		_latestHoardCount = -1;
	}
}
