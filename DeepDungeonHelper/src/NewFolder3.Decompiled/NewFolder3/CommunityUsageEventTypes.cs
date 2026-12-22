namespace NewFolder3;

internal static class CommunityUsageEventTypes
{
	internal const string PluginActive = "plugin_active";

	internal const string FsdStarted = "fsd_started";

	internal const string DetailedMapRunStarted = "detailed_map_run_started";

	internal const string FsdCompleted = "fsd_completed";

	internal static bool IsSupported(string value)
	{
		switch (value)
		{
		case "plugin_active":
		case "fsd_started":
		case "detailed_map_run_started":
		case "fsd_completed":
			return true;
		default:
			return false;
		}
	}
}
