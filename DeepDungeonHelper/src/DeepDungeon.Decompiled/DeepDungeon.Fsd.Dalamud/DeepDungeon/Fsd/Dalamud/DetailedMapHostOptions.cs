using System;

namespace DeepDungeon.Fsd.Dalamud;

public sealed class DetailedMapHostOptions
{
	public const string NoOnlineCatalogServiceMessage = "此构建未配置详细地图服务。";

	public Uri? CatalogBaseUri { get; }

	public bool HasOnlineCatalogService => CatalogBaseUri != null;

	public bool ContributesAnonymousEvidence { get; }

	public bool DeleteCatalogsWhenDisabled { get; }

	public DetailedMapHostOptions(Uri? catalogBaseUri, bool contributesAnonymousEvidence, bool deleteCatalogsWhenDisabled)
	{
		if (catalogBaseUri != null)
		{
			if (!catalogBaseUri.IsAbsoluteUri || !string.Equals(catalogBaseUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
			{
				throw new ArgumentException("The detailed-map catalog endpoint must be an absolute HTTPS URI.", "catalogBaseUri");
			}
			CatalogBaseUri = (catalogBaseUri.AbsoluteUri.EndsWith("/", StringComparison.Ordinal) ? catalogBaseUri : new Uri(catalogBaseUri.AbsoluteUri + "/", UriKind.Absolute));
		}
		else
		{
			CatalogBaseUri = null;
			if (contributesAnonymousEvidence)
			{
				throw new ArgumentException("Anonymous detailed-map evidence contribution requires an online catalog service.", "contributesAnonymousEvidence");
			}
		}
		ContributesAnonymousEvidence = contributesAnonymousEvidence;
		DeleteCatalogsWhenDisabled = deleteCatalogsWhenDisabled;
	}

	public DetailedMapHostOptions(Uri? catalogBaseUri, bool contributesAnonymousEvidence, bool deleteCatalogsWhenDisabled, bool supportsControlledPtSurvey)
		: this(catalogBaseUri, contributesAnonymousEvidence, deleteCatalogsWhenDisabled)
	{
		if (supportsControlledPtSurvey)
		{
			throw new ArgumentException("Controlled PT survey has been removed.", "supportsControlledPtSurvey");
		}
	}
}
