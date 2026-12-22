namespace DeepDungeon.Fsd.Core;

public readonly record struct NativeTreasureCompletionSnapshot(bool InteractionActive, uint ExpectedEntityId, long EvidenceSequenceAtStart, bool EvidencePresent, uint EvidenceEntityId, long EvidenceSequence, bool NativeStateAvailable, NativeTreasureCompletionKind CompletionKind, bool IsTargetable, byte State, byte Flags, bool RetryIncompleteInteraction = false, double InteractionElapsedSeconds = 0.0, double RetryAfterSeconds = 0.0);
