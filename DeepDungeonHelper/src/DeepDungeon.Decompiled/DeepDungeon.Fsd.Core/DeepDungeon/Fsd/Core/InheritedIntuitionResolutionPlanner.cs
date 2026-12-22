using System;

namespace DeepDungeon.Fsd.Core;

public static class InheritedIntuitionResolutionPlanner
{
	public static InheritedIntuitionResolutionDecision Decide(InheritedIntuitionEvidenceKind evidence, int elapsedMilliseconds, int resolutionWindowMilliseconds)
	{
		int num = Math.Max(0, elapsedMilliseconds);
		int num2 = Math.Max(0, resolutionWindowMilliseconds);
		switch (evidence)
		{
		case InheritedIntuitionEvidenceKind.HoardPresent:
			return new InheritedIntuitionResolutionDecision(Terminal: true, HoardPresent: true, NoHoard: false, IsError: false, InheritedIntuitionResolutionSource.HoardPresent, num);
		case InheritedIntuitionEvidenceKind.NoHoard:
			return new InheritedIntuitionResolutionDecision(Terminal: true, HoardPresent: false, NoHoard: false, IsError: true, InheritedIntuitionResolutionSource.InvalidNoHoardMessage, num);
		case InheritedIntuitionEvidenceKind.Rejected:
			return new InheritedIntuitionResolutionDecision(Terminal: true, HoardPresent: false, NoHoard: false, IsError: true, InheritedIntuitionResolutionSource.RejectedEvidence, num);
		default:
			if (num >= num2)
			{
				return new InheritedIntuitionResolutionDecision(Terminal: true, HoardPresent: false, NoHoard: true, IsError: false, InheritedIntuitionResolutionSource.NoHoardInferred, num);
			}
			return new InheritedIntuitionResolutionDecision(Terminal: false, HoardPresent: false, NoHoard: false, IsError: false, InheritedIntuitionResolutionSource.None, num);
		}
	}
}
