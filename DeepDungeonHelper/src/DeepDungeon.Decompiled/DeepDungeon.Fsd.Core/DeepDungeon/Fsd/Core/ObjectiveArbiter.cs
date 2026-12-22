namespace DeepDungeon.Fsd.Core;

public static class ObjectiveArbiter
{
	public static ObjectiveArbiterDecision Decide(in ObjectiveArbiterSnapshot snapshot)
	{
		FloorObjectiveKind floorObjectiveKind = SelectPrimary(in snapshot);
		bool flag = floorObjectiveKind == FloorObjectiveKind.EnterPassage;
		bool flag2 = floorObjectiveKind == FloorObjectiveKind.FinishCombatBeforePassage;
		CommandChannelPermission interaction = ((snapshot.ActiveChestInteraction && floorObjectiveKind == FloorObjectiveKind.OpenVisibleBandedChest) ? CommandChannelPermission.PrimaryObjective : ((snapshot.ActiveChestInteraction && !flag2 && !flag) ? CommandChannelPermission.CompatibleSidecar : CommandChannelPermission.Blocked));
		ObjectiveChannelPermissions channels = new ObjectiveChannelPermissions((floorObjectiveKind != FloorObjectiveKind.None) ? CommandChannelPermission.PrimaryObjective : CommandChannelPermission.Blocked, (!snapshot.SuppressCombat) ? ((floorObjectiveKind == FloorObjectiveKind.DefeatBoss || floorObjectiveKind == FloorObjectiveKind.ActivatePassage || floorObjectiveKind == FloorObjectiveKind.FinishCombatBeforePassage) ? CommandChannelPermission.PrimaryObjective : ((snapshot.RoutineCombatAllowed && !flag) ? CommandChannelPermission.CompatibleSidecar : CommandChannelPermission.Blocked)) : CommandChannelPermission.Blocked, interaction, (flag && snapshot.MandatoryHoardTerminal) ? CommandChannelPermission.PrimaryObjective : CommandChannelPermission.Blocked);
		return new ObjectiveArbiterDecision(floorObjectiveKind, channels);
	}

	private static FloorObjectiveKind SelectPrimary(in ObjectiveArbiterSnapshot snapshot)
	{
		if (snapshot.BossObjective)
		{
			return FloorObjectiveKind.DefeatBoss;
		}
		if (snapshot.VisibleBandedChest)
		{
			return FloorObjectiveKind.OpenVisibleBandedChest;
		}
		if (!snapshot.MandatoryHoardTerminal && snapshot.KnownOrConfirmedHoard)
		{
			return FloorObjectiveKind.CompleteKnownHoard;
		}
		if (!snapshot.MandatoryHoardTerminal && snapshot.RequiredHoardDiscovery)
		{
			return FloorObjectiveKind.DiscoverHoard;
		}
		if (snapshot.RequiredChestWork)
		{
			return FloorObjectiveKind.OpenPlannedChest;
		}
		if (!snapshot.PassageOpen && snapshot.PassageActivationRequired)
		{
			return FloorObjectiveKind.ActivatePassage;
		}
		if (snapshot.PassageOpen && snapshot.MandatoryHoardTerminal && snapshot.CombatInProgress)
		{
			return FloorObjectiveKind.FinishCombatBeforePassage;
		}
		if (snapshot.PassageOpen && snapshot.MandatoryHoardTerminal)
		{
			return FloorObjectiveKind.EnterPassage;
		}
		return FloorObjectiveKind.None;
	}
}
