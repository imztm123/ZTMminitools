using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Map;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal static class NavDebug
{
	private static NavigationSurface? _gotoNav;

	private static NavBitmap? _gotoMap;

	private static Vector3 _gotoDest;

	private static string _gotoStatus = "";

	private static int _gotoFloor = -1;

	internal unsafe static string StartGoto(Vector3 dest)
	{
		StopGoto("");
		InstanceContentDeepDungeon* instanceContentDeepDungeon = EventFramework.Instance()->GetInstanceContentDeepDungeon();
		if (instanceContentDeepDungeon == null)
		{
			return "not inside a deep dungeon";
		}
		Vector3 vector = Service.LocalPlayer?.Position ?? Vector3.Zero;
		if (!PrepareNavigation(instanceContentDeepDungeon))
		{
			return FloorMap.Error;
		}
		_gotoDest = new Vector3(dest.X, vector.Y, dest.Z);
		_gotoStatus = "armed";
		return _gotoStatus;
	}

	private unsafe static bool PrepareNavigation(InstanceContentDeepDungeon* dd)
	{
		_gotoMap = null;
		FloorMapKey? floorMapKey = FloorMapKey.For(dd);
		if (floorMapKey.HasValue)
		{
			FloorMapKey valueOrDefault = floorMapKey.GetValueOrDefault();
			FloorMap floorMap = FloorMap.Get(valueOrDefault, 0);
			if (floorMap == null)
			{
				return false;
			}
			_gotoMap = NavBitmap.Create(floorMap, dd);
		}
		_gotoNav = new NavigationSurface(() => _gotoMap, null, () => (EncounterPlanningSnapshot?)null);
		_gotoFloor = dd->Floor;
		return true;
	}

	internal static void StopGoto(string status)
	{
		_gotoNav?.Dispose();
		_gotoNav = null;
		_gotoMap = null;
		_gotoStatus = status;
	}

	internal static void Tick()
	{
		NavigationSurface gotoNav = _gotoNav;
		if (gotoNav == null)
		{
			return;
		}
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null)
		{
			StopGoto("no-player");
			return;
		}
		NavigationState navigationState = gotoNav.Navigate(_gotoDest, localPlayer.Position, 0.5f);
		_gotoStatus = (string.IsNullOrEmpty(gotoNav.Failure) ? navigationState.ToString() : $"{navigationState} ({gotoNav.Failure})");
		if (navigationState != NavigationState.Moving && !gotoNav.PlanningPending)
		{
			StopGoto(_gotoStatus);
		}
	}

	internal unsafe static object Build()
	{
		InstanceContentDeepDungeon* instanceContentDeepDungeon = EventFramework.Instance()->GetInstanceContentDeepDungeon();
		if (instanceContentDeepDungeon == null)
		{
			return new
			{
				ok = false,
				error = "not inside a deep dungeon"
			};
		}
		FloorMapKey? floorMapKey = FloorMapKey.For(instanceContentDeepDungeon);
		FloorMapKey valueOrDefault;
		FloorMap floorMap;
		NavBitmap navBitmap;
		ushort[] roomFlags;
		Dictionary<string, int> dictionary;
		List<object> list;
		int num;
		int num2;
		int num3;
		int num4;
		object movement;
		NavigationSurface navigation;
		IPlayerCharacter player;
		Vector3 finalDestination;
		List<Vector3> list2;
		bool flag3;
		Vector3 hitPoint;
		CombatSight combatSight;
		int num6;
		if (floorMapKey.HasValue)
		{
			valueOrDefault = floorMapKey.GetValueOrDefault();
			floorMap = FloorMap.Get(valueOrDefault, 0);
			if (floorMap == null)
			{
				return new
				{
					ok = false,
					error = FloorMap.Error
				};
			}
			navBitmap = NavBitmap.Create(floorMap, instanceContentDeepDungeon);
			roomFlags = navBitmap.RoomFlags;
			dictionary = new Dictionary<string, int>();
			BGCollisionModule* bGCollisionModule = Framework.Instance()->BGCollisionModule;
			Scene* ptr;
			if (bGCollisionModule == null)
			{
				ptr = null;
			}
			else
			{
				ptr = ((bGCollisionModule->SceneManager == null) ? null : bGCollisionModule->SceneManager->FirstScene->Scene);
			}
			if (ptr != null)
			{
				NodeEnumerator<Collider> colliders = ptr->Colliders;
				while (colliders.MoveNext())
				{
					Collider* current = colliders.Current;
					if (current != null)
					{
						string key = $"0x{current->ObjectMaterialValue:X}{(((current->VisibilityFlags & 1) != 0) ? "+" : "-")}";
						dictionary[key] = ((!dictionary.TryGetValue(key, out var value)) ? 1 : (value + 1));
					}
				}
			}
			list = new List<object>();
			num = 0;
			num2 = 0;
			num3 = 0;
			num4 = 0;
			List<Vector3> path = new List<Vector3>();
			for (int i = 0; i < roomFlags.Length; i++)
			{
				if (roomFlags[i] == 0)
				{
					continue;
				}
				foreach (var (num5, roomFlags2, roomFlags3, value2) in Neighbors(i))
				{
					if (num5 >= roomFlags.Length || roomFlags[num5] == 0)
					{
						continue;
					}
					bool flag = ((uint)roomFlags[i] & (uint)roomFlags2) != 0 && ((uint)roomFlags[num5] & (uint)roomFlags3) != 0;
					if (!MapPos.TryGetRoomCenter(instanceContentDeepDungeon, i, out var center) || !MapPos.TryGetRoomCenter(instanceContentDeepDungeon, num5, out var center2))
					{
						num4++;
						continue;
					}
					bool flag2 = GridAStar.TryFindPath(navBitmap, center, center2, path);
					if (flag2 == flag)
					{
						num++;
						continue;
					}
					if (flag)
					{
						num2++;
					}
					else
					{
						if (RoomGraph.IsRoomReachable(instanceContentDeepDungeon, i, num5))
						{
							num++;
							continue;
						}
						num3++;
					}
					list.Add(new
					{
						edge = $"{i}{value2}{num5}",
						flagOpen = flag,
						navReachable = flag2,
						verdict = (flag ? "overblocked" : "leak")
					});
				}
			}
			movement = null;
			navigation = NavDiag.Navigation;
			if (navigation != null)
			{
				player = Service.LocalPlayer;
				if (player != null)
				{
					finalDestination = navigation.FinalDestination;
					list2 = new List<Vector3>();
					flag3 = GridAStar.TryFindPath(navBitmap, player.Position, finalDestination, list2);
					Vector3 vector = list2.FirstOrDefault((Vector3 p) => Vector2.DistanceSquared(new Vector2(p.X, p.Z), new Vector2(player.Position.X, player.Position.Z)) > 0.01f);
					Vector3 origin = player.Position + Vector3.UnitY;
					Vector3 end = new Vector3(vector.X, player.Position.Y + 1f, vector.Z);
					hitPoint = Vector3.Zero;
					combatSight = ((flag3 && vector != default(Vector3)) ? CombatPositionNavigation.SightBetween(origin, end, out hitPoint) : CombatSight.Unknown);
					if (flag3)
					{
						Vector3 vector2 = vector;
						Vector3 hitPoint2 = default;
						if (vector2 != hitPoint2)
						{
							num6 = (int)CombatPositionNavigation.SightBetween(origin, end, out hitPoint2, player.HitboxRadius);
							goto IL_03e5;
						}
					}
					num6 = 0;
					goto IL_03e5;
				}
			}
			goto IL_049a;
		}
		return new
		{
			ok = true,
			floor = instanceContentDeepDungeon->Floor,
			terrain = "BMR encounter arena"
		};
		IL_03e5:
		CombatSight combatSight2 = (CombatSight)num6;
		movement = new
		{
			player = Point(player.Position),
			destination = Point(finalDestination),
			commanded = Point(navigation.CommandedTarget),
			InputEnabled = navigation.InputEnabled,
			Status = navigation.Status,
			Failure = navigation.Failure,
			Solver = navigation.Solver,
			LegIndex = navigation.LegIndex,
			found = flag3,
			roomFlags = roomFlags,
			route = list2.Take(12).Select(Point).ToArray(),
			pointSight = combatSight.ToString(),
			pointHit = ((combatSight == CombatSight.Blocked) ? Point(hitPoint) : null),
			sweptSight = combatSight2.ToString(),
			clearance = player.HitboxRadius
		};
		goto IL_049a;
		IL_049a:
		uint territoryType = Service.ClientState.TerritoryType;
		byte deepDungeonId = instanceContentDeepDungeon->DeepDungeonId;
		byte floor = instanceContentDeepDungeon->Floor;
		int layout = valueOrDefault.Layout;
		byte activeLayoutIndex = instanceContentDeepDungeon->ActiveLayoutIndex;
		byte layoutInitializationType = instanceContentDeepDungeon->LayoutInitializationType;
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		return new
		{
			ok = true,
			territory = territoryType,
			dungeon = deepDungeonId,
			floor = floor,
			tileset = layout,
			activeLayoutIndex = activeLayoutIndex,
			layoutInitializationType = layoutInitializationType,
			playerInTerrain = (localPlayer != null && navBitmap.ContainsWorld(localPlayer.Position)),
			terrainSource = floorMap.Source,
			sourcePixelSize = floorMap.SourcePixelSize,
			terrainWidth = floorMap.Width,
			terrainHeight = floorMap.Height,
			playerRoom = RoomGraph.GetLocalPlayerRoomIndex(instanceContentDeepDungeon),
			rooms = roomFlags.Count((ushort f) => f != 0),
			painted = navBitmap.ClosedBoxes,
			matched = num,
			overblocked = num2,
			leaks = num3,
			skipped = num4,
			anomalies = list,
			movement = movement,
			census = dictionary,
			navgoto = _gotoStatus
		};
		static object Point(Vector3 p)
		{
			return new
			{
				x = p.X,
				y = p.Y,
				z = p.Z
			};
		}
	}

	private static IEnumerable<(int j, InstanceContentDeepDungeon.RoomFlags a, InstanceContentDeepDungeon.RoomFlags b, char dir)> Neighbors(int i)
	{
		if (i / 5 < 4)
		{
			yield return (j: i + 5, a: InstanceContentDeepDungeon.RoomFlags.ConnectionS, b: InstanceContentDeepDungeon.RoomFlags.ConnectionN, dir: 'S');
		}
		if (i % 5 < 4)
		{
			yield return (j: i + 1, a: InstanceContentDeepDungeon.RoomFlags.ConnectionE, b: InstanceContentDeepDungeon.RoomFlags.ConnectionW, dir: 'E');
		}
	}
}
