namespace DeepDungeon.Fsd.Core;

public readonly record struct InheritedIntuitionResolutionDecision(bool Terminal, bool HoardPresent, bool NoHoard, bool IsError, InheritedIntuitionResolutionSource Source, int ElapsedMilliseconds);
