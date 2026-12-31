using System;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Combat;

internal sealed class DefaultTargetProvider : ICombatTargetProvider
{
	private DateTime _nextArenaCenterReadAt;

	private int _arenaFloor = -1;

	private Vector2 _arenaCenter;

	private ulong _lastBossTargetId;

	public bool TrySelect(in CombatTargetRequest request, out CombatTargetChoice choice)
	{
		CombatTargetRequest combatTargetRequest = request;
		if (combatTargetRequest.Range <= 0f || !float.IsFinite(combatTargetRequest.Range))
		{
			choice = new CombatTargetChoice(null, "default");
			return true;
		}
		IBattleChara battleChara;
		if (combatTargetRequest.InCombat && combatTargetRequest.BossFloor)
		{
			battleChara = PickBossTarget(combatTargetRequest.Context, ((CombatTargetRequest)combatTargetRequest).Allowed);
		}
		else if (combatTargetRequest.InCombat)
		{
			IBattleChara battleChara2 = CombatTargetingHelpers.PickExcludedAggroTarget(combatTargetRequest.Context, ((CombatTargetRequest)combatTargetRequest).Allowed);
			if (battleChara2 != null)
			{
				choice = new CombatTargetChoice(battleChara2, "excluded-aggro");
				return true;
			}
			// A mob fighting somebody else is not a pull opportunity.
			bool Engaged(IBattleChara mob) => combatTargetRequest.Allowed(mob) && (CombatTargetingHelpers.IsEngaged(mob)
				|| (combatTargetRequest.Context?.FarmingPlan?.IsTeam == true && CombatTargetingHelpers.IsFighting(mob)
					&& Service.LocalPlayer is { } self && TargetsTeammate(mob.TargetObjectId, self.GameObjectId)));
			battleChara = CombatTargetingHelpers.PickHostileHighestHP(combatTargetRequest.Range, onlyInRange: true, mustBeInCombat: true, Engaged);
			if (battleChara == null)
			{
				battleChara = CombatTargetingHelpers.PickNearestAggroedHostile(Engaged);
			}
		}
		else if (request.AllowTreasureSupport && !request.PassageOpen && !request.BossFloor
			&& request.Context is { ProtectHoardRoute: true } leader && Service.LocalPlayer is { IsDead: false } player)
		{
			// Combat only: do not grant chase permission or change the hoard route.
			// PickNearestHostile can return a distant mob, so filter before selecting.
			var origin = player.Position;
			var nearby = CombatTargetingHelpers.PickNearestHostile(request.Range, out _, mob =>
				mob.CurrentHp > 0 && Vector3.DistanceSquared(origin, mob.Position) <= combatTargetRequest.Range * combatTargetRequest.Range
				&& !leader.IsPullExcluded(mob) && !leader.IsCombatTargetSuppressed(mob.GameObjectId)
				&& CombatPositionNavigation.CheckAttack(origin, mob.Position, combatTargetRequest.Range).Allowed, leader);
			choice = new CombatTargetChoice(nearby, "treasure-support");
			return true;
		}
		else if (request.PassageOpen && !request.BossFloor
			&& request.Context?.FarmingPlan is { IsTeam: true, Mode: FarmingMode.DeepProgression }
			&& Service.LocalPlayer is { IsDead: false } local)
		{
			// An engaged hostile must actually target a living teammate. Merely
			// being near the exit, or being targeted by a teammate, is insufficient.
			var origin = local.Position;
			var assist = CombatTargetingHelpers.PickHostileHighestHP(request.Range, onlyInRange: true, mustBeInCombat: true,
				mob => mob.CurrentHp > 0 && combatTargetRequest.Allowed(mob)
					&& TargetsTeammate(mob.TargetObjectId, local.GameObjectId)
					&& CombatPositionNavigation.CheckAttack(origin, mob.Position, combatTargetRequest.Range).Allowed);
			choice = new CombatTargetChoice(assist, "summit-support");
			return true;
		}
		else
		{
			battleChara = (combatTargetRequest.PassageOpen ? null : CombatTargetingHelpers.PickNearestHostile(combatTargetRequest.Range, out var _, combatTargetRequest.Allowed, combatTargetRequest.Context));
		}
		choice = new CombatTargetChoice(battleChara, "default");
		return true;
	}

	internal static bool IsTeamAttacker(IBattleChara mob, ulong selfId) =>
        CombatTargetingHelpers.IsFighting(mob) && TargetsTeammate(mob.TargetObjectId, selfId);

    private static bool TargetsTeammate(ulong targetId, ulong selfId)
	{
		if (targetId == 0 || targetId == selfId) return false;
		for (int i = 0; i < Service.PartyList.Length; i++)
		{
			var member = Service.PartyList[i];
			if (member != null && member.EntityId == targetId
				&& Service.GameObjects.SearchByEntityId(member.EntityId) is IPlayerCharacter { IsDead: false }) return true;
		}
		return false;
	}

	private IBattleChara? PickBossTarget(RunContext? context, Func<IBattleChara, bool> predicate)
	{
		DateTime utcNow = DateTime.UtcNow;
		int num = context?.Duty.Floor ?? 0;
		if (_arenaFloor != num || utcNow >= _nextArenaCenterReadAt)
		{
			_arenaFloor = num;
			_nextArenaCenterReadAt = utcNow.AddSeconds(1.0);
			_arenaCenter = CombatTargetingHelpers.BossTargetFallbackCenter(predicate);
		}
		IBattleChara battleChara = CombatTargetingHelpers.PickBossTarget(_arenaCenter, predicate);
		ulong num2 = battleChara?.GameObjectId ?? 0;
		if (num2 != _lastBossTargetId)
		{
			_lastBossTargetId = num2;
			Service.Log.Info($"[CombatAssist] Boss target floor={num}, id={num2}, hp={battleChara?.CurrentHp}, maxHp={battleChara?.MaxHp}, position={battleChara?.Position}, center={_arenaCenter}, centerSource=add-centroid, priority=lowest-max-hp-then-center");
		}
		return battleChara;
	}

	bool ICombatTargetProvider.TrySelect(in CombatTargetRequest request, out CombatTargetChoice choice)
	{
		return TrySelect(in request, out choice);
	}
}
