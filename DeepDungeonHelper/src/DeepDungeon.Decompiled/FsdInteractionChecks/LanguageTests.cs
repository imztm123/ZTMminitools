using System.Reflection;
using System.Text.Json;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

[CollectionDefinition("Language", DisableParallelization = true)]
public sealed class LanguageCollection { }

[Collection("Language")]
public sealed class LanguageTests
{
	[Fact]
	public void CanSwitchWithoutChangingRecordedResultsOrItemIds()
	{
		bool original = DdhLanguage.English;
		try
		{
			var s = new FsdSettings { UseEnglishUi = true };
			DdhLanguage.English = JsonSerializer.Deserialize<FsdSettings>(JsonSerializer.Serialize(s))!.UseEnglishUi;
			var labels = typeof(FsdEngine).GetProperty("FarmingDungeonLabels", BindingFlags.NonPublic | BindingFlags.Static)!;
			Assert.Equal("Eureka Orthos", ((string[])labels.GetValue(null)!)[3]);
			Assert.Equal("Test message", RemoteMessage.Test.Subject);
			Assert.Equal("Complete", HarvestRecord.Display("已完成"));
			var item = GenericRecoveryPotionCatalog.GetOption(38956);
			Assert.Equal("Eureka Orthos", item.Hint);
			DdhLanguage.English = false;
			Assert.Equal("正统优雷卡", ((string[])labels.GetValue(null)!)[3]);
			Assert.Equal("已完成", HarvestRecord.Display("已完成"));
			Assert.Equal(item.ItemId, GenericRecoveryPotionCatalog.GetOption(38956).ItemId);
			Assert.Equal("测试消息", RemoteMessage.Test.Subject);
		}
		finally { DdhLanguage.English = original; }
	}
}
