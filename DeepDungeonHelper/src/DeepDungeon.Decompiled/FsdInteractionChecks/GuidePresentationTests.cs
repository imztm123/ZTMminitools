#nullable enable
using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

[Collection("Language")]
public sealed class GuidePresentationTests
{
    // SHA-256 of StrategyBook.Export taken before this UI change. Includes
    // all mode, inventory and HP conditions, labels and V6 text in each locale.
    private static readonly string[][] Exports =
    [
        [
            "51B7BA6A3AE086192A6B132F0C4855D1DA3D43D80D71B09E78DA86187EC1CF22",
            "424C6A64F05D0629D4AC0327611849535D70313A7EBBF54D267576BA3EFFCDBE",
            "4FC1C323CFB648631994F70130BE3DEED8B9C02193E8607B2B144CD37F0DE035",
            "B884E2ADB5F3F3E4391F0217BFE952B795162B37AC301E4B63D2E93DB82C3473",
            "05C8C3A0FD287288BD56494F9EE839E31F37C6CFA23A8E111FE6A7434EEAECFB"
        ],
        [
            "6842E8CE41FCD846C820E2CE250C654DDFB301E82A3273AE2DDBE4688B631D2F",
            "4D952A9E442DC49D345254B1E44F063AB0938296C371BEA56A4A1570F2BD6AB6",
            "703AAD7214ABCBCD034147FDE51DB612423EED6C0E5932D153B603B89DEB2104",
            "E04EE13CF4D212BF76100E44238E7C41DE03999C43E1CD0E3E9D15409F82127E",
            "4E980C8CDEA70B47C01AAACCA559CE2860E73A0BA16804393911ED181B1606F0"
        ],
        [
            "D78630AF6912DC7B1C7074ADA31C4C34D2862BA576D65FFC6A4D0A8C97A9885E",
            "370545FD7FDF05ED455F30A5E25223141B65D689DE4E40E6DB0CAE6826208D22",
            "19BFC37C66B3AB0D96954007D56A4377994866782C840B0544241D488BBB43A0",
            "0685516C7859B5651EA421C95952455AE97DEA64363BC727CD60FFE35A7A669B",
            "B6159F10F15F721826E85EFA9B29BA36D9522B28BC432A76CEB274F0688A5846"
        ]
    ];

    [Theory]
    [InlineData(UiLanguage.Simplified,0,"动态控时|残血自救|极限输出|收益优先|魔石清场")]
    [InlineData(UiLanguage.Traditional,1,"動態控時|殘血自救|極限輸出|收益優先|魔石清場")]
    [InlineData(UiLanguage.English,2,"Time control|Low-HP rescue|Max damage|Loot first|Magicite clear")]
    public void Scores_and_localized_traits_are_display_only(UiLanguage language,int column,string expected)
    {
        var settings=new FsdSettings();
        var old=DdhLanguage.Current;
        try
        {
            DdhLanguage.Select(settings,language);
            var styles=PresetCatalog.Create();
            Assert.Equal(expected.Split('|'),styles.Select(s=>s.Trait).ToArray());
            Assert.Equal(new[]{(5,1,5),(3,2,4),(2,5,1),(3,2,2),(4,4,3)},
                styles.Select(s=>(s.Survival,s.Speed,s.Savings)).ToArray());
            Assert.Equal(5,styles.Select(s=>s.Feature).Distinct().Count());
            Assert.Equal(5,styles.Select(s=>GuideIcons.Preset(s.Feature)).Distinct().Count());
            Assert.Equal(new[]{81,78,60,40,75},styles.Select(s=>s.Template.Rules.Length));
            for(int i=0;i<styles.Length;i++)
            {
                var style=styles[i];
                Assert.False(string.IsNullOrWhiteSpace(style.Scope));
                var json=StrategyBook.Export(style.Template);
                Assert.Equal(9,style.Template.Version);
                // Keep verifying the previous payload byte-for-byte after taking
                // off only the new event rules, their note and Summon's two
                // explicit default fallbacks (its old normal-floor behaviour).
                var original=style.Template with {
                    Version=6, Description=style.Template.Description!.Split('\n')[0],
                    Rules=style.Template.Rules.Where(r=>r.Trigger!=ItemTrigger.GoldOverflow &&
                        !(i==4 && r.Slot is 2 or 3 && r.Trigger==ItemTrigger.Default)).ToArray()
                };
                Assert.Equal(Exports[column][i],Convert.ToHexString(SHA256.HashData(
                    Encoding.UTF8.GetBytes(StrategyBook.Export(original)))));
                Assert.DoesNotContain("Feature",json);
                Assert.DoesNotContain("Survival",json);
                Assert.True(StrategyBook.TryReadPreset(json,out var preset));
                Assert.Equal(style.Template.Rules,preset!.Rules);
                Assert.True(StrategyBook.Apply(settings,preset));
                Assert.True(settings.Strategies.MatchesCurrent(settings,style.Template));
                Assert.Equal(style.Template.DungeonHp,settings.RecoveryPotionHpThresholdPercent);
                Assert.Equal(style.Template.GeneralHp,settings.GenericRecoveryPotionHpThresholdPercent);
                Assert.Single(styles,s=>settings.Strategies.MatchesCurrent(settings,s.Template));
            }
        }
        finally { DdhLanguage.Select(settings,old); }
    }

    [Fact]
    public void Functional_icons_do_not_alias_and_search_has_direct_destinations()
    {
        uint[] ids=[GuideIcons.Dungeon,GuideIcons.Mode,GuideIcons.Role,GuideIcons.Floor,GuideIcons.Layers,
            GuideIcons.Guide,GuideIcons.Offset,GuideIcons.GroundParty,GuideIcons.Sprint,GuideIcons.Speed,
            GuideIcons.Forced,GuideIcons.Knockback,GuideIcons.Hoard,GuideIcons.Intuition,GuideIcons.Status,
            GuideIcons.Shield,GuideIcons.Boots,GuideIcons.Pack,GuideIcons.Search,
            ..PresetCatalog.Create().Select(s=>GuideIcons.Preset(s.Feature))];
        Assert.Equal(ids.Length,ids.Distinct().Count());
        Assert.DoesNotContain(0u,ids);
        Assert.True(FsdEngine.SearchContains("預設","预设管理与分享"));
        Assert.True(FsdEngine.SearchContains("priority","魔陶器与专属道具规则"));
        Assert.True(FsdEngine.SearchContains("白名单","怪物名单"));
    }
}
