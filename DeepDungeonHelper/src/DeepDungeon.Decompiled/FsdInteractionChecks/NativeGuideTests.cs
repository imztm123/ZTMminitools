#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

[Collection("Language")]
public sealed class NativeGuideTests
{
    [Fact]
    public void Missing_preference_starts_guided_and_changing_it_roundtrips_existing_settings()
    {
        var existing=JsonSerializer.Deserialize<FsdSettings>("""{"Farming":{"DungeonId":3,"Mode":3,"HoardStartFloor":21},"AutoTravelToEntrance":false,"UiThemeId":"wildfire"}""")!;
        Assert.False(existing.QuickRunSetup);
        var item=PresetCatalog.Create()[2].Template with { Name="保留我的方案",Description="private test"};
        existing.Strategies.Saved.Add(item);
        existing.Strategies.UserPages.Add(new(){Name="My group",Members=[item.Name]});
        var before=JsonSerializer.Serialize(existing);
        existing.QuickRunSetup=true;
        var after=JsonSerializer.Deserialize<FsdSettings>(JsonSerializer.Serialize(existing))!;
        Assert.True(after.QuickRunSetup);
        Assert.False(after.AutoTravelToEntrance);
        Assert.Equal("wildfire",after.UiThemeId);
        Assert.Equal(StrategyBook.Export(item),StrategyBook.Export(after.Strategies.Saved.Single()));
        Assert.Equal("My group",after.Strategies.PageOf(after.Strategies.Saved.Single()).Caption());
        existing.QuickRunSetup=false;
        Assert.Equal(before,JsonSerializer.Serialize(existing));
    }

    [Fact]
    public void Changing_pages_never_requires_a_new_start_and_stop_resume_are_always_reachable()
    {
        for(int step=0;step<3;step++)
        for(int i=0;i<8;i++)
        {
            bool quick=(i&1)!=0, running=(i&2)!=0, paused=(i&4)!=0;
            Assert.Equal(quick||running||paused||step==2,GuidedRun.ShowAction(quick,step,running,paused));
        }
    }

    [Theory]
    [InlineData(FarmingMode.DeepProgression,0)]
    [InlineData(FarmingMode.Hoard,1)]
    [InlineData(FarmingMode.SpeedLeveling,2)]
    [InlineData(FarmingMode.Aetherpool,3)]
    [InlineData(FarmingMode.HoardDiscovery,3)]
    public void Revisiting_the_same_goal_preserves_specific_variants_and_player_choices(FarmingMode mode,int goal)
    {
        var f=new FarmingSettings {Mode=mode,DungeonId=1,SummitRush=true,DirectedHoard=true,HoardStartFloor=51,
            TargetHoardQuantity=12,SpeedLevelingStartFloor=51,TargetSacks=new(){{1,16173}},
            SummitRole=FixedPartyRole.Member, TreasureRole=FixedPartyRole.Member};
        var json=JsonSerializer.Serialize(f);
        Assert.Equal(goal,GuidedRun.Goal(f.Mode));
        Assert.False(GuidedRun.Choose(f,goal));
        Assert.False(GuidedRun.Choose(f,9));
        _=GuidedRun.Route(f);
        Assert.Equal(json,JsonSerializer.Serialize(f));
        Assert.Equal(goal!=3,GuidedRun.SetParty(f,true));
        Assert.Equal(goal!=3,f.PartyFor(mode).Enabled);
        Assert.Equal(12,f.TargetHoardQuantity);
        Assert.Equal(16173u,f.TargetSacks[1]);
    }

    [Theory]
    [InlineData(1u,"死者宫殿","Palace of the Dead",51,200)]
    [InlineData(2u,"天之御柱","Heaven-on-High",21,100)]
    [InlineData(3u,"正统优雷卡","Eureka Orthos",21,100)]
    [InlineData(4u,"朝圣交错路","Pilgrim's Traverse",71,100)]
    public void Dungeon_order_and_highest_entrance_are_not_confused(uint area,string zh,string en,int start,int end)
    {
        var cfg=new FsdSettings();
        var old=DdhLanguage.Current;
        try
        {
            var f=cfg.Farming;
            f.DungeonId=area; f.Mode=FarmingMode.DeepProgression;f.SummitRush=true;
            f.DeepProgressionEmergencyTakeoverEnabled=true;
            foreach(var lang in Enum.GetValues<UiLanguage>())
            {
                DdhLanguage.Select(cfg,lang);
                Assert.Equal(DdhLanguage.Text(zh,en),FsdEngine.AreaTitle(area));
                Assert.Contains($"{start}–{end}",GuidedRun.Route(f));
                Assert.False(GuidedRun.Emergency(f));
            }
            f.SummitRush=false;Assert.True(GuidedRun.Emergency(f));
            f.TeamEnabled=true;Assert.False(GuidedRun.Emergency(f));
            Assert.Contains($"1–{end}",GuidedRun.Route(f));
        }
        finally { DdhLanguage.Select(cfg,old); }
    }

    [Fact]
    public void Target_sacks_use_the_actual_route_and_distinct_icons_in_all_dungeons()
    {
        var ids=new HashSet<GuideArt.Glyph>();
        for(uint d=1;d<=4;d++)
        foreach(var sack in HoardBand.For(d))
        {
            var f=new FarmingSettings {DungeonId=d,Mode=FarmingMode.Hoard,DirectedHoard=true,TargetSacks=new(){{d,sack.Item}}};
            Assert.True(ids.Add(GuideArt.Sack(sack.Item)!.Value));
            var label=GuidedRun.Route(f);
            Assert.Contains($"{Math.Max(sack.FirstEntry,sack.First)}–{sack.Last}",label);
            if (sack.FirstEntry<sack.First)Assert.Contains($"{sack.FirstEntry}–{sack.First-1}",label);
            f.TeamEnabled=true;f.TreasureRole=FixedPartyRole.Member;
            Assert.DoesNotContain(sack.Last.ToString(),GuidedRun.Route(f));
        }
        Assert.Equal(13,ids.Count);Assert.Null(GuideArt.Sack(0));
        Assert.Null(GuideArt.Sack(16174));
        Assert.DoesNotContain(GuideArt.Glyph.Reserve,ids);
        Assert.Null(GuideArt.Concept(GuideIcons.Status));
        Assert.Null(GuideArt.Concept(27966));
    }

    [Theory]
    [InlineData(GuideArt.IconsName,576,288)]
    [InlineData(GuideArt.BannerName,1504,576)]
    public void Packaging_uses_embedded_png_resources(string key,int width,int height)
    {
        using var input=typeof(GuideArt).Assembly.GetManifestResourceStream(key)!;
        Assert.NotNull(input);
        Span<byte> header=stackalloc byte[24];input.ReadExactly(header);
        Assert.Equal(0x89,header[0]);
        Assert.Equal(width,System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[16..]));
        Assert.Equal(height,System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[20..]));
    }

    [Fact]
    public void Wider_paper_logo_has_similar_width_at_small_and_large_sizes()
    {
        string old=GuideTheme.CurrentId;
        try
        {
            foreach(int w in new[]{460,574,754,1010,1380})
            foreach(string theme in new[]{GuideTheme.DefaultId,GuideTheme.PaperId,GuideTheme.BlockId})
            {
                GuideTheme.SelectTheme(theme);
                Assert.InRange(GuideArt.TitleWidth(w)/w,.51f,.57f);
            }
        }
        finally {GuideTheme.SelectTheme(old);}
    }

    [Fact]
    public void Filters_match_the_inclusive_floor_range_without_modifying_any_rule()
    {
        var p=PresetCatalog.Create()[0].Template;
        var r=p.Rules[0] with{ First=41, Last=50 };
        var copy=StrategyBook.Export(p);
        Assert.True(FsdEngine.GuideRuleMatches(r,"41",[],[]));
        Assert.True(FsdEngine.GuideRuleMatches(r,"50",[],[]));
        Assert.False(FsdEngine.GuideRuleMatches(r,"51",[],[]));
        Assert.True(FsdEngine.GuideRuleMatches(r,"",[],[]));
        Assert.Equal(copy,StrategyBook.Export(p));
        Assert.True(FsdEngine.SearchContains("不打怪","常见问题"));
        Assert.True(FsdEngine.SearchContains("實收","目标宝藏与停止条件"));
        Assert.True(FsdEngine.SearchContains("resume","接手与续跑"));
    }

    [Theory]
    [InlineData(14f)]
    [InlineData(16f)]
    [InlineData(21f)]
    public void Header_visibility_follows_height_without_a_sticky_toggle(float em)
    {
        Assert.True(GuideArt.ShowBanner(40*em,em));
        Assert.False(GuideArt.ShowBanner(24*em,em));
        Assert.True(GuideArt.ShowBanner(25*em,em));
        Assert.True(GuideArt.ShowBanner(40*em,em));
        Assert.False(GuideArt.ShowBanner(float.NaN,em));
    }


    [Fact]
    public void Smart_mode_hides_both_custom_editors_without_losing_saved_content()
    {
        var settings=new FsdSettings();
        var book=settings.Strategies;
        Assert.True(book.Smart);
        var item=PresetCatalog.Create()[0].Template;
        book.Saved.Add(item);
        book.Rules.AddRange(item.Rules);
        var before=JsonSerializer.Serialize(book);
        foreach (var pane in Enum.GetValues<FsdEngine.Pane>())
        {
            var expected=pane is FsdEngine.Pane.Presets or FsdEngine.Pane.Rules ? FsdEngine.Pane.Strategy : pane;
            Assert.Equal(expected,FsdEngine.AvailablePane(pane,true));
            Assert.Equal(pane,FsdEngine.AvailablePane(pane,false));
        }
        book.Smart=false;
        Assert.Equal(FsdEngine.Pane.Presets,FsdEngine.AvailablePane(FsdEngine.Pane.Presets,book.Smart));
        book.Smart=true;
        Assert.Equal(before,JsonSerializer.Serialize(book));
    }

}
