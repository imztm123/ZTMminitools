namespace DeepDungeon.Fsd.Core;

public readonly record struct ObjectiveArbiterSnapshot(bool BossObjective, bool VisibleBandedChest, bool KnownOrConfirmedHoard, bool RequiredHoardDiscovery, bool MandatoryHoardTerminal, bool PassageOpen, bool PassageActivationRequired, bool CombatInProgress, bool RoutineCombatAllowed, bool ActiveChestInteraction, bool RequiredChestWork = false, bool SuppressCombat = false);
