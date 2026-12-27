using System.Numerics;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Combat;

internal readonly record struct CombatTargetRequest(RunContext? Context, bool BossFloor, bool InCombat, bool PassageOpen, float Range, EncounterPlanningSnapshot? Snapshot)
{
	internal bool AllowTreasureSupport { get; init; }

	public Vector3? SightOrigin { get; init; } = null;

	public bool Allowed(IBattleChara target)
	{
		RunContext? context = Context;
		if (context == null || !context.IsCombatTargetSuppressed(target.GameObjectId))
		{
			RunContext? context2 = Context;
			if (context2 == null || context2.IsNewCombatTargetAllowed(target))
			{
				Vector3? sightOrigin = SightOrigin;
				if (sightOrigin.HasValue)
				{
					Vector3 valueOrDefault = sightOrigin.GetValueOrDefault();
					return !IsSightBlocked(valueOrDefault, target.Position);
				}
				return true;
			}
		}
		return false;
	}

	internal static bool IsSightBlocked(Vector3 position, Vector3 target)
	{
		return CombatPositionNavigation.SampleSight(position, target).Blocked;
	}
}
