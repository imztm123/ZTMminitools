namespace DeepDungeon.Fsd.Core;

public readonly record struct EntryFacts(bool Transitioning, bool InDuty, uint DungeonId, int Floor, EntryUiKind Ui, bool SourceSelected, bool QueuePending, bool QueueMatches, bool SoloParty);
