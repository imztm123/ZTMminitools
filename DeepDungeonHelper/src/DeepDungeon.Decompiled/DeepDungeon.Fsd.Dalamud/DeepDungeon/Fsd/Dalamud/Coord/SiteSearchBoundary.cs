// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections.Generic;
using System.Numerics;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Map;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal sealed class SiteSearchBoundary
{
	private readonly ObjectiveSiteDriver _driver;

	private readonly DdAccessor _dd;

	private readonly Func<Vector3> _playerPos;

	private readonly Func<FloorObjectEvidenceSnapshot?> _evidence;

	private readonly HashSet<int> _quotaSearchedRooms = new HashSet<int>();

	private readonly HashSet<int> _quotaFailedRooms = new HashSet<int>();

	internal SiteWorkToken HeadToken => _driver.HeadToken;

	internal bool WaitingForUnlock => _driver.WaitingForUnlock;
	internal bool KnowledgeHoardAcquired => _driver.KnowledgeHoardAcquired;

	internal bool CommitProtected
	{
		set
		{
			_driver.CommitProtected = value;
		}
	}

	internal ObjectiveSite? Head => _driver.Head;

	internal HohLanternSurvey Lanterns => _driver.Lanterns;

	internal bool IsHoardTarget(ObjectiveSite site) => _driver.IsHoardTarget(site);

    internal PullFailureHistory FailedPulls {get;init;}

	public unsafe QuotaSearchResult NextQuotaSearchRoom(Vector3 playerPosition)
	{
        if (FailedPulls?.PauseSurvey(DateTime.UtcNow)==true) return default;
		InstanceContentDeepDungeon* ptr = _dd();
		if (ptr == null)
		{
			return default;
		}
		int localPlayerRoomIndex = RoomGraph.GetLocalPlayerRoomIndex(ptr);
		if ((uint)localPlayerRoomIndex >= 25u)
		{
			return default;
		}
		List<int> list = RoomGraph.BuildReachableRoomOrder(ptr, localPlayerRoomIndex);
		List<int> list2 = new List<int>();
		QuotaSearchRoom? room = null;
		int num = int.MaxValue;
		float num2 = float.PositiveInfinity;
		foreach (int item in list)
		{
			if (_quotaSearchedRooms.Contains(item) || _quotaFailedRooms.Contains(item))
			{
				continue;
			}
			Vector3? vector = RoomCenter(item);
			if (!vector.HasValue)
			{
				continue;
			}
			Vector3 valueOrDefault = vector.GetValueOrDefault();
			if (RoomGraph.TryBuildRoomRoute(ptr, localPlayerRoomIndex, item, list2))
			{
				float num3 = Vector3.DistanceSquared(playerPosition, valueOrDefault);
				if (list2.Count <= num && (list2.Count != num || !(num3 >= num2)))
				{
					room = new QuotaSearchRoom(item, valueOrDefault);
					num = list2.Count;
					num2 = num3;
				}
			}
		}
		if (!room.HasValue)
		{
			_quotaSearchedRooms.Clear();
			_quotaFailedRooms.Clear();
		}
		return new QuotaSearchResult(Available: true, room);
	}

	public void CompleteQuotaSearchRoom(int roomIndex, bool reached)
	{
		if (reached)
		{
			_quotaSearchedRooms.Add(roomIndex);
		}
		else
		{
			_quotaFailedRooms.Add(roomIndex);
		}
	}

	internal SiteSearchBoundary(ObjectiveSiteDriver driver, DdAccessor dd, Func<Vector3> playerPos, Func<FloorObjectEvidenceSnapshot?>? evidence = null)
	{
		_driver = driver;
		_dd = dd;
		_playerPos = playerPos;
		_evidence = evidence ?? ((Func<FloorObjectEvidenceSnapshot>)(() => (FloorObjectEvidenceSnapshot?)null));
	}

	internal void SetActivity(in FloorActivity activity)
	{
		_driver.SetActivity(in activity);
	}

	internal void SetHoardAbandonContext(bool hoardMode, bool normalMonsterFloor, bool playerAlive, bool inCombat, bool transitioning, bool evidenceValid, bool noActiveChestOperation)
	{
		_driver.SetHoardAbandonContext(hoardMode, normalMonsterFloor, playerAlive, inCombat, transitioning, evidenceValid, noActiveChestOperation);
	}

	internal void MarkRouteDirty()
	{
		_driver.MarkRouteDirty();
	}

	internal unsafe void Tick()
	{
		InstanceContentDeepDungeon* ptr = _dd();
		if (ptr != null)
		{
			_driver.TickDecision(ptr, _playerPos(), _evidence());
		}
	}

	internal ChestInteractionAttempt? TakeChestOvercapObservation(string key)
	{
		return _driver.TakeChestOvercapObservation(key);
	}

	internal HoardChestRetryEntry? GetHoardChestRetryEntry(ObjectiveSite site)
	{
		return _driver.GetHoardChestRetryEntry(site);
	}

	internal void ReportWorkOutcome(SiteWorkToken token, ObjectiveSite site, SiteWorkOutcome outcome, FailureKind? failure, ChestInteractionAttempt? chest, NavigationRegionExhaustion? exhaustion, HoardInterruptionFlags interruptionFlags = HoardInterruptionFlags.None)
	{
		_driver.ReportWorkOutcome(token, site, outcome, failure, _evidence(), chest, exhaustion, interruptionFlags);
	}

	internal unsafe static int ReadStoneCount(InstanceContentDeepDungeon* dd)
	{
		if (dd == null)
		{
			return -1;
		}
		int num = 0;
		Span<byte> magicite = dd->Magicite;
		for (int i = 0; i < magicite.Length; i++)
		{
			if (magicite[i] != 0)
			{
				num++;
			}
		}
		return num;
	}

	private unsafe Vector3? RoomCenter(int roomIndex)
	{
		InstanceContentDeepDungeon* ptr = _dd();
		if (ptr == null || !MapPos.TryGetRoomCenter(ptr, roomIndex, out var center))
		{
			return null;
		}
		return center;
	}
}
