using System;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;

namespace DeepDungeon.Fsd.Dalamud;

internal readonly record struct ChestLifecycleSnapshot(uint ExpectedEntityId, DateTime InteractionStartedAtUtc, long EvidenceSequenceAtStart, long EvidenceSequence, FloorChestEvidence Evidence, NativeTreasureCompletionDecision Decision, bool AcceptanceRecorded);
