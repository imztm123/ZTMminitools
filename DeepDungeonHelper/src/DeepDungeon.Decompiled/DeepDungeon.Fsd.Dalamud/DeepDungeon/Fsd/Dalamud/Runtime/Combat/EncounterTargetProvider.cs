using System;
using Dalamud.Game.ClientState.Objects.Types;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Combat;

internal sealed class EncounterTargetProvider : ICombatTargetProvider
{
	public bool TrySelect(in CombatTargetRequest request, out CombatTargetChoice choice)
	{
		choice = default;
		EncounterPlanningSnapshot snapshot = request.Snapshot;
		if ((object)snapshot != null && !snapshot.BossDead)
		{
			EncounterHintState hints = snapshot.Hints;
			if ((object)hints != null && hints.HasTargetDirective && snapshot.Territory == (ushort)Service.ClientState.TerritoryType && !(DateTime.UtcNow - snapshot.CapturedAt > TimeSpan.FromMilliseconds(500L)))
			{
				IBattleChara battleChara = null;
				EncounterHintTarget attackTarget = hints.AttackTarget;
				if ((object)attackTarget != null)
				{
					IGameObject gameObject = ((attackTarget.Id <= uint.MaxValue) ? Service.GameObjects.SearchByEntityId((uint)attackTarget.Id) : null);
					battleChara = (gameObject ?? Service.GameObjects.SearchById(attackTarget.Id)) as IBattleNpc;
					if (battleChara == null || battleChara.IsDead || !battleChara.IsTargetable || battleChara.CurrentHp == 0 || !request.Allowed(battleChara))
					{
						battleChara = null;
					}
				}
				choice = new CombatTargetChoice(battleChara, "encounter", battleChara == null);
				return true;
			}
		}
		return false;
	}

	bool ICombatTargetProvider.TrySelect(in CombatTargetRequest request, out CombatTargetChoice choice)
	{
		return TrySelect(in request, out choice);
	}
}
