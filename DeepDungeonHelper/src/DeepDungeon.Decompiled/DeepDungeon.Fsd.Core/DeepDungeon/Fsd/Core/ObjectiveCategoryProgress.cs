namespace DeepDungeon.Fsd.Core;

public readonly record struct ObjectiveCategoryProgress(bool Requested, int RequiredCount, int CompletedCount, int SkippedCount, bool AuthoritativelyResolved, bool Failed, bool Deferred, bool Preempted);
