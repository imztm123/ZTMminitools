namespace DeepDungeon.Fsd.Core;

public readonly record struct ObjectiveArbiterDecision(FloorObjectiveKind PrimaryObjective, ObjectiveChannelPermissions Channels);
