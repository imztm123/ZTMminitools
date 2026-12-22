using System;

namespace DeepDungeon.Fsd.Dalamud.GameState;

internal readonly record struct DetailedMapCatalogStatusSnapshot(bool ScenarioSupported, bool Enabled, bool Checking, bool HasValidCatalog, string? ReleaseId, int KnownSuccessorCount, int CandidateCount, DateTime? LastSuccessfulCheckUtc, bool RetryAvailable, string Message);
