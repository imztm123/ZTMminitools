using System;
using DeepDungeon.Fsd.Core;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

namespace DeepDungeon.Fsd.Dalamud.GameState;

internal static class DeepDungeonFloorsetTracker
{
	private static uint _lastDungeonId;

	private static int _currentFloorsetStart;

	private static int _floorsetBandedFoundCount;

	private static int _satisfiedSegmentMask;

	private static int _lastHoardCount = -1;

	private static bool _hasCurrentSample;

	private static DateTime _lastReadFailureLogAt = DateTime.MinValue;

	public static int CurrentFloorsetStart => _currentFloorsetStart;

	public static bool TryGetCurrentFloorsetState(byte floor, out FloorsetHoardDistributionState state)
	{
		int floorsetStart = GetFloorsetStart(floor);
		if (!_hasCurrentSample || floorsetStart <= 0 || floorsetStart != _currentFloorsetStart)
		{
			state = new FloorsetHoardDistributionState(0, 0);
			return false;
		}
		state = new FloorsetHoardDistributionState(_floorsetBandedFoundCount, _satisfiedSegmentMask);
		return true;
	}

	public static FloorsetHoardOpportunity GetCurrentOpportunity(byte floor)
	{
		TryGetCurrentFloorsetState(floor, out var state);
		return FloorsetHoardDistributionPolicy.DecideForDungeon(_lastDungeonId == 0u ? 4u : _lastDungeonId, in state, floor);
	}

	public static FloorsetHoardOpportunity GetCurrentOpportunity(uint dungeonId, byte floor)
	{
		TryGetCurrentFloorsetState(floor, out var state);
		return FloorsetHoardDistributionPolicy.DecideForDungeon(dungeonId, in state, floor);
	}

	public static void Reset()
	{
		_lastDungeonId = 0u;
		_currentFloorsetStart = 0;
		_floorsetBandedFoundCount = 0;
		_satisfiedSegmentMask = 0;
		_lastHoardCount = -1;
		_hasCurrentSample = false;
		_lastReadFailureLogAt = DateTime.MinValue;
	}

	public unsafe static bool Update(InstanceContentDeepDungeon* dd, bool isTransitioning)
	{
		if (dd == null)
		{
			_hasCurrentSample = false;
			return false;
		}
		try
		{
			uint deepDungeonId = dd->DeepDungeonId;
			byte floor = dd->Floor;
			if (GetFloorsetStart(floor) <= 0)
			{
				_hasCurrentSample = false;
				return false;
			}
			if (isTransitioning)
			{
				return false;
			}
			int hoardCount = dd->HoardCount;
			return UpdateSample(deepDungeonId, floor, hoardCount);
		}
		catch (Exception value)
		{
			_hasCurrentSample = false;
			if ((DateTime.UtcNow - _lastReadFailureLogAt).TotalSeconds >= 2.0)
			{
				_lastReadFailureLogAt = DateTime.UtcNow;
				Service.Log.Error($"[DeepDungeonFloorsetTracker] State read failed: {value}");
			}
			return false;
		}
	}

	internal static bool UpdateSample(uint dungeonId, byte floor, int hoardCount)
	{
		int floorsetStart = GetFloorsetStart(floor);
		if (floorsetStart <= 0)
		{
			_hasCurrentSample = false;
			return false;
		}
		if (dungeonId != _lastDungeonId || floorsetStart != _currentFloorsetStart)
		{
			_lastDungeonId = dungeonId;
			_currentFloorsetStart = floorsetStart;
			_satisfiedSegmentMask = 0;
			_lastHoardCount = hoardCount;
			_floorsetBandedFoundCount = hoardCount;
			_hasCurrentSample = true;
			return true;
		}
		if (hoardCount > _lastHoardCount)
		{
			_satisfiedSegmentMask |= FloorsetHoardDistributionPolicy.GetSegmentBit(floor);
		}
		_lastHoardCount = hoardCount;
		_floorsetBandedFoundCount = hoardCount;
		_hasCurrentSample = true;
		return true;
	}

	private static int GetFloorsetStart(byte floor)
	{
		if (floor != 0)
		{
			return (floor - 1) / 10 * 10 + 1;
		}
		return 0;
	}
}
