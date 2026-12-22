using System;

namespace NewFolder3;

internal sealed class NewFolder3BuildCapabilities
{
	public Uri? DetailedMapCatalogEndpoint { get; init; }

	public Uri? CommunityEvidenceEndpoint { get; init; }

	public Uri? UsageTelemetryEndpoint { get; init; }

	public Uri? LongRunLogEndpoint { get; init; }

	public bool ContributesAnonymousEvidence { get; init; }

	public bool DeleteCatalogsWhenDisabled { get; init; }

	public bool SupportsControlledPtSurvey { get; init; }

	public NewFolder3AccessGateFactory? CreateAccessGate { get; init; }

	public bool HasOnlineCatalogService => DetailedMapCatalogEndpoint != null;

	public bool HasCommunityEvidenceUpload => CommunityEvidenceEndpoint != null;

	public bool HasUsageTelemetry => UsageTelemetryEndpoint != null;

	public bool HasLongRunLogUpload => LongRunLogEndpoint != null;

	public static NewFolder3BuildCapabilities PublicNoService { get; } = new NewFolder3BuildCapabilities
	{
		DetailedMapCatalogEndpoint = null,
		CommunityEvidenceEndpoint = null,
		UsageTelemetryEndpoint = null,
		LongRunLogEndpoint = null,
		ContributesAnonymousEvidence = false,
		DeleteCatalogsWhenDisabled = false,
		SupportsControlledPtSurvey = false,
		CreateAccessGate = null
	};
}
