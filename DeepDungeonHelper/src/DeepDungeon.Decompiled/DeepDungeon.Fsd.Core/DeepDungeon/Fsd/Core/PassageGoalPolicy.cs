using System;
using System.Collections.Generic;
using System.Numerics;

namespace DeepDungeon.Fsd.Core;

public static class PassageGoalPolicy
{
	// A party may keep observing an already identified lamp. Never navigate into a
	// pending lamp, and prefer another ready actor over waiting for the old one.
	public static PassageGoal? SelectParty(IReadOnlyList<PassageBeacon> beacons, IEnumerable<PassageSearchPoint> searchPoints,
		Func<Vector3, float> distance, Func<PassageGoal, bool> eligible, ulong previousActor, ulong committedActor)
	{
		PassageGoal? pending = null;
		foreach (var lamp in beacons)
		{
			if (!NativePassageAvailability.IsPendingLamp(lamp.BaseId, lamp.State)) continue;
			if (committedActor == lamp.ActorId) committedActor = 0;
			if (lamp.ActorId != 0 && lamp.ActorId == previousActor)
			{
				var goal = new PassageGoal(lamp.Room, lamp.Position, lamp.ActorId);
				if (eligible(goal)) pending = goal;
			}
		}
		var ready = Select(beacons, Array.Empty<PassageSearchPoint>(), distance, eligible, committedActor);
		return ready ?? pending ?? Select(beacons, searchPoints, distance, eligible);
	}

	public static PassageGoal? Select(IEnumerable<PassageBeacon> beacons, IEnumerable<PassageSearchPoint> searchPoints, Func<Vector3, float> distance, Func<PassageGoal, bool> eligible, ulong committedActor = 0uL, int? requestedRoom = null)
	{
		PassageGoal? result = null;
		float num = float.PositiveInfinity;
		foreach (PassageBeacon beacon in beacons)
		{
			if (requestedRoom.HasValue && beacon.Room != requestedRoom.Value)
			{
				continue;
			}
			PassageGoal passageGoal = new PassageGoal(beacon.Room, beacon.Position, beacon.ActorId);
			bool flag = beacon.ActorId != 0L && beacon.ActorId == committedActor;
			if ((!NativePassageAvailability.IsAvailable(beacon.BaseId, beacon.State) && (!flag || NativePassageAvailability.IsRemoved(beacon.BaseId, beacon.State))) || !eligible(passageGoal))
			{
				continue;
			}
			if (flag)
			{
				return passageGoal;
			}
			float num2 = distance(passageGoal.Position);
			if (!(num2 < num))
			{
				if (num2 != num || !result.HasValue)
				{
					continue;
				}
				PassageGoal valueOrDefault = result.GetValueOrDefault();
				if (passageGoal.ActorId >= valueOrDefault.ActorId)
				{
					continue;
				}
			}
			result = passageGoal;
			num = num2;
		}
		if (result.HasValue)
		{
			return result;
		}
		HashSet<int> hashSet = new HashSet<int>();
		foreach (PassageBeacon beacon2 in beacons)
		{
			if (NativePassageAvailability.IsRemoved(beacon2.BaseId, beacon2.State))
			{
				hashSet.Add(beacon2.Room);
			}
		}
		bool flag2 = true;
		foreach (PassageSearchPoint searchPoint in searchPoints)
		{
			if (requestedRoom.HasValue && searchPoint.Room != requestedRoom.Value)
			{
				continue;
			}
			PassageGoal passageGoal2 = new PassageGoal(searchPoint.Room, searchPoint.Position, 0uL, searchPoint.Door);
			if (!eligible(passageGoal2))
			{
				continue;
			}
			float num3 = distance(passageGoal2.Position);
			bool flag3 = hashSet.Contains(passageGoal2.Room);
			int num4;
			bool num5;
			if (result.HasValue)
			{
				num4 = ((result.Value.SearchDoor == 0 == (searchPoint.Door == 0)) ? 1 : 0);
				if (num4 == 0)
				{
					num5 = searchPoint.Door == 0;
					goto IL_0240;
				}
			}
			else
			{
				num4 = 1;
			}
			num5 = flag2 && !flag3;
			goto IL_0240;
			IL_0240:
			bool flag4 = num5;
			bool flag5 = num4 != 0 && flag2 == flag3;
			if (float.IsFinite(num3) && ((!result.HasValue | flag4) || (flag5 && (num3 < num || (num3 == num && passageGoal2.Room < result.Value.Room)))))
			{
				result = passageGoal2;
				num = num3;
				flag2 = flag3;
			}
		}
		return result;
	}
}
