using System;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

public readonly record struct RunFloorTerminalTelemetry(DateTime ObservedAtUtc, DateTime StableStartedAtUtc, DateTime StableMeasurementEndedAtUtc, uint JobId, uint DungeonId, int FloorsetStart, byte Floor, long FloorGeneration, bool ControlledSurvey, bool NormalMobFloor, bool PassageCommitObserved, bool HoardOrIntelExecutionStarted, bool HoardOpenedThisFloor, int NavigationIssueCount, double UnclassifiedSeconds, double StableBaselineSeconds, RunFloorTerminalOutcome Outcome, string Reason);
