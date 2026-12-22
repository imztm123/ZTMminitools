using System;
using System.Numerics;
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
			battleChara = CombatTargetingHelpers.PickHostileHighestHP(combatTargetRequest.Range, onlyInRange: true, mustBeInCombat: true, ((CombatTargetRequest)combatTargetRequest).Allowed);
			if (battleChara == null)
			{
				battleChara = CombatTargetingHelpers.PickNearestAggroedHostile(((CombatTargetRequest)combatTargetRequest).Allowed);
			}
		}
		else
		{
			battleChara = (combatTargetRequest.PassageOpen ? null : CombatTargetingHelpers.PickNearestHostile(combatTargetRequest.Range, out var _, ((CombatTargetRequest)combatTargetRequest).Allowed));
		}
		choice = new CombatTargetChoice(battleChara, "default");
		return true;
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
