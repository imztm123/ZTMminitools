using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed class EnemyChaseHelper
{
	private ulong _currentTargetId;

	private EnemyChaseTarget? _lastTarget;

	public Func<IBattleChara, bool>? CanSelectNewTarget;

	public Func<ulong, bool>? IsTargetBlocked;

	private readonly HashSet<uint> _reportedAvoidedNames = new HashSet<uint>();

	private long _nextPullRiskCheck;

	private int _lastTopologyPlayerRoomIndex = -1;

	public EnemyChaseTarget? LastTarget
	{
		get
		{
			if (_currentTargetId == 0L)
			{
				return null;
			}
			return _lastTarget;
		}
	}

	public unsafe EnemyChaseTarget? GetClearingTarget(RunContext? context, InstanceContentDeepDungeon* dd, NormalFloorGraphSnapshot? normalGraph, int playerRoomIndex, Vector3 playerPosition, out EnemyChaseAcquisitionFailure acquisitionFailure, bool allowNewTargets = true, Func<IBattleChara, bool>? canEngage = null)
	{
		acquisitionFailure = EnemyChaseAcquisitionFailure.None;
		Func<IBattleChara, bool> eligible = (IBattleChara actor) =>
			(canEngage == null || canEngage(actor)) && !IsDeprioritized(actor.GameObjectId);
		IBattleChara battleChara = PriorityAggroTargeting.Pick(context, out _, eligible)
			?? CombatTargetingHelpers.PickExcludedAggroTarget(context, eligible)
			?? PickAggroedHostileAnyRange(playerPosition, eligible);
		if (battleChara != null)
		{
			return TrackAndReturn(battleChara);
		}
		if (!allowNewTargets)
		{
			acquisitionFailure = EnemyChaseAcquisitionFailure.NoObservedHostile;
			_currentTargetId = 0uL;
			_lastTarget = null;
			return null;
		}
		if (_currentTargetId != 0L && !IsDeprioritized(_currentTargetId))
		{
			IBattleChara battleCharaByGameObjectId = CombatTargetingHelpers.GetBattleCharaByGameObjectId(_currentTargetId);
			if (battleCharaByGameObjectId != null && battleCharaByGameObjectId.IsTargetable && !battleCharaByGameObjectId.IsDead && IsNewTargetAllowed(battleCharaByGameObjectId))
			{
				var risk = PriorityAggroTargeting.PullRisk(context, battleCharaByGameObjectId.NameId);
				// Periodically recheck risky pulls without scanning the room graph every frame.
				if ((playerRoomIndex != _lastTopologyPlayerRoomIndex || (risk != AggroThreat.Normal && Environment.TickCount64 >= _nextPullRiskCheck))
					&& TryGetGraphHops(dd, normalGraph, playerRoomIndex, battleCharaByGameObjectId.Position, out var graphHops))
				{
					_nextPullRiskCheck = Environment.TickCount64 + 300;
					IBattleChara battleChara2 = PickTopologyNearestHostileAnyRange(context, dd, normalGraph, playerRoomIndex, playerPosition, out var graphHops2, out var _);
					if (battleChara2 != null)
					{
						_lastTopologyPlayerRoomIndex = playerRoomIndex;
						var alternative = PriorityAggroTargeting.PullRisk(context, battleChara2.NameId);
						if (battleChara2.GameObjectId != battleCharaByGameObjectId.GameObjectId
							&& (alternative < risk || (alternative == risk && EnemyChaseTopologyRanking.ShouldReplaceSticky(graphHops, graphHops2))))
						{
							return TrackAndReturn(battleChara2, playerRoomIndex);
						}
					}
				}
				return TrackAndReturn(battleCharaByGameObjectId);
			}
			_currentTargetId = 0uL;
			_lastTarget = null;
			_lastTopologyPlayerRoomIndex = -1;
		}
		IBattleChara battleChara3 = PickTopologyNearestHostileAnyRange(context, dd, normalGraph, playerRoomIndex, playerPosition, out var _, out acquisitionFailure);
		if (battleChara3 == null)
		{
			return null;
		}
		return TrackAndReturn(battleChara3, playerRoomIndex);
	}

	public void ReleaseTarget(ulong targetId)
	{
		if (targetId == _currentTargetId)
		{
			_currentTargetId = 0uL;
			_lastTarget = null;
			_lastTopologyPlayerRoomIndex = -1;
		}
	}

	public void Reset()
	{
		_currentTargetId = 0uL;
		_lastTarget = null;
		_lastTopologyPlayerRoomIndex = -1;
		_nextPullRiskCheck = 0;
		_reportedAvoidedNames.Clear();
	}

	private IBattleChara? PickAggroedHostileAnyRange(Vector3 playerPosition, Func<IBattleChara, bool>? canEngage)
	{
		IBattleChara result = null;
		float num = float.MaxValue;
		foreach (IGameObject gameObject in Service.GameObjects)
		{
			if (gameObject is IBattleChara battleChara && gameObject.ObjectKind == ObjectKind.BattleNpc && gameObject.SubKind == 5 && battleChara.IsTargetable && !battleChara.IsDead && CombatTargetingHelpers.IsEngaged(battleChara) && (canEngage == null || canEngage(battleChara)))
			{
				if (_currentTargetId != 0L && battleChara.GameObjectId == _currentTargetId)
				{
					return battleChara;
				}
				float num2 = DistSqXZ(battleChara.Position, playerPosition);
				if (num2 < num)
				{
					result = battleChara;
					num = num2;
				}
			}
		}
		return result;
	}

	// After surveying reachable rooms, retry non-excluded enemies even without room metadata.
	// A temporarily suppressed normal mob is not evidence that the entire floor is excluded.
	internal static IBattleChara? PickQuotaFallback(IEnumerable<IGameObject> objects, Vector3 origin,
		Func<IBattleChara, bool> excluded, Func<IBattleChara, bool> available, ulong previous, uint dungeon=0, int floor=0,
        Func<ulong,bool> exhausted=null)
	{
        IBattleChara ordinary = null, lastResort = null;
        AggroThreat ordinaryRisk=AggroThreat.Lethal, avoidedRisk=AggroThreat.Lethal;
        bool hasOrdinary = false;
        foreach (var obj in objects)
        {
            if (obj is not IBattleNpc mob || mob.ObjectKind != ObjectKind.BattleNpc || mob.SubKind != 5
                || mob.IsDead || !mob.IsTargetable || mob.CurrentHp == 0) continue;
            bool avoided=excluded(mob);
            // A brief cooldown isn't proof that only excluded enemies remain.
            // Revalidate sight/HP first so a newly reachable enemy wins at once.
            bool usable=available(mob);
            if (!avoided && (usable || exhausted?.Invoke(mob.GameObjectId)!=true)) hasOrdinary=true;
            if (!usable) continue;
            var risk=PriorityAggroTargeting.PullRisk(dungeon,floor,mob.NameId,mob.NameId==0?mob.Name?.TextValue:null);
            if (!avoided)
            {
                if (ordinary==null || risk<ordinaryRisk || risk==ordinaryRisk &&
                    DistSqXZ(origin,mob.Position)<DistSqXZ(origin,ordinary.Position))
                {
                    ordinary=mob;
                    ordinaryRisk=risk;
                }
            }
            else if (lastResort==null || risk<avoidedRisk || risk==avoidedRisk &&
                (mob.GameObjectId==previous || lastResort.GameObjectId!=previous &&
                DistSqXZ(origin,mob.Position)<DistSqXZ(origin,lastResort.Position)))
            {
                lastResort=mob;
                avoidedRisk=risk;
            }
        }
		return hasOrdinary ? ordinary : lastResort;
	}

	private bool IsNewTargetAllowed(IBattleChara target)
	{
		Func<IBattleChara, bool>? canSelectNewTarget = CanSelectNewTarget;
		if (canSelectNewTarget == null || canSelectNewTarget(target))
		{
			return true;
		}
		if (_reportedAvoidedNames.Add(target.NameId))
		{
			Service.Log.Info($"[MobPull] avoiding new target={target.GameObjectId} nameId={target.NameId} baseId={target.BaseId}");
		}
		return false;
	}

	private unsafe IBattleChara? PickTopologyNearestHostileAnyRange(RunContext? context, InstanceContentDeepDungeon* dd, NormalFloorGraphSnapshot? normalGraph, int playerRoomIndex, Vector3 playerPosition, out int graphHops, out EnemyChaseAcquisitionFailure acquisitionFailure)
	{
		graphHops = -1;
		acquisitionFailure = EnemyChaseAcquisitionFailure.None;
		if (dd == null || normalGraph == null)
		{
			acquisitionFailure = EnemyChaseAcquisitionFailure.TopologyUnavailable;
			return null;
		}
		if (!ContainsRoom(normalGraph.ReachableRooms, playerRoomIndex))
		{
			acquisitionFailure = EnemyChaseAcquisitionFailure.PlayerRoomUnavailable;
			return null;
		}
		IBattleChara battleChara = null;
		EnemyChaseCandidateRank incumbent = default;
		bool flag = false;
		bool flag2 = false;
		bool flag3 = false;
		foreach (IGameObject gameObject in Service.GameObjects)
		{
			if (!(gameObject is IBattleChara battleChara2) || gameObject.ObjectKind != ObjectKind.BattleNpc || gameObject.SubKind != 5 || !battleChara2.IsTargetable || battleChara2.IsDead || IsDeprioritized(battleChara2.GameObjectId))
			{
				continue;
			}
			if (!IsNewTargetAllowed(battleChara2))
			{
				flag3 = true;
				continue;
			}
			int roomIndexForPosition = RoomGraph.GetRoomIndexForPosition(dd, battleChara2.Position, normalGraph.ReachableRooms, -1);
			if (roomIndexForPosition < 0)
			{
				flag = true;
				continue;
			}
			int num = normalGraph.RoomDistances[playerRoomIndex, roomIndexForPosition];
			if (num < 0 || num >= 999)
			{
				flag2 = true;
				continue;
			}
			EnemyChaseCandidateRank candidate = new EnemyChaseCandidateRank(num, DistSqXZ(battleChara2.Position, playerPosition), battleChara2.GameObjectId, PriorityAggroTargeting.PullRisk(context, battleChara2.NameId));
			if (battleChara == null || EnemyChaseTopologyRanking.IsBetter(in candidate, in incumbent))
			{
				battleChara = battleChara2;
				incumbent = candidate;
				graphHops = num;
			}
		}
		if (battleChara == null)
		{
			if (flag)
			{
				acquisitionFailure = EnemyChaseAcquisitionFailure.TargetRoomUnavailable;
			}
			else if (flag2)
			{
				acquisitionFailure = EnemyChaseAcquisitionFailure.TargetRoomUnreachable;
			}
			else
			{
				acquisitionFailure = (flag3 ? EnemyChaseAcquisitionFailure.Excluded : EnemyChaseAcquisitionFailure.NoObservedHostile);
			}
		}
		return battleChara;
	}

	private unsafe static bool TryGetGraphHops(InstanceContentDeepDungeon* dd, NormalFloorGraphSnapshot? normalGraph, int playerRoomIndex, Vector3 targetPosition, out int graphHops)
	{
		graphHops = -1;
		if (dd == null || normalGraph == null || !ContainsRoom(normalGraph.ReachableRooms, playerRoomIndex))
		{
			return false;
		}
		int roomIndexForPosition = RoomGraph.GetRoomIndexForPosition(dd, targetPosition, normalGraph.ReachableRooms, -1);
		if (roomIndexForPosition < 0)
		{
			return false;
		}
		graphHops = normalGraph.RoomDistances[playerRoomIndex, roomIndexForPosition];
		if (graphHops >= 0)
		{
			return graphHops < 999;
		}
		return false;
	}

	private static bool ContainsRoom(IReadOnlyList<int> rooms, int roomIndex)
	{
		for (int i = 0; i < rooms.Count; i++)
		{
			if (rooms[i] == roomIndex)
			{
				return true;
			}
		}
		return false;
	}

	public static bool IsAggroedToPlayer(ulong targetId)
	{
		return ReadAggro(targetId) == true;
	}

	public static int CountAggroedHostiles()
	{
		if (Service.GameObjects == null)
		{
			return 0;
		}
		int count = 0;
		foreach (IGameObject gameObject in Service.GameObjects)
		{
			if (gameObject is IBattleChara battleChara
				&& gameObject.ObjectKind == ObjectKind.BattleNpc
				&& gameObject.SubKind == 5
				&& battleChara.IsTargetable
				&& !battleChara.IsDead
				&& battleChara.CurrentHp > 0
				&& CombatTargetingHelpers.IsEngaged(battleChara))
			{
				count++;
			}
		}
		return count;
	}

	internal unsafe static bool? ReadAggro(ulong targetId)
	{
		if (targetId == 0L)
		{
			return null;
		}
		UIState* ptr = UIState.Instance();
		if (ptr == null)
		{
			return null;
		}
		Hater* ptr2 = &ptr->Hater;
		int num = Math.Clamp(ptr2->HaterCount, 0, 32);
		for (int i = 0; i < num; i++)
		{
			if (ptr2->Haters[i].EntityId == targetId)
			{
				return true;
			}
		}
		return false;
	}

	private bool IsDeprioritized(ulong targetId)
	{
		return IsTargetBlocked?.Invoke(targetId) ?? false;
	}

	private EnemyChaseTarget TrackAndReturn(IBattleChara target, int? playerRoom = null)
	{
		if (target.GameObjectId != _currentTargetId)
		{
			_currentTargetId = target.GameObjectId;
			_lastTopologyPlayerRoomIndex = playerRoom ?? (-1);
		}
		EnemyChaseTarget enemyChaseTarget = new EnemyChaseTarget(target.GameObjectId, target.Position);
		_lastTarget = enemyChaseTarget;
		return enemyChaseTarget;
	}

	private static float DistSqXZ(Vector3 a, Vector3 b)
	{
		float num = a.X - b.X;
		float num2 = a.Z - b.Z;
		return num * num + num2 * num2;
	}
}
