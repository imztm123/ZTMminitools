using System.Reflection;
using System.Runtime.CompilerServices;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Runtime;
using Xunit;
using PT=DeepDungeon.Fsd.Dalamud.GameState.PilgrimsTraverseAvailability;

namespace FsdInteractionChecks;

[Collection("Language")]
public class TwContentTests
{
    [Theory]
    [InlineData(UiLanguage.Simplified)]
    [InlineData(UiLanguage.Traditional)]
    [InlineData(UiLanguage.English)]
    public void Pt_content_depends_on_valid_data_not_interface_language(UiLanguage lang)
    {
        var oldLanguage=DdhLanguage.Current;
        var before=PT.OfflineFixture;
        var config=new FsdSettings();
        try
        {
            DdhLanguage.Select(config,lang);
            config.Farming.DungeonId=4;
            var pt=new ItemRule(4,4,1,99,2,1,ItemTrigger.Combat,7);
            var eo=pt with{Dungeon=3};
            var bundle=new StrategyPreset(5,"mixed",75,50,false,[pt,eo]);
            var only=bundle with{Name="pt",Rules=[pt]};
            var engine=(FsdEngine)RuntimeHelpers.GetUninitializedObject(typeof(FsdEngine));
            const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
            typeof(FsdEngine).GetField("_configuration",flags)!.SetValue(engine,config);
            foreach(var state in new[]{PT.Availability.Unknown,PT.Availability.Absent})
            {
                PT.OfflineFixture=state;
                foreach(uint area in new uint[]{1,2,3})Assert.True(PT.CanEnter(area));
                Assert.False(PT.CanEnter(4));
                Assert.False(PT.CanApply(only));
                Assert.True(PT.CanApply(bundle));
                Assert.False(PtEntryText.TryForDungeon(4,out _));
                Assert.False(engine.StartSelectedFarming(new FsdStartRequest()).Ok);
                Assert.Equal(4u,config.Farming.DungeonId);
                Assert.Equal(1,typeof(FsdEngine).GetMethod("GetEffectiveScenarioIndex",flags)!.Invoke(engine,null));
                Assert.Equal(4u,config.Farming.DungeonId);
                var book=new StrategyBook();
                Assert.True(book.Import(StrategyBook.Export(only)));
                Assert.True(book.Import(StrategyBook.Export(bundle)));
                Assert.True(StrategyBook.Apply(config,book.Saved.Last()));
                Assert.Equal(2,config.Strategies.Rules.Count);
                Assert.Equal(eo,config.Strategies.Find(3,4,5,2));
                Assert.Null(config.Strategies.Find(2,4,5,2));
            }
            PT.OfflineFixture=PT.Evaluate("朝聖巡禮路一","朝聖巡禮路二","光耀聚魔柄");
            Assert.True(PT.CanEnter(4));
            Assert.True(PT.CanApply(only));
            Assert.Equal(pt,config.Strategies.Find(4,4,5,2));
            if(lang==UiLanguage.Traditional)
                Assert.Equal("朝聖巡禮路##朝圣交错路",DdhLanguage.Chinese("朝圣交错路##朝圣交错路"));
        }
        finally{PT.OfflineFixture=before;DdhLanguage.Select(config,oldLanguage);}
    }

    [Fact]
    public void Traditional_title_preserves_cost_product_and_region_checks()
    {
        const string message="確定要製作光耀聚魔柄嗎？※朝聖巡禮路的聚魔裝備（武器·盾）和聚魔裝備（防具）的強化值都會減少10。";
        Assert.True(GripVendor.For(4)!.Value.MatchesPrompt(message));
        Assert.False(GripVendor.For(4)!.Value.MatchesPrompt(message.Replace("10","9")));
        Assert.False(GripVendor.For(4)!.Value.MatchesPrompt(message.Replace("朝聖巡禮路","天之御柱")));
        Assert.False(GripVendor.For(2)!.Value.MatchesPrompt(message));
    }
}
