using DeepDungeon.Fsd.Core;

namespace NewFolder3;

internal static class CommunityUsageTelemetryScenarios
{
	internal static string? MapScenarioIndex(int scenarioIndex)
	{
		switch (scenarioIndex)
		{
		case 0:
		case 2:
			return "pt-21-30";
		case 1:
		case 3:
			return DetailedMapScenarioCatalog.PilgrimsTraverse31To40.Key;
		default:
			return null;
		}
	}
}
