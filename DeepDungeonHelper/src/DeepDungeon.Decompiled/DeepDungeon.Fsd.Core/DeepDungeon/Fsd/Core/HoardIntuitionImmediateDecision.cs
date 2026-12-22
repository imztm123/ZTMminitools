namespace DeepDungeon.Fsd.Core;

public readonly record struct HoardIntuitionImmediateDecision(bool ShouldUse, string SkipReason)
{
	public uint? TargetSlot => ShouldUse ? HoardIntuitionImmediatePolicy.SlotIndex : null;
}
