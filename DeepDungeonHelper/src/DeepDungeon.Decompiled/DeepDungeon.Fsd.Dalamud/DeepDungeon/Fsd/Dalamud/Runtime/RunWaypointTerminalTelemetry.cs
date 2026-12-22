using System;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

public readonly record struct RunWaypointTerminalTelemetry(DateTime TimestampUtc, uint JobId, uint DungeonId, int FloorsetStart, byte Floor, long FloorGeneration, bool ControlledSurvey, int RoomIndex, int WaypointIndex, string ExecutionKind, string ObjectiveType, float FromX, float FromY, float FromZ, float TargetX, float TargetY, float TargetZ, double DirectDistance, double TravelledDistance, double PureNavigationSeconds, double CombatSeconds, double FixedWaitSeconds, double OtherWaitSeconds, double UnclassifiedSeconds, int NavigationIssueCount, RunWaypointTerminalOutcome Outcome, string Reason);
