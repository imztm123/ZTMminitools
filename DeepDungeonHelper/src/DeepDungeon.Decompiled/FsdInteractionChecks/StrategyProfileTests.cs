#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

[Collection("Language")]
public sealed class StrategyProfileTests
{
    private static FsdSettings Example()
    {
        var c=new FsdSettings();
        Assert.True(StrategyBook.Apply(c,PresetCatalog.Create()[0].Template));
        c.Strategies.Allow="12,宝箱怪";
        c.Strategies.Avoid="999,尤弥尔";
        c.AutoUseGenericRecoveryPotion=true;
        c.AutoUseRecoveryPotion=false;
        c.GenericRecoveryPotionItemId=4553;
        c.RecoveryPotionHpThresholdPercent=64;
        c.GenericRecoveryPotionHpThresholdPercent=35;
        return c;
    }

    private static StrategyPreset Share(FsdSettings c)=>StrategyBook.Capture(c," 自定义 A ","简介",new(1,5,4));

    [Theory]
    [InlineData(UiLanguage.Simplified)]
    [InlineData(UiLanguage.Traditional)]
    [InlineData(UiLanguage.English)]
    public void Import_stores_a_complete_preset_without_activating_it(UiLanguage language)
    {
        var c=Example();
        var old=DdhLanguage.Current;
        try
        {
            var p=Share(c);
            var code=StrategyBook.Export(p);
            Assert.Equal(9,p.Version);
            Assert.DoesNotContain("Icon",code);
            var dest=new FsdSettings();
            DdhLanguage.Select(dest,language);
            var book=dest.Strategies;
            book.Allow="keep";book.Avoid="old";
            var before=StrategyBook.Export(Share(dest));
            Assert.True(book.Import(code));
            Assert.False(book.Import(code));
            var copy=Assert.Single(book.Saved);
            Assert.Equal(before,StrategyBook.Export(Share(dest)));
            Assert.Equal("自定义 A",copy.Name);
            Assert.Equal(new PresetRatings(1,5,4),copy.Ratings);
            Assert.Equal(code,StrategyBook.Export(copy));
            Assert.True(StrategyBook.Apply(dest,copy));
            Assert.True(book.MatchesCurrent(dest,copy));
            Assert.Equal(c.Strategies.Allow,book.Allow);
            Assert.Equal(c.Strategies.Avoid,book.Avoid);
            Assert.Equal(4553u,dest.GenericRecoveryPotionItemId);
            Assert.True(dest.AutoUseGenericRecoveryPotion);
            Assert.False(dest.AutoUseRecoveryPotion);
            Assert.Equal(64,dest.RecoveryPotionHpThresholdPercent);
            Assert.Equal(35,dest.GenericRecoveryPotionHpThresholdPercent);
            Assert.Equal(c.Strategies.Rules,book.Rules);
            Assert.True(book.MatchesCurrent(dest,copy with {Ratings=new(5,5,5)}));
            book.Avoid="";
            Assert.False(book.MatchesCurrent(dest,copy));
            Assert.True(StrategyBook.Apply(dest,copy));
            dest.AutoUseGenericRecoveryPotion=false;
            Assert.False(book.MatchesCurrent(dest,copy));
            var rename=copy.WithDetails("Custom B","New description");
            Assert.Equal(9,rename.Version);
            Assert.True(book.Store(rename,copy));
            Assert.Equal(copy.Ratings,book.Saved[0].Ratings);
            var loaded=JsonSerializer.Deserialize<FsdSettings>(JsonSerializer.Serialize(dest))!;
            Assert.Equal(StrategyBook.Export(rename),StrategyBook.Export(loaded.Strategies.Saved.Single()));
        }
        finally{DdhLanguage.Select(c,old);}
    }

    [Fact]
    public void Every_legacy_version_keeps_local_lists_and_potion_choice()
    {
        for(int version=1; version<=7; version++)
        {
            var c=Example();
            var old=new StrategyPreset(version,"Legacy",42,31,false,[]);
            var json=StrategyBook.Export(old);
            Assert.DoesNotContain("Ratings",json);
            Assert.DoesNotContain("Enemies",json);
            Assert.DoesNotContain("Recovery",json);
            Assert.True(c.Strategies.Import(json));
            Assert.True(StrategyBook.Apply(c,c.Strategies.Saved.Single()));
            Assert.Equal("12,宝箱怪",c.Strategies.Allow);
            Assert.Equal("999,尤弥尔",c.Strategies.Avoid);
            Assert.Equal(4553u,c.GenericRecoveryPotionItemId);
            Assert.False(c.AutoUseRecoveryPotion);
            Assert.True(c.AutoUseGenericRecoveryPotion);
            Assert.Equal(42,c.RecoveryPotionHpThresholdPercent);
            Assert.Equal(31,c.GenericRecoveryPotionHpThresholdPercent);
            Assert.True(c.Strategies.MatchesCurrent(c,old));
        }
    }

    [Fact]
    public void Omitted_fields_do_not_clear_and_explicit_empty_lists_clear_only_after_apply()
    {
        var c=Example();
        var partial=StrategyBook.Capture(c,"My preset",null,new(3,3,3),false,false);
        Assert.Null(partial.Recovery);
        Assert.Null(partial.Enemies);
        Assert.Equal(9,partial.Version);
        c.Strategies.Allow="current";
        c.GenericRecoveryPotionItemId=4551;
        Assert.True(StrategyBook.Apply(c,partial));
        Assert.Equal("current",c.Strategies.Allow);
        Assert.Equal(4551u,c.GenericRecoveryPotionItemId);
        var clear=partial with {Enemies=new("","")};
        Assert.True(c.Strategies.Import(StrategyBook.Export(clear)));
        Assert.Equal("current",c.Strategies.Allow);
        Assert.True(StrategyBook.Apply(c,clear));
        Assert.Empty(c.Strategies.Allow);
        Assert.Empty(c.Strategies.Avoid);
    }

    [Fact]
    public void Bad_extensions_never_partially_apply_or_silently_substitute_a_potion()
    {
        var c=Example();var p=Share(c);var book=c.Strategies;
        foreach(var invalid in new[]{
            p with {Version=7},p with {Ratings=new(0,2,5)},p with {Ratings=new(5,6,3)},
            p with {Ratings=new(2,2,-1)},p with{Enemies=new(null!,"")},
            p with {Enemies=new(new string('x',1601),"")},p with {Enemies=new("hey","x\nz")},
            p with {Recovery=new(true,true,0)},p with {Recovery=new(false,false,999999)}
        })
        {
            var before=JsonSerializer.Serialize(c);
            Assert.False(StrategyBook.Apply(c,invalid));
            Assert.False(book.Import(StrategyBook.Export(invalid)));
            Assert.Equal(before,JsonSerializer.Serialize(c));
        }
        string json=StrategyBook.Export(p);
        Assert.False(book.Import(json.Replace("\"Speed\":5,","")));
        Assert.False(book.Import(json.Replace("\"Speed\":5","\"Speed\":5,\"Speed\":4")));
        Assert.False(book.Import(json.Replace("\"UseDungeon\":false,","")));
    }

    [Fact]
    public void Catalog_values_roundtrip_without_translating_ids()
    {
        var c=Example();
        foreach(var option in GenericRecoveryPotionCatalog.Options)
        {
            c.GenericRecoveryPotionItemId=option.ItemId;
            var dest=new FsdSettings();
            Assert.True(StrategyBook.TryReadPreset(StrategyBook.Export(Share(c)),out var loaded));
            Assert.True(StrategyBook.Apply(dest,loaded!));
            Assert.Equal(option.ItemId,dest.GenericRecoveryPotionItemId);
        }
    }

    private sealed class NoDisk : IFsdSettingsStore
    {
        public FsdSettings Load()=>new();
        public void Refresh(FsdSettings settings){}
        public void Save(FsdSettings settings)=>throw new IOException("no disk");
    }

    [Fact]
    public void Disk_error_reverts_all_fields_and_retains_original_rules_and_pages()
    {
        var dest=Example();
        dest.AttachStore(new NoDisk());
        var book=dest.Strategies;book.DefaultPage();
        var source=Share(dest) with {Enemies=new("abc",""), Smart=true, Rules=[],
            DungeonHp=20,GeneralHp=19,Recovery=new(true,false,4552)};
        var original=book.Rules;
        var before=JsonSerializer.Serialize(dest);
        Assert.Throws<IOException>(()=>StrategyBook.ApplyAndSave(dest,source));
        Assert.Same(original,book.Rules);
        Assert.Equal(before,JsonSerializer.Serialize(dest));
    }
}
