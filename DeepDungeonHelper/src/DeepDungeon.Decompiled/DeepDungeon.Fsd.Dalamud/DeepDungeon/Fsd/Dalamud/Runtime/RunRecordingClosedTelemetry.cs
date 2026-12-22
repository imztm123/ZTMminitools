using System;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

public readonly record struct RunRecordingClosedTelemetry(DateTime StartedAtUtc, DateTime ClosedAtUtc, string FilePath, string Reason, string? ScenarioKey, bool DetailedMapActive, bool ControlledSurvey);
