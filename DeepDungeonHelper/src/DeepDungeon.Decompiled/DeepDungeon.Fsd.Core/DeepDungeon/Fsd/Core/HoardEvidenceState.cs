namespace DeepDungeon.Fsd.Core;

public enum HoardEvidenceState
{
	Disabled,
	AlreadyOpened,
	FloorsetMaxed,
	FloorsetDistributionExcluded,
	BlindSearch,
	IntuitionPending,
	IntuitionNoHoard,
	IntuitionWaitingForIndicator,
	IntuitionActiveUnconfirmed,
	IntuitionDirect
}
