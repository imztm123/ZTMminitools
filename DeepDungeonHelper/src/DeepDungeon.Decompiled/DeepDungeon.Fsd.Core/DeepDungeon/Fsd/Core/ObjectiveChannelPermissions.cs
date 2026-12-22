namespace DeepDungeon.Fsd.Core;

public readonly record struct ObjectiveChannelPermissions(CommandChannelPermission Movement, CommandChannelPermission Combat, CommandChannelPermission Interaction, CommandChannelPermission Transition);
