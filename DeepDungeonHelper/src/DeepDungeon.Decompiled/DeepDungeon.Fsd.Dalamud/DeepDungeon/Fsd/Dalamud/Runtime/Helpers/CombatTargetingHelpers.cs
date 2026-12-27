#nullable enable
#nullable disable warnings
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-24.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Core;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

internal static class CombatTargetingHelpers
{
	internal static bool IsFighting(IBattleChara actor) =>
		(actor.StatusFlags & StatusFlags.InCombat) != 0;

	internal static bool IsEngaged(IBattleChara actor) =>
		IsFighting(actor) && Floor.EnemyChaseHelper.IsAggroedToPlayer(actor.EntityId);

	// Player and enmity updates can arrive on different frames. Never initiate in that gap.
	internal static unsafe bool CombatActive()
	{
		if (Service.Condition[global::Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat]
			|| (Service.LocalPlayer is { } player && IsFighting(player))) return true;
		var ui = UIState.Instance();
		if (ui == null) return false;
		var rows = &ui->Hater;
		int count = Math.Clamp((int)rows->HaterCount, 0, rows->Haters.Length);
		for (int i = 0; i < count; i++)
		{
			uint id = rows->Haters[i].EntityId;
			if (id != 0 && Service.GameObjects.SearchByEntityId(id) is IBattleNpc { IsDead: false, CurrentHp: > 0 } mob
				&& IsFighting(mob)) return true;
		}
		return false;
	}

	public static IBattleChara? PickNearestHostile(float range, out bool withinRange, Func<IBattleChara, bool>? predicate = null, RunContext? pullContext = null)
	{
		var bestRisk = AggroThreat.Normal;
		float num = range * range;
		withinRange = false;
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null)
		{
			return null;
		}
		IBattleChara battleChara = null;
		float num2 = float.MaxValue;
		foreach (IGameObject gameObject in Service.GameObjects)
		{
			if (gameObject is IBattleNpc battleNpc && gameObject.ObjectKind == ObjectKind.BattleNpc && gameObject.SubKind == 5 && battleNpc.IsTargetable && !battleNpc.IsDead && (predicate == null || predicate(battleNpc)))
			{
				float num3 = gameObject.Position.X - localPlayer.Position.X;
				float num4 = gameObject.Position.Z - localPlayer.Position.Z;
				float num5 = num3 * num3 + num4 * num4;
				var risk = PriorityAggroTargeting.PullRisk(pullContext, battleNpc.NameId);
				if (battleChara == null || risk < bestRisk || (risk == bestRisk && num5 < num2))
				{
					bestRisk = risk;
					battleChara = battleNpc;
					num2 = num5;
				}
			}
		}
		if (battleChara != null)
		{
			withinRange = num2 <= num;
		}
		return battleChara;
	}

	public static IBattleChara? PickNearestHostileAnyRange()
	{
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null)
		{
			return null;
		}
		IBattleChara result = null;
		float num = float.MaxValue;
		foreach (IGameObject gameObject in Service.GameObjects)
		{
			if (gameObject is IBattleNpc battleNpc && gameObject.ObjectKind == ObjectKind.BattleNpc && gameObject.SubKind == 5 && battleNpc.IsTargetable && !battleNpc.IsDead)
			{
				float num2 = gameObject.Position.X - localPlayer.Position.X;
				float num3 = gameObject.Position.Z - localPlayer.Position.Z;
				float num4 = num2 * num2 + num3 * num3;
				if (num4 < num)
				{
					result = battleNpc;
					num = num4;
				}
			}
		}
		return result;
	}

	public unsafe static IBattleChara? PickHostileHighestHP(float range, bool onlyInRange, bool mustBeInCombat, Func<IBattleChara, bool>? predicate = null)
	{
		float num = range * range;
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null)
		{
			return null;
		}
		IBattleChara result = null;
		long num2 = -1L;
		foreach (IGameObject gameObject in Service.GameObjects)
		{
			if (!(gameObject is IBattleNpc battleNpc) || gameObject.ObjectKind != ObjectKind.BattleNpc || gameObject.SubKind != 5 || !battleNpc.IsTargetable || battleNpc.IsDead)
			{
				continue;
			}
			if (mustBeInCombat)
			{
				try
				{
					Character* address = (Character*)battleNpc.Address;
					if (address == null || !address->InCombat)
					{
						continue;
					}
					goto IL_0092;
				}
				catch
				{
				}
				continue;
			}
			goto IL_0092;
			IL_0092:
			if (onlyInRange)
			{
				float num3 = gameObject.Position.X - localPlayer.Position.X;
				float num4 = gameObject.Position.Z - localPlayer.Position.Z;
				if (num3 * num3 + num4 * num4 > num)
				{
					continue;
				}
			}
			if (battleNpc.CurrentHp > num2 && (predicate == null || predicate(battleNpc)))
			{
				num2 = battleNpc.CurrentHp;
				result = battleNpc;
			}
		}
		return result;
	}

	public static IBattleChara? PickBossTarget(Vector2 center, Func<IBattleChara, bool>? predicate)
	{
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null)
		{
			return null;
		}
		IBattleChara battleChara = null;
		BossTargetPriority other = default;
		foreach (IGameObject gameObject in Service.GameObjects)
		{
			if (gameObject is IBattleNpc battleNpc && IsBossCandidate(battleNpc, localPlayer.Position, predicate))
			{
				Vector2 vector = new Vector2(battleNpc.Position.X, battleNpc.Position.Z) - center;
				BossTargetPriority bossTargetPriority = new BossTargetPriority(battleNpc.MaxHp, vector.LengthSquared(), battleNpc.GameObjectId);
				if (battleChara == null || bossTargetPriority.Precedes(in other))
				{
					battleChara = battleNpc;
					other = bossTargetPriority;
				}
			}
		}
		return battleChara;
	}

	public static Vector2 BossTargetFallbackCenter(Func<IBattleChara, bool>? predicate)
	{
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null)
		{
			return default;
		}
		uint num = uint.MaxValue;
		Vector2 vector = default;
		int num2 = 0;
		foreach (IGameObject gameObject in Service.GameObjects)
		{
			if (gameObject is IBattleNpc battleNpc && IsBossCandidate(battleNpc, localPlayer.Position, predicate) && battleNpc.MaxHp <= num)
			{
				if (battleNpc.MaxHp < num)
				{
					num = battleNpc.MaxHp;
					vector = default;
					num2 = 0;
				}
				vector += new Vector2(battleNpc.Position.X, battleNpc.Position.Z);
				num2++;
			}
		}
		if (num2 <= 0)
		{
			return new Vector2(localPlayer.Position.X, localPlayer.Position.Z);
		}
		return vector / num2;
	}

	private unsafe static bool IsBossCandidate(IBattleNpc npc, Vector3 playerPosition, Func<IBattleChara, bool>? predicate)
	{
		if (!npc.IsTargetable || npc.IsDead || npc.CurrentHp <= 1 || npc.MaxHp == 0 || npc.SubKind != 5 || (predicate != null && !predicate(npc)))
		{
			return false;
		}
		if (new Vector2(npc.Position.X - playerPosition.X, npc.Position.Z - playerPosition.Z).LengthSquared() > 3600f)
		{
			return false;
		}
		Character* address = (Character*)npc.Address;
		if (address != null)
		{
			return address->InCombat;
		}
		return false;
	}

	public unsafe static IBattleChara? PickExcludedAggroTarget(RunContext? context, Func<IBattleChara, bool> allowed)
	{
		if (context == null || context.FarmingPlan == null || (context.FarmingPlan.Mode != FarmingMode.DeepProgression && context.FarmingPlan.Mode != FarmingMode.SpeedLeveling))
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
		IBattleChara battleChara = null;
		for (int i = 0; i < num; i++)
		{
			uint entityId = ptr2->Haters[i].EntityId;
			if (entityId != 0 && Service.GameObjects.SearchByEntityId(entityId) is IBattleNpc battleNpc && battleNpc != null && battleNpc.IsTargetable && !battleNpc.IsDead && battleNpc.CurrentHp != 0 && battleNpc.SubKind == 5 && IsFighting(battleNpc) && context.IsPullExcluded(battleNpc) && (battleChara == null || (battleNpc.CurrentHp <= battleChara.CurrentHp && (battleNpc.CurrentHp != battleChara.CurrentHp || battleNpc.GameObjectId < battleChara.GameObjectId))) && allowed(battleNpc))
			{
				battleChara = battleNpc;
			}
		}
		return battleChara;
	}

	public unsafe static IBattleChara? PickNearestAggroedHostile(Func<IBattleChara, bool> predicate)
	{
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null)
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
		if (num == 0)
		{
			return null;
		}
		Span<ulong> span = stackalloc ulong[32];
		int num2 = 0;
		for (int i = 0; i < num && i < span.Length; i++)
		{
			uint entityId = ptr2->Haters[i].EntityId;
			if (entityId != 0)
			{
				span[num2++] = entityId;
			}
		}
		if (num2 == 0)
		{
			return null;
		}
		IBattleChara result = null;
		float num3 = float.MaxValue;
		foreach (IGameObject gameObject in Service.GameObjects)
		{
			if (!(gameObject is IBattleChara battleChara) || gameObject.ObjectKind != ObjectKind.BattleNpc || gameObject.SubKind != 5 || !battleChara.IsTargetable || battleChara.IsDead)
			{
				continue;
			}
			bool flag = false;
			for (int j = 0; j < num2; j++)
			{
				if (span[j] == battleChara.EntityId && IsFighting(battleChara))
				{
					flag = true;
					break;
				}
			}
			if (flag)
			{
				float num4 = battleChara.Position.X - localPlayer.Position.X;
				float num5 = battleChara.Position.Z - localPlayer.Position.Z;
				float num6 = num4 * num4 + num5 * num5;
				if (!(num6 >= num3) && predicate(battleChara))
				{
					result = battleChara;
					num3 = num6;
				}
			}
		}
		return result;
	}

	public static IBattleChara? GetBattleCharaByGameObjectId(ulong targetId)
	{
		if (targetId == 0L)
		{
			return null;
		}
		foreach (IGameObject gameObject in Service.GameObjects)
		{
			if (gameObject is IBattleChara battleChara && gameObject.ObjectKind == ObjectKind.BattleNpc && gameObject.SubKind == 5 && !battleChara.IsDead && battleChara.IsTargetable && battleChara.GameObjectId == targetId)
			{
				return battleChara;
			}
		}
		return null;
	}
}
