namespace DeepDungeon.Fsd.Core;

public enum SaveUse
{
	Create,
	Prepared,
	// A player-owned save, never eligible for automatic creation or deletion.
	SavedClimb
}
