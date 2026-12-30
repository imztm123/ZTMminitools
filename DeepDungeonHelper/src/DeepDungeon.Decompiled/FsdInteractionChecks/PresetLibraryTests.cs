#nullable enable
using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.GameState;
using Xunit;

namespace FsdInteractionChecks;

[Collection("Language")]
public class PresetLibraryTests
{
    private static StrategyPreset Sample(string name) => new(1,name,75,50,false,
        [new(3,4,1,98,2,1,ItemTrigger.Combat,5)]);

    [Theory]
    [InlineData(UiLanguage.Simplified)]
    [InlineData(UiLanguage.Traditional)]
    [InlineData(UiLanguage.English)]
    public void Library_round_trips_in_each_language_with_no_reserved_user_slots(UiLanguage language)
    {
        var settings=new FsdSettings();
        var old=DdhLanguage.Current;
        try
        {
            DdhLanguage.Select(settings,language);
            var catalog=PresetCatalog.Create();
            Assert.Equal(5,catalog.Length);
            Assert.Equal(5,catalog.Select(x=>x.Template.Name).Distinct().Count());
            Assert.Equal(5,catalog.Select(x=>x.Template.Description).Distinct().Count());
            var source=settings.Strategies;
            for (int i=0;i<40;i++) Assert.True(source.Store(Sample("user"+i)));
            foreach(var style in catalog)
            {
                var p=style.Template;
                Assert.NotNull(p.Description);
                Assert.InRange(p.Description!.Length,20,240);
                Assert.True(StrategyBook.Valid(p),p.Name);
                Assert.All(p.Rules,r=>Assert.True(StrategyBook.Valid(r)));
                Assert.DoesNotContain(p.Rules,r=>r.Slot==6 || r.Slot==5 && r.Priority>0);
                Assert.DoesNotContain(p.Rules,r=>r.Dungeon==1 && r.Slot is 11 or 12 or 15);
                Assert.InRange(p.Rules.Length,1,128);
                Assert.All(new[]{style.Survival,style.Speed,style.Savings},v=>Assert.InRange(v,1,5));
                var copy=new StrategyBook();
                Assert.True(copy.Import(StrategyBook.Export(p)));
                var imported=Assert.Single(copy.Saved);
                Assert.Equal(p.Name,imported.Name);
                Assert.Equal(p.Description,imported.Description);
                Assert.Equal(p.Rules,imported.Rules);
                Assert.False(source.Store(p));
                Assert.True(StrategyBook.Apply(settings,p));
                Assert.Equal(40,source.Saved.Count);
                Assert.False(source.Remove(p));
                Assert.False(source.Move(p,source.DefaultPage()));
                source.Rules.Clear();
                Assert.NotEmpty(p.Rules);
            }
        }
        finally { DdhLanguage.Select(settings,old); }
    }

    [Fact]
    public void Pages_move_rename_and_delete_without_losing_legacy_or_shared_entries()
    {
        var b=new StrategyBook();
        var legacy=Sample("V1");
        Assert.True(b.Import(StrategyBook.Export(legacy)));
        Assert.DoesNotContain("Description",StrategyBook.Export(b.Saved[0]));
        Assert.Single(b.Saved);
        var personal=b.DefaultPage();
        Assert.Same(personal,b.PageOf(b.Saved[0]));
        Assert.True(b.NamePage(personal,"单人"));
        Assert.True(b.NamePage(null,"队长"));
        var team=b.UserPages[1];
        Assert.True(b.Move(b.Saved[0],team));
        var draft=b.Saved[0].WithDetails("新名称","保留 1 个。\n进度 50% 时检查。");
        Assert.Equal(6,draft.Version);
        Assert.True(b.Store(draft,b.Saved[0]));
        Assert.Same(team,b.PageOf(b.Saved[0]));
        Assert.Equal(draft.Description,b.Saved[0].Description);
        Assert.True(b.Store(Sample("新副本"),page:personal));
        var saved=JsonSerializer.Serialize(b);
        var loaded=JsonSerializer.Deserialize<StrategyBook>(saved)!;
        Assert.Equal("队长",loaded.PageOf(loaded.Saved[0]).Name);
        Assert.True(loaded.DeletePage(loaded.UserPages[0]));
        Assert.Single(loaded.UserPages);
        Assert.Equal(2,loaded.Saved.Count);
        Assert.All(loaded.Saved,p=>Assert.Same(loaded.DefaultPage(),loaded.PageOf(p)));
        Assert.True(loaded.DeletePage(loaded.DefaultPage()));
        Assert.Single(loaded.UserPages);
        Assert.Equal(2,loaded.Saved.Count);
        Assert.Equal("",loaded.DefaultPage().Name);
        Assert.DoesNotContain("队长",StrategyBook.Export(b.Saved[0]));
        var shared=new StrategyBook();
        Assert.True(shared.Import(StrategyBook.Export(b.Saved[0])));
        Assert.Equal(draft.Description,shared.Saved[0].Description);
        Assert.True(b.NamePage(team,"改名"));
        Assert.True(b.DeletePage(team));
        Assert.Same(personal,b.PageOf(b.Saved[0]));
        Assert.True(b.Remove(b.Saved[0]));
        Assert.Single(b.Saved);
    }

    [Fact]
    public void Duplicate_import_bad_metadata_and_unsupported_gates_are_atomic()
    {
        var book=new StrategyBook();
        var page=book.DefaultPage();
        Assert.True(book.NamePage(null,"Raid"));
        Assert.False(book.NamePage(null," raid "));
        Assert.False(book.NamePage(null,"内置预设"));
        Assert.False(book.NamePage(null,"Built-ins"));
        Assert.False(book.NamePage(page,"###same"));
        Assert.False(book.DeletePage(new PresetPage()));
        Assert.False(book.Store(Sample("stranger"),page:new PresetPage()));
        Assert.True(book.Store(Sample("keep")));
        var json=JsonSerializer.Serialize(book);
        var p=Sample("other").WithDetails("other","100% / ## / \"测试\"");
        Assert.False(book.Import(StrategyBook.Export(p with { Name="KEEP" })));
        Assert.False(book.Store(p with {Name=new string('x',33)}));
        Assert.False(book.Store(p with {Description=new string('字',241)}));
        Assert.False(book.Store(p with {Description="break\0test"}));
        Assert.False(book.Store(p with {Version=StrategyBook.LatestVersion+1}));
        Assert.False(book.Import(StrategyBook.Export(p with {Rules=[p.Rules[0] with {Situation=(RunGate)700}]})));
        Assert.False(book.Import(StrategyBook.Export(p).Replace("\"Name\":","\"Description\":\"x\",\"Name\":")));
        Assert.False(book.Store(p with { Version=5,Description=null,Rules=[p.Rules[0] with { Situation=RunGate.Behind }]}));
        Assert.Equal(json,JsonSerializer.Serialize(book));
        Assert.True(book.Import("\uFEFF"+StrategyBook.Export(p)));
        Assert.Equal(p.Description,book.Saved.Last().Description);
        Assert.Equal(1,p.WithDetails("old"," ").Version);
        Assert.Null(p.WithDetails("old"," ").Description);
    }

    private static StrategyBook Load(int index)
    {
        var s=new FsdSettings();
        Assert.True(StrategyBook.Apply(s,PresetCatalog.Create()[index].Template));
        return s.Strategies;
    }

    private static ItemRule? Pick(StrategyBook b,uint area,int mode,int floor,uint slot,RunVitals vitals=default,
        bool combat=true,int aggro=1,bool passage=false,RangedThreat threat=default,
        Func<int,int>? stock=null,FloorEffectIds effects=default)
    {
        var scope=b.Find(area,mode,floor,slot);
        return scope==null ? null : b.SelectInScope(scope,
            DeepDungeonFloorClassifier.Classify(area,floor)==DeepDungeonFloorKind.Boss,combat,mode is 1 or 7,
            passage,effects,aggro,threat:threat,inventory:stock,vitals:vitals);
    }

    [Theory]
    [InlineData(900,2)]
    [InlineData(899,1)]
    [InlineData(300,1)]
    [InlineData(299,0)]
    [InlineData(0,0)]
    [InlineData(-1,0)]
    public void Clock_reserve_and_pre_pull_boundary(int spare,int keep)
    {
        var b=Load(0);
        var v=new RunVitals(1000+spare,1000,100,true);
        foreach(int mode in new[]{4,6,8})
        {
            var rule=Pick(b,3,mode,93,2,v)!;
            Assert.Equal(keep,rule.Reserve);
            Assert.Equal(keep,Pick(b,4,mode,93,11,v)!.Reserve);
            Assert.True(rule.AllowsStock(keep+1));
            Assert.False(rule.AllowsStock(keep));
            Assert.Equal(spare<0,Pick(b,3,mode,93,2,v,false)!.AllowsStock(3));
            Assert.Equal(ItemTrigger.Boss,Pick(b,1,mode,180,2,v,false)!.Trigger);
            Assert.Equal(1,Pick(b,1,mode,175,2)!.Reserve);
        }
        Assert.Null(Pick(b,1,1,27,2,v));
    }

    [Theory]
    [InlineData(61,false,3)]
    [InlineData(60,false,1)]
    [InlineData(40,true,1)]
    [InlineData(40,false,0)]
    [InlineData(39,false,0)]
    [InlineData(0,false,3)]
    public void Last_stand_checks_recovery_and_health(int hp,bool ready,int keep)
    {
        var b=Load(1);
        var v=new RunVitals(0,0,hp,ready);
        Assert.Equal(keep,Pick(b,3,4,98,3,v)!.Reserve);
        Assert.False(Pick(b,3,4,98,12,v,aggro:2)!.AllowsStock(2));
        Assert.Equal(keep==0,Pick(b,3,4,98,12,v,aggro:3)!.AllowsStock(1));
        Assert.Equal(0,Pick(b,3,4,99,3,v)!.Reserve);
    }

    [Fact]
    public void Cannon_requires_an_actual_ranged_pull_or_aggro_and_loot_does_not_add_pulls()
    {
        var cannon=Load(2);
        var near=new RangedThreat(true,true,false,false,true);
        Assert.False(Pick(cannon,3,4,96,3,threat:near)!.AllowsStock(3));
        Assert.True(Pick(cannon,3,4,96,3,threat:near with {Pull=true})!.AllowsStock(1));
        Assert.True(Pick(cannon,3,4,96,3,threat:near with {Engaged=true})!.AllowsStock(1));
        Assert.True(Pick(cannon,3,4,99,3)!.AllowsStock(1));
        var loot=Load(3);
        foreach(int mode in new[]{1,5,7,9})
        {
            Assert.True(Pick(loot,2,mode,21,4)!.AllowsStock(1));
            Assert.False(Pick(loot,2,mode,21,5)!.AllowsStock(3));
            Assert.True(Pick(loot,2,mode,21,8)!.AllowsStock(1));
            Assert.False(Pick(loot,2,mode,21,8,passage:true)!.AllowsStock(3));
        }
        Assert.Null(Pick(loot,1,2,1,4));
        Assert.Null(Pick(loot,1,3,1,4));
    }

    [Fact]
    public void Summoner_protects_odin_and_avoids_duplicate_clears()
    {
        var book=Load(4);
        Assert.All(book.Rules,r=>Assert.Equal(2,r.Dungeon));
        foreach (int mode in new[]{4,6,8})
        {
            Assert.False(Pick(book,2,mode,80,104)!.AllowsStock(1));
            Assert.False(Pick(book,2,mode,71,101,stock:_=>1)!.AllowsStock(1));
            Assert.True(Pick(book,2,mode,71,101,stock:_=>2)!.AllowsStock(1));
            Assert.False(Pick(book,2,mode,90,101,stock:_=>1)!.AllowsStock(1));
            Assert.True(Pick(book,2,mode,90,104)!.AllowsStock(1));
            Assert.True(Pick(book,2,mode,90,101,stock:_=>0)!.AllowsStock(1));
            var clear=Pick(book,2,mode,91,101)!;
            Assert.True(clear.AllowsStock(1));
            Assert.True(Pick(book,2,mode,91,15)!.GroupUsed(1<<clear.UseGroup));
            Assert.False(Pick(book,2,mode,91,15,passage:true)!.AllowsStock(1));
        }
    }
}
