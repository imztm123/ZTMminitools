#nullable enable
using System;
using System.Linq;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

[Collection("Language")]
public sealed class StockReserveTests
{
    private static ItemRule Link(int dungeon, int item, int other, int keep=1, int alternate=0) =>
        new ItemRule(dungeon,4,1,98,100+item,keep,ItemTrigger.Floor,5)
            { WhenOwned = new StoneReserve(100+other,alternate) };

    private static bool Spend(ItemRule rule, params byte[] stock) =>
        FloorItemExecutor.CheckLinkedStoneStock(rule,(byte)(rule.Slot-100),(uint)rule.Dungeon,stock,out _,out _);

    [Theory]
    [InlineData(2,4)]
    [InlineData(3,3)]
    [InlineData(4,3)]
    public void Every_ordered_pair_uses_real_inventory_and_not_the_other_reserve(int dungeon,int types)
    {
        for(byte i=1;i<=types;i++)
        for(byte j=1;j<=types;j++)
        {
            var rule=Link(dungeon,i,j);
            Assert.Equal(i!=j,StrategyBook.Valid(rule));
            if(i==j) continue;
            Assert.False(Spend(rule,0,0,i));
            Assert.True(Spend(rule,i,0,i));
            Assert.True(Spend(rule,i,0,j));
            Assert.True(Spend(rule,j,i,j));
            Assert.False(Spend(rule,j,j,j));
            Assert.False(Spend(rule with {Priority=0},i,j,0));
            Assert.False(Spend(rule with {Trigger=ItemTrigger.Never},i,j,0));
            Assert.False(Spend(rule,i,0,0)); // last-frame inventory loss
            Assert.True(Spend(Link(dungeon,j,i),i,j,0)); // no recursive reference
            Assert.False(FloorItemExecutor.CheckLinkedStoneStock(rule,i,1,[i,j],out _,out _));
            Assert.False(FloorItemExecutor.CheckLinkedStoneStock(rule,j,(uint)dungeon,[i,j],out _,out _));
            var strict=Link(dungeon,i,j,0,2);
            Assert.True(Spend(strict,0,0,i));
            Assert.False(Spend(strict,i,i,j));
        }
    }

    [Fact]
    public void Silver_overflow_and_boss_fallback_keep_the_reserved_backup()
    {
        var onion=new ItemRule(3,4,1,98,103,1,ItemTrigger.Floor,5);
        var unei=Link(3,1,3);
        byte Select(byte[] stock, bool boss)
        {
            bool Blocked(byte id) => id switch {
                3 => !onion.AllowsStock(stock.Count(n=>n==3)),
                1 => !Spend(unei,stock),
                _ => false
            };
            return boss ? EurekaOrthosPolicy.SelectBossDemiclone(3,stock,0,false,false,false,Blocked)
                : EurekaOrthosPolicy.SelectSilverOvercapDemiclone(3,stock,0,3,false,false,false,Blocked);
        }
        foreach(bool boss in new[]{false,true})
        {
            Assert.Equal(0,Select([1,0,0],boss));
            Assert.Equal(0,Select([3,0,0],boss));
            Assert.Equal(1,Select([1,1,1],boss));
            Assert.Equal(1,Select([1,3,0],boss));
            Assert.Equal(3,Select([3,3,3],boss));
            Assert.Equal(2,Select([1,2,2],boss));
        }
        Assert.Equal(2,Select([1,2,3],false));
        var finalUnei=Link(3,1,3,0,3) with {First=99,Last=99,Trigger=ItemTrigger.Boss};
        Assert.False(Spend(finalUnei,1,1,3));
        Assert.True(Spend(finalUnei,1,2,0));
    }

    [Fact]
    public void Only_links_need_v3_and_round_trip_without_changing_saved_copies()
    {
        var v1=Link(3,1,3) with {WhenOwned=null};
        var v2=Link(3,1,3) with {WhenOwned=null,Trigger=ItemTrigger.Combination,
            Combination=new(CombinationMode.All,FloorMask.Gloom|FloorMask.Blind,FloorMask.Haste,1)};
        var v3=v2 with {WhenOwned=new(103,0)};
        var settings=new FsdSettings();
        var b=settings.Strategies;
        int version=0;
        foreach(var rule in new[]{v1,v2,v3})
        {
            ++version;
            Assert.Equal(version,StrategyBook.ShareVersion([rule]));
            var json=StrategyBook.Export(new(version,"preset"+version,75,50,false,[rule]));
            Assert.Equal(version==3,json.Contains("WhenOwned"));
            Assert.True(b.Import(json));
            Assert.True(StrategyBook.Apply(settings,b.Saved[^1]));
            Assert.Equal(rule,b.Rules.Single());
        }
        Assert.True(b.SaveRule(v3 with {WhenOwned=new(102,2)},b.Rules[0]));
        Assert.Equal(v3,b.Saved[2].Rules.Single());
        Assert.Equal(v1,b.Saved[0].Rules.Single());
        Assert.Equal(v2,b.Saved[1].Rules.Single());
    }

    [Fact]
    public void Invalid_links_and_incorrect_version_cannot_import()
    {
        var b=new StrategyBook();
        foreach(var bad in new[]{Link(1,1,2),Link(0,1,2),Link(2,3,3),Link(3,1,4),Link(4,4,1),
            Link(3,1,3,1,-1),Link(3,1,3,1,4),Link(3,1,3) with {Slot=10},
            Link(3,1,3) with {WhenOwned=new(10,1)}})
            Assert.False(b.Import(StrategyBook.Export(new(3,"bad",75,50,false,[bad]))));
        foreach(int version in new[]{1,2,StrategyBook.LatestVersion+1})
            Assert.False(b.Import(StrategyBook.Export(new(version,"bad",75,50,false,[Link(3,1,3)]))));
        Assert.Empty(b.Saved);
        Assert.True(b.Smart);
    }

    [Theory]
    [InlineData(UiLanguage.Simplified)]
    [InlineData(UiLanguage.Traditional)]
    [InlineData(UiLanguage.English)]
    public void Reserve_preview_names_the_right_dungeon_item(UiLanguage language)
    {
        var old=DdhLanguage.Current;
        var settings=new FsdSettings();
        try
        {
            DdhLanguage.Select(settings,language);
            foreach(int dungeon in new[]{2,3,4})
            {
                var rule=Link(dungeon,1,StrategyBook.StoneTypes(dungeon));
                string caption=FsdEngine.LinkedReserveSummary(dungeon,rule.Reserve,rule.WhenOwned!);
                Assert.Contains(FsdEngine.RuleItemLabel(dungeon,rule.WhenOwned!.OtherSlot,DdhLanguage.English),caption);
                Assert.Contains("1",caption);
                Assert.Contains("0",caption);
            }
        }
        finally { DdhLanguage.Select(settings,old); }
    }
}
