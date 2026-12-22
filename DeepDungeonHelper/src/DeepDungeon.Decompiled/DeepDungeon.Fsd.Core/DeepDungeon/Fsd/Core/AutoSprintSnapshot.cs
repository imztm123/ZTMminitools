namespace DeepDungeon.Fsd.Core;

public readonly record struct AutoSprintSnapshot(
	bool Enabled,
	bool InDeepDungeon,
	bool PlayerAvailable,
	bool PlayerDead,
	bool ZoneBlocked,
	bool ActionBlocked,
	bool HasSprintBlockingStatus,
	bool PriorityOperationActive,
	double SecondsSinceZoneUnblocked,
	double SecondsSinceActionUnblocked);
