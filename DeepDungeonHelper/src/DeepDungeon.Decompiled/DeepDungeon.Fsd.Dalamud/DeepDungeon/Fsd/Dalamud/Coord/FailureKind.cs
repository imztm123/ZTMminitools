namespace DeepDungeon.Fsd.Dalamud.Coord;

internal enum FailureKind
{
	Retryable,
	Unreachable,
	Blocked,
	Terminal,
	PassageRemoved,
	PassageUnobserved,
	PassageNoTransfer,
	ProbeNoStand
}
