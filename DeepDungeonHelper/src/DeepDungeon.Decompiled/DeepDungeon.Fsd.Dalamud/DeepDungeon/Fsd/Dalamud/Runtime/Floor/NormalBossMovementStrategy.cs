using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed class NormalBossMovementStrategy(FloorExplorationController floor) : IBossMovementStrategy
{
	public string Name => "mechanics";

	public bool SuppressCombatItems => false;

	public bool RequestsNorthCamera => false;

	public void Start()
	{
	}

	public unsafe string? Update(InstanceContentDeepDungeon* dungeon)
	{
		EncounterReadiness readiness = floor.GetBossReadiness();
		if (readiness.Kind == EncounterReadinessKind.Approach && Service.Condition[ConditionFlag.InCombat])
		{
			readiness = new EncounterReadiness(EncounterReadinessKind.Faulted, "Combat started before the supported boss module became ready.", readiness.ObservedAt);
		}
		if (readiness.Kind == EncounterReadinessKind.Ready)
		{
			if (floor.UpdateBossEncounter(dungeon))
			{
				floor.Boss.ReportMechanicReadiness(readiness);
				return null;
			}
			readiness = new EncounterReadiness(EncounterReadinessKind.Faulted, "Mechanic coordination is unavailable.", readiness.ObservedAt);
		}
		floor.Boss.ReportMechanicReadiness(readiness);
		if (readiness.Kind == EncounterReadinessKind.Approach)
		{
			floor.Boss.UpdateApproach(dungeon);
			return "Boss floor - approaching supported module load range";
		}
		floor.CancelCoordMovement();
		return "Boss floor - " + readiness.Kind.ToString().ToLowerInvariant() + ": " + readiness.Detail;
	}

	public void Stop()
	{
		floor.CancelCoordMovement();
	}
}
