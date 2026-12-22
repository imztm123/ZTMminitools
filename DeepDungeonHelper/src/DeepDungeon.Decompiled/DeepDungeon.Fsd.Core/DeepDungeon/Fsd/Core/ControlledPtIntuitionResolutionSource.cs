namespace DeepDungeon.Fsd.Core;

public enum ControlledPtIntuitionResolutionSource
{
	None,
	CurrentUseHoardPresent,
	CurrentUseNoHoard,
	InheritedHoardPresent,
	InheritedNoHoardInferred,
	CurrentUseTimeoutError,
	InvalidInheritedNoHoardMessage,
	RejectedInheritedEvidence
}
