namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

internal readonly record struct EntryResult(EntryOutcome Outcome, int Slot, int Floor, string Reason);
