using System;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

public readonly record struct RunFloorBoundaryTelemetry(DateTime TimestampUtc, uint JobId, uint DungeonId, int FloorsetStart, byte Floor, long FloorGeneration, bool ControlledSurvey, string Reason);
