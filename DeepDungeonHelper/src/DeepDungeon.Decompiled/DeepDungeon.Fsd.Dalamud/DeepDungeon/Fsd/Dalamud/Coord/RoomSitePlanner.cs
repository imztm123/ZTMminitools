using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal static class RoomSitePlanner
{
	internal readonly record struct CandidatePoint(int RoomIndex, string Key, RawWorldPosition Position, double Probability, bool FromModel);

	internal sealed class CandidateModel
	{
		internal bool ModelAvailable;

		internal bool ProbabilityAvailable;

		internal double FloorHoardProbability;

		internal readonly List<CandidatePoint> Points = new List<CandidatePoint>();

		internal readonly HashSet<int> FallbackRooms = new HashSet<int>();

		internal readonly HashSet<string> InitialProbeKeys = new HashSet<string>();

		internal int UnrankedSlotCount;

		internal readonly HashSet<string> DirectProbeKeys = new HashSet<string>();
	}

	internal sealed class FloorProbeProfile
	{
		internal bool Available;

		internal long TotalCount;

		internal long UnknownRankCount;

		internal readonly Dictionary<int, long> RankCounts = new Dictionary<int, long>();

		internal readonly HashSet<int> InitialRanks = new HashSet<int>();

		internal readonly Dictionary<(int Layout, int Room), int[]> RoomRanks = new Dictionary<(int, int), int[]>();
	}

	internal sealed class RoomDistanceEstimator
	{
		private readonly Dictionary<int, Vector3> _centers = new Dictionary<int, Vector3>();

		private readonly Func<int, int, List<int>?> _route;

		private readonly Dictionary<(int, int), List<int>?> _routeCache = new Dictionary<(int, int), List<int>>();

		internal RoomDistanceEstimator(IReadOnlyList<(int Room, Vector3 Center)> anchors, Func<int, int, List<int>?> route)
		{
			foreach (var (key, value) in anchors)
			{
				_centers[key] = value;
			}
			_route = route;
		}

		internal int RoomOf(Vector3 pos)
		{
			int result = -1;
			float num = 30f;
			foreach (KeyValuePair<int, Vector3> center in _centers)
			{
				var (num3, b) = center;
				float num4 = Dist2D(in pos, in b);
				if (num4 < num)
				{
					num = num4;
					result = num3;
				}
			}
			return result;
		}

		internal List<int>? RouteBetween(int a, int b)
		{
			if (!_routeCache.TryGetValue((a, b), out List<int> value))
			{
				value = (_routeCache[(a, b)] = _route(a, b));
			}
			return value;
		}

		internal float Meters(Vector3 a, Vector3 b)
		{
			int num = RoomOf(a);
			int num2 = RoomOf(b);
			if (num < 0 || num2 < 0 || num == num2)
			{
				return Dist2D(in a, in b);
			}
			List<int> list = RouteBetween(num, num2);
			if (list == null || list.Count < 2)
			{
				return Dist2D(in a, in b);
			}
			float num3 = Dist2D(in a, _centers[list[0]]);
			for (int i = 1; i < list.Count; i++)
			{
				num3 += Dist2D(_centers[list[i - 1]], _centers[list[i]]);
			}
			return num3 + Dist2D(_centers[list[list.Count - 1]], in b);
		}

		internal static float Dist2D(in Vector3 a, in Vector3 b)
		{
			float num = a.X - b.X;
			float num2 = a.Z - b.Z;
			return MathF.Sqrt(num * num + num2 * num2);
		}
	}

	internal readonly record struct RouteWorkItem(ObjectiveSite Site, float ExtraMeters, double Rate);

	internal const float MoveSpeedMps = 6f;

	internal const float ProbeSeconds = 3f;

	internal static (int Index, float ExtraMeters) CheapestInsertion(IReadOnlyList<Vector3> path, Vector3 point, Func<Vector3, Vector3, float> distance)
	{
		float num = float.PositiveInfinity;
		int item = 1;
		for (int i = 1; i < path.Count; i++)
		{
			float num2 = MathF.Max(0f, distance(path[i - 1], point) + distance(point, path[i]) - distance(path[i - 1], path[i]));
			if (num2 < num)
			{
				num = num2;
				item = i;
			}
		}
		return (Index: item, ExtraMeters: num);
	}

	internal static double CandidateRate(double probability, float extraMeters)
	{
		return probability / ((double)extraMeters / 6.0 + 3.0);
	}

	internal static int[] BuildPolicyRanks(DetailedMapCatalog catalog, DetailedMapCatalogRoom room)
	{
		int[] array = Enumerable.Repeat(-1, room.Candidates.Length).ToArray();
		DetailedMapRoomGraphPresentation detailedMapRoomGraphPresentation = DetailedMapRoomGraphAnalyzer.Analyze(room);
		if (detailedMapRoomGraphPresentation.State == DetailedMapRoomGraphPresentationState.Complete)
		{
			for (int i = 0; i < detailedMapRoomGraphPresentation.CompleteChainOrder.Length; i++)
			{
				int num = DetailedMapRoomCandidatePlanner.FindUniqueCandidate(room.Candidates, in detailedMapRoomGraphPresentation.CompleteChainOrder[i]);
				if (num < 0)
				{
					return Enumerable.Repeat(-1, room.Candidates.Length).ToArray();
				}
				array[num] = i;
			}
			return array;
		}
		if (detailedMapRoomGraphPresentation.State == DetailedMapRoomGraphPresentationState.Conflict || catalog.ScenarioKey != "pt-21-30" || !catalog.TryGetFloorIndex(21, out var floorIndex))
		{
			return array;
		}
		int[] array2 = Enumerable.Repeat(-1, room.Candidates.Length).ToArray();
		int[] array3 = Enumerable.Repeat(-1, room.Candidates.Length).ToArray();
		DetailedMapRoomObservedEdge[] observedEdges = detailedMapRoomGraphPresentation.ObservedEdges;
		for (int j = 0; j < observedEdges.Length; j++)
		{
			DetailedMapRoomObservedEdge detailedMapRoomObservedEdge = observedEdges[j];
			int num2 = DetailedMapRoomCandidatePlanner.FindUniqueCandidate(room.Candidates, detailedMapRoomObservedEdge.Source);
			int num3 = DetailedMapRoomCandidatePlanner.FindUniqueCandidate(room.Candidates, detailedMapRoomObservedEdge.Target);
			if (num2 < 0 || num3 < 0 || array2[num3] >= 0)
			{
				return array;
			}
			array2[num3] = num2;
			array3[num2] = num3;
		}
		int num4 = -1;
		for (int k = 0; k < room.Candidates.Length; k++)
		{
			if (room.Candidates[k].HoardCountsByFloor[floorIndex] > 0 && array2[k] >= 0)
			{
				if (num4 >= 0 && num4 != array2[k])
				{
					return array;
				}
				num4 = array2[k];
			}
		}
		if (num4 < 0 || array2[num4] >= 0 || array3[num4] < 0)
		{
			return array;
		}
		for (int l = 0; l < room.Candidates.Length; l++)
		{
			if (room.Candidates[l].HoardCountsByFloor[floorIndex] > 0 && l != num4 && l != array3[num4])
			{
				return array;
			}
		}
		int num5 = num4;
		int num6 = 0;
		while (num5 >= 0)
		{
			if (array[num5] >= 0)
			{
				return Enumerable.Repeat(-1, room.Candidates.Length).ToArray();
			}
			array[num5] = num6++;
			num5 = array3[num5];
		}
		return array;
	}

	internal static FloorProbeProfile BuildFloorProfile(DetailedMapCatalog catalog, byte floor)
	{
		FloorProbeProfile floorProbeProfile = new FloorProbeProfile();
		if (!catalog.TryGetFloorIndex(floor, out var floorIndex))
		{
			return floorProbeProfile;
		}
		DetailedMapCatalogRoom[] rooms = catalog.Rooms;
		foreach (DetailedMapCatalogRoom detailedMapCatalogRoom in rooms)
		{
			int[] array = BuildPolicyRanks(catalog, detailedMapCatalogRoom);
			floorProbeProfile.RoomRanks[(detailedMapCatalogRoom.LayoutIndex, detailedMapCatalogRoom.RoomIndex)] = array;
			for (int j = 0; j < detailedMapCatalogRoom.Candidates.Length; j++)
			{
				long num = detailedMapCatalogRoom.Candidates[j].HoardCountsByFloor[floorIndex];
				floorProbeProfile.TotalCount += num;
				if (array[j] >= 0)
				{
					floorProbeProfile.RankCounts[array[j]] = floorProbeProfile.RankCounts.GetValueOrDefault(array[j]) + num;
				}
				else
				{
					floorProbeProfile.UnknownRankCount += num;
				}
			}
		}
		if (floorProbeProfile.TotalCount <= 0)
		{
			return floorProbeProfile;
		}
		ReadOnlySpan<int> readOnlySpan2;
		if (catalog.ScenarioKey == "pt-21-30")
		{
			ReadOnlySpan<int> readOnlySpan;
			switch (floor)
			{
			case 21:
				readOnlySpan = new int[1] { 1 };
				break;
			case 22:
			case 23:
				readOnlySpan = new int[2] { 1, 2 };
				break;
			case 24:
			case 25:
			case 26:
			case 27:
				readOnlySpan = new int[3] { 1, 2, 3 };
				break;
			case 28:
			case 29:
				readOnlySpan = new int[4] { 1, 2, 3, 4 };
				break;
			default:
				readOnlySpan = default;
				break;
			}
			readOnlySpan2 = readOnlySpan;
		}
		else
		{
			readOnlySpan2 = default;
		}
		ReadOnlySpan<int> readOnlySpan3 = readOnlySpan2;
		if (!readOnlySpan3.IsEmpty)
		{
			readOnlySpan2 = readOnlySpan3;
			for (int i = 0; i < readOnlySpan2.Length; i++)
			{
				int item = readOnlySpan2[i];
				floorProbeProfile.InitialRanks.Add(item);
			}
			floorProbeProfile.Available = true;
			return floorProbeProfile;
		}
		long num2 = 0L;
		foreach (KeyValuePair<int, long> item2 in from p in floorProbeProfile.RankCounts
			orderby p.Value descending, p.Key
			select p)
		{
			if (item2.Value <= 0)
			{
				break;
			}
			floorProbeProfile.InitialRanks.Add(item2.Key);
			num2 += item2.Value;
			if (num2 * 20 >= floorProbeProfile.TotalCount * 19)
			{
				break;
			}
		}
		floorProbeProfile.Available = num2 * 20 >= floorProbeProfile.TotalCount * 19;
		return floorProbeProfile;
	}

	internal static CandidateModel BuildCandidateModel(DetailedMapCatalog? catalog, HoardYieldCatalog? yield, int layoutIndex, byte floor, int spawnRoom, IReadOnlyList<int> rooms, IReadOnlyList<RawWorldPosition> observedSight, Func<int, RawWorldPosition, string> probeKey, Func<string, bool> isProbeCompleted, FloorProbeProfile? profile)
	{
		CandidateModel candidateModel = new CandidateModel();
		if (catalog == null || profile == null || !profile.Available)
		{
			return candidateModel;
		}
		HoardYieldFloorEstimate hoardYieldFloorEstimate = null;
		int i;
		if (yield != null)
		{
			HoardYieldFloorEstimate[] floorEstimates = yield.FloorEstimates;
			for (i = 0; i < floorEstimates.Length; i++)
			{
				HoardYieldFloorEstimate hoardYieldFloorEstimate2 = floorEstimates[i];
				if (hoardYieldFloorEstimate2.Floor == floor)
				{
					hoardYieldFloorEstimate = hoardYieldFloorEstimate2;
					break;
				}
			}
		}
		double num = hoardYieldFloorEstimate?.EstimatedHoardProbability ?? 0.0;
		candidateModel.ProbabilityAvailable = hoardYieldFloorEstimate != null && double.IsFinite(num) && num > 0.0;
		candidateModel.FloorHoardProbability = num;
		List<(int, string, RawWorldPosition, double)> list = new List<(int, string, RawWorldPosition, double)>();
		Dictionary<int, List<(string, RawWorldPosition, double)>> dictionary = new Dictionary<int, List<(string, RawWorldPosition, double)>>();
		Dictionary<int, List<RawWorldPosition>> dictionary2 = new Dictionary<int, List<RawWorldPosition>>();
		int num2 = Math.Max(1, Enumerable.Count(rooms, (int r) => r != spawnRoom));
		foreach (int room2 in rooms)
		{
			if (room2 == spawnRoom)
			{
				continue;
			}
			if (!catalog.TryGetRoom(layoutIndex, room2, out DetailedMapCatalogRoom room) || room == null || room.Candidates.Length == 0)
			{
				return candidateModel;
			}
			DetailedMapRoomCandidatePlan detailedMapRoomCandidatePlan = DetailedMapRoomCandidatePlanner.BuildPriorityOrder(catalog, room, floor, observedSight, int.MaxValue);
			if (!profile.RoomRanks.TryGetValue((layoutIndex, room2), out int[] ranks) || ranks.Length != room.Candidates.Length)
			{
				return candidateModel;
			}
			List<(string key, RawWorldPosition pos, double w)> points = new List<(string, RawWorldPosition, double)>(room.Candidates.Length);
			DetailedMapCatalogCandidate[] candidates = room.Candidates;
			for (i = 0; i < candidates.Length; i++)
			{
				DetailedMapCatalogCandidate detailedMapCatalogCandidate = candidates[i];
				points.Add((probeKey(room2, detailedMapCatalogCandidate.Position), detailedMapCatalogCandidate.Position, 0.0));
			}
			HashSet<int> hashSet = new HashSet<int>();
			int num3 = 0;
			for (int num4 = 0; num4 < ranks.Length; num4++)
			{
				if (ranks[num4] >= 0)
				{
					hashSet.Add(ranks[num4]);
				}
				else
				{
					num3++;
				}
			}
			double num5 = profile.UnknownRankCount;
			foreach (KeyValuePair<int, long> rankCount in profile.RankCounts)
			{
				if (!hashSet.Contains(rankCount.Key))
				{
					num5 += (double)rankCount.Value;
				}
			}
			double[] array = new double[points.Count];
			for (int num6 = 0; num6 < points.Count; num6++)
			{
				ref double reference = ref array[num6];
				double num7;
				if (ranks[num6] >= 0)
				{
					num7 = profile.RankCounts.GetValueOrDefault(ranks[num6]);
				}
				else
				{
					num7 = ((num3 > 0) ? (num5 / (double)num3) : 0.0);
				}
				reference = num7;
			}
			double num8 = array.Sum();
			if (num8 > 0.0)
			{
				for (int num9 = 0; num9 < array.Length; num9++)
				{
					array[num9] /= num8;
				}
			}
			else
			{
				for (int num10 = 0; num10 < array.Length; num10++)
				{
					array[num10] = 1.0 / (double)array.Length;
				}
			}
			for (int num11 = 0; num11 < points.Count; num11++)
			{
				points[num11] = (points[num11].key, points[num11].pos, array[num11]);
			}
			HashSet<string> hashSet2 = new HashSet<string>();
			for (int num12 = 0; num12 < points.Count; num12++)
			{
				if (ranks[num12] >= 0 && profile.InitialRanks.Contains(ranks[num12]))
				{
					hashSet2.Add(points[num12].key);
				}
			}
			int count = Math.Max(0, profile.InitialRanks.Count - hashSet2.Count);
			double centerX = ((IEnumerable<(string, RawWorldPosition, double)>)points).Average((Func<(string, RawWorldPosition, double), double>)(((string key, RawWorldPosition pos, double w) tuple) => tuple.pos.X));
			double centerZ = ((IEnumerable<(string, RawWorldPosition, double)>)points).Average((Func<(string, RawWorldPosition, double), double>)(((string key, RawWorldPosition pos, double w) tuple) => tuple.pos.Z));
			foreach (int item in (from index in Enumerable.Range(0, points.Count)
				where ranks[index] < 0
				orderby Math.Pow((double)points[index].pos.X - centerX, 2.0) + Math.Pow((double)points[index].pos.Z - centerZ, 2.0), points[index].pos.X, points[index].pos.Y, points[index].pos.Z
				select index).Take(count))
			{
				hashSet2.Add(points[item].key);
				candidateModel.UnrankedSlotCount++;
			}
			candidateModel.InitialProbeKeys.UnionWith(hashSet2);
			if (detailedMapRoomCandidatePlan.DirectCandidates.Count > 0)
			{
				List<RawWorldPosition> list2 = new List<RawWorldPosition>(detailedMapRoomCandidatePlan.DirectCandidates.Count);
				foreach (DetailedMapRoomCandidate directCandidate in detailedMapRoomCandidatePlan.DirectCandidates)
				{
					bool flag = false;
					foreach (var item2 in points)
					{
						(string, RawWorldPosition, double) current5 = item2;
						if (RawWorldPosition.CanonicallyEquals(in current5.Item2, directCandidate.Position))
						{
							flag = true;
							candidateModel.DirectProbeKeys.Add(current5.Item1);
							break;
						}
					}
					if (!flag)
					{
						return candidateModel;
					}
					list2.Add(directCandidate.Position);
				}
				dictionary2[room2] = list2;
			}
			dictionary[room2] = points;
		}
		candidateModel.ModelAvailable = true;
		double num13 = 1.0 / (double)num2;
		foreach (KeyValuePair<int, List<(string, RawWorldPosition, double)>> item3 in dictionary)
		{
			item3.Deconstruct(out i, out var value);
			int num14 = i;
			List<(string, RawWorldPosition, double)> list3 = value;
			if (dictionary2.TryGetValue(num14, out var value2) && value2.Count > 0)
			{
				double num15 = 0.0;
				foreach (var item4 in list3)
				{
					(string key, RawWorldPosition pos, double w) p = item4;
					if (value2.Any((RawWorldPosition d) => RawWorldPosition.CanonicallyEquals(in d, in p.pos)))
					{
						num15 += p.w;
					}
				}
				foreach (var item5 in list3)
				{
					(string key, RawWorldPosition pos, double w) p2 = item5;
					if (value2.Any((RawWorldPosition d) => RawWorldPosition.CanonicallyEquals(in d, in p2.pos)))
					{
						list.Add((num14, p2.key, p2.pos, (num15 > 0.0) ? (num13 * (p2.w / num15)) : (num13 / (double)value2.Count)));
					}
				}
				continue;
			}
			foreach (var item6 in list3)
			{
				list.Add((num14, item6.Item1, item6.Item2, num13 * item6.Item3));
			}
		}
		double num16 = 0.0;
		foreach (var item7 in list)
		{
			if (isProbeCompleted(item7.Item2))
			{
				num16 += num * item7.Item4;
			}
		}
		foreach (var item8 in list)
		{
			if (!isProbeCompleted(item8.Item2))
			{
				candidateModel.Points.Add(new CandidatePoint(item8.Item1, item8.Item2, item8.Item3, candidateModel.ProbabilityAvailable ? HoardRateMath.RemainingPointProbability(num, item8.Item4, num16) : 0.0, FromModel: true));
			}
		}
		return candidateModel;
	}

	internal static double ExpectedSearchSeconds(Vector3 start, IReadOnlyList<ObjectiveSite> order, Func<Vector3, Vector3, float> distance, IReadOnlyDictionary<string, double> probabilities)
	{
		double num = 1.0;
		double num2 = 0.0;
		Vector3 arg = start;
		foreach (ObjectiveSite item in order)
		{
			double num3 = ((item.Kind == ObjectiveSiteKind.Candidate) ? 3f : Math.Max(0f, item.TaskCost));
			num2 += Math.Max(0.0, num) * ((double)(distance(arg, item.Position) / 6f) + num3);
			double num4;
			if (!probabilities.TryGetValue(item.Key, out var value))
			{
				ObjectiveSiteKind kind = item.Kind;
				num4 = ((kind == ObjectiveSiteKind.HoardIndicator || kind == ObjectiveSiteKind.Hoard || (item.Kind == ObjectiveSiteKind.ConfirmedChest && item.Chest == FloorChestKind.Banded)) ? 1.0 : 0.0);
			}
			else
			{
				num4 = value;
			}
			double value2 = num4;
			num = Math.Max(0.0, num - Math.Clamp(value2, 0.0, 1.0));
			arg = item.Position;
		}
		return num2;
	}

	internal static List<RouteWorkItem> PlanRoute(Vector3 start, Vector3 terminal, Func<Vector3, Vector3, float> distance, IReadOnlyList<ObjectiveSite> mandatory, IReadOnlyList<ObjectiveSite> optional, IReadOnlyDictionary<string, double> optionalProbability, double? observedRate, bool rateAvailable)
	{
		List<Vector3> list = new List<Vector3> { start, terminal };
		List<RouteWorkItem> list2 = new List<RouteWorkItem>();
		List<ObjectiveSite> list3 = new List<ObjectiveSite>(mandatory);
		while (list3.Count > 0)
		{
			int index = -1;
			float num = float.PositiveInfinity;
			int num2 = 1;
			for (int i = 0; i < list3.Count; i++)
			{
				var (num3, num4) = CheapestInsertion(list, list3[i].Position, distance);
				if (num4 < num || (Math.Abs(num4 - num) < 0.0001f && list3[i].Key.CompareTo(list3[index].Key) < 0))
				{
					index = i;
					num = num4;
					num2 = num3;
				}
			}
			ObjectiveSite site = list3[index];
			list.Insert(num2, site.Position);
			list2.Insert(num2 - 1, new RouteWorkItem(site, num, 0.0));
			list3.RemoveAt(index);
		}
		List<ObjectiveSite> list4 = new List<ObjectiveSite>(optional);
		while (list4.Count > 0)
		{
			int index2 = -1;
			double num5 = double.NegativeInfinity;
			float extraMeters = 0f;
			int num6 = 1;
			for (int j = 0; j < list4.Count; j++)
			{
				(int Index, float ExtraMeters) tuple2 = CheapestInsertion(list, list4[j].Position, distance);
				int item = tuple2.Index;
				float item2 = tuple2.ExtraMeters;
				double num7 = CandidateRate(optionalProbability.TryGetValue(list4[j].Key, out var value) ? value : 0.0, item2);
				if (num7 > num5 || (Math.Abs(num7 - num5) < 1E-09 && list4[j].Key.CompareTo(list4[index2].Key) < 0))
				{
					index2 = j;
					num5 = num7;
					extraMeters = item2;
					num6 = item;
				}
			}
			if (rateAvailable && !(num5 > observedRate.GetValueOrDefault()))
			{
				break;
			}
			ObjectiveSite site2 = list4[index2];
			list.Insert(num6, site2.Position);
			list2.Insert(num6 - 1, new RouteWorkItem(site2, extraMeters, num5));
			list4.RemoveAt(index2);
		}
		return list2;
	}
}
