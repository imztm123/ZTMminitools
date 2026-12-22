using System;

namespace DeepDungeon.Fsd.Core;

public static class LateHoardEvidencePlanner
{
	public static EvidenceVersionAcknowledgement AcknowledgeVersion(long pendingVersion, long reconciledVersion, long consumedVersion)
	{
		long num = Math.Max(reconciledVersion, Math.Min(consumedVersion, pendingVersion));
		return new EvidenceVersionAcknowledgement(num, pendingVersion > num);
	}
}
