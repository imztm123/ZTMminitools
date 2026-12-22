namespace DeepDungeon.Fsd.Core;

public readonly record struct EntryDispatchReceipt(string Action, string Expected, string? Scope = null, string? Prompt = null);
