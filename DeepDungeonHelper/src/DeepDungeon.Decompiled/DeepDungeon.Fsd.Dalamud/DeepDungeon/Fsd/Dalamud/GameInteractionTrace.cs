namespace DeepDungeon.Fsd.Dalamud;

internal readonly record struct GameInteractionTrace(byte? NativeKind = null, bool? RangeAllowed = null, bool NativeCallEntered = false, ulong? RawReturn = null);
