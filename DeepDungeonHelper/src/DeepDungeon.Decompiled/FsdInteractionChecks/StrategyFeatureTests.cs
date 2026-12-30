#nullable enable
using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using System.Linq;
using System.Text.Json;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class StrategyFeatureTests
{
    [Theory]
    [InlineData(ItemTrigger.ItemPenalty,0,1,0)]
    [InlineData(ItemTrigger.Blind,1,0,0)]
    [InlineData(ItemTrigger.HpPenalty,2,0,0)]
    [InlineData(ItemTrigger.DamagePenalty,3,0,0)]
    [InlineData(ItemTrigger.AbilityPenalty,5,0,0)]
    [InlineData(ItemTrigger.SprintPenalty,0,2,0)]
    [InlineData(ItemTrigger.KnockbackPenalty,0,3,0)]
    [InlineData(ItemTrigger.RegenPenalty,0,4,0)]
    [InlineData(ItemTrigger.MagicitePenalty,0,5,0)]
    [InlineData(ItemTrigger.DemiclonePenalty,0,6,0)]
    [InlineData(ItemTrigger.IncensePenalty,0,7,0)]
    [InlineData(ItemTrigger.Gloom,0,0,1)]
    public unsafe void Floor_effects_use_independent_director_rows(ItemTrigger trigger,byte status,byte ban,byte danger)
    {
        InstanceContentDeepDungeon dd=default;
        dd.DeepDungeonId=3;
        dd.Floor=97;
        dd.DeepDungeonStatusId=status;
        dd.DeepDungeonBanId=ban;
        dd.DeepDungeonDangerId=danger;
        var effects=DutyState.ReadFloorEffects(&dd);
        var rule=Emergency with {Slot=10, Trigger=trigger};
        Assert.Equal(trigger,Assert.Single(Enum.GetValues<ItemTrigger>().Where(effects.Matches)));
        Assert.True(rule.Allows(2,false,false,false,0,false,effects));
        Assert.False(rule.Allows(2,false,false,false,0));
        Assert.False(rule.Allows(1,false,true,false,5,false,effects));
        Assert.False(rule.Allows(2,true,true,false,5,false,effects));
        Assert.False((rule with { Priority=0 }).Allows(2,false,true,false,5,false,effects));
        dd.Floor=99;
        Assert.False(DutyState.ReadFloorEffects(&dd).Matches(trigger));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public unsafe void Item_penalty_rule_clears_only_the_sealed_floor_with_usable_serenity(byte dungeon)
    {
        var ctx=(RunContext)RuntimeHelpers.GetUninitializedObject(typeof(RunContext));
        ctx.FarmingPlan=Plan with { DungeonId=dungeon };
        var settings=new FsdSettings();
        var duty=new DutyState();
        typeof(DutyState).GetProperty("Floor")!.SetValue(duty,(byte)97);
        typeof(RunContext).GetField("Configuration")!.SetValue(ctx,settings);
        typeof(RunContext).GetField("Duty")!.SetValue(ctx,duty);
        using var executor=new FloorItemExecutor(ctx,new PomanderManager(),null,()=>default,(_,_)=>{},(_,_)=>{});
        var rule=Emergency with {Dungeon=dungeon,First=91,Last=98,Slot=10,Reserve=0,Trigger=ItemTrigger.ItemPenalty};
        settings.Strategies.Smart=false;
        settings.Strategies.Rules=[rule,rule with {Slot=3}];
        InstanceContentDeepDungeon dd=default;
        dd.DeepDungeonId=dungeon;
        dd.Floor=97;
        dd.Items[10].Count=1;
        dd.Items[3].Count=1;
        ItemInfoCompat.SetUsable(ref dd.Items[3],true);
        bool Dispatch(uint slot,InstanceContentDeepDungeon* state,FloorItemUsePurpose purpose=FloorItemUsePurpose.Automatic) =>
            executor.CanDispatchPomander(slot,state,FarmingMode.DeepProgression,purpose,false,FixedPartyOptions.Disabled,0,()=>0);
        dd.DeepDungeonBanId=1;
        Assert.False(Dispatch(10,&dd));
        ItemInfoCompat.SetUsable(ref dd.Items[10],true);
        dd.DeepDungeonStatusId=5;
        dd.DeepDungeonDangerId=1;
        Assert.True(Dispatch(10,&dd));
        Assert.False(Dispatch(3,&dd));
        dd.DeepDungeonBanId=0;
        Assert.False(Dispatch(10,&dd));
        Assert.False(Dispatch(10,&dd,FloorItemUsePurpose.GoldChestOvercap));
        dd.DeepDungeonStatusId=1;
        Assert.False(Dispatch(10,&dd));
        dd.DeepDungeonBanId=1;
        dd.PassageProgress=11;
        Assert.False(Dispatch(10,&dd));
        dd.PassageProgress=0;
        dd.Floor=98;
        Assert.False(Dispatch(10,&dd));
        dd.Floor=97;
        settings.Strategies.Smart=true;
        // Smart management must be able to execute the same emergency cleanse.
        Assert.True(Dispatch(10,&dd));
        ItemInfoCompat.SetUsable(ref dd.Items[10],false);
        Assert.False(Dispatch(10,&dd));
    }

    [Fact]
    public void Multiple_floor_effects_can_match_independently_and_buffs_never_count()
    {
        var active=new FloorEffectIds(5,1,1);
        Assert.True(active.Matches(ItemTrigger.Gloom));
        Assert.True(active.Matches(ItemTrigger.AbilityPenalty));
        Assert.True(active.Matches(ItemTrigger.ItemPenalty));
        Assert.Equal(7,(int)ItemTrigger.PassageOpen);
        foreach(var trigger in Enum.GetValues<ItemTrigger>().Where(ItemRule.IsFloorEffect))
            foreach(byte buff in new byte[] {0,4,6,7,255})
                Assert.False(new FloorEffectIds(buff,0,0).Matches(trigger));
        foreach(var field in new[]{"TriggersZh","TriggersEn"})
        {
            var labels=(string[])typeof(FsdEngine).GetField(field,BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null)!;
            Assert.Equal(Enum.GetValues<ItemTrigger>().Length,labels.Distinct().Count());
            Assert.All(labels,label=>Assert.False(string.IsNullOrWhiteSpace(label)));
            if(field=="TriggersZh")
            {
                Assert.Equal("禁止使用道具",labels[(int)ItemTrigger.ItemPenalty]);
                Assert.Equal("禁止使用道具",DdhLanguage.ToTraditional(labels[(int)ItemTrigger.ItemPenalty]));
            }
        }
    }

    [Fact]
    public void Witching_is_common_slot_ten_and_distinct_from_alteration()
    {
        Assert.False(StrategyBook.IsExclusive(9));
        foreach (var mode in Enum.GetValues<FarmingMode>())
            Assert.False(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(3, 9, mode));
        foreach (int dungeon in new[] { 1, 2, 3, 4 })
        {
            Assert.True(StrategyBook.ValidSlot(dungeon,9));
            Assert.Equal("Witching",FsdEngine.RuleItemLabel(dungeon,9,true));
            Assert.Equal("Alteration",FsdEngine.RuleItemLabel(dungeon,6,true));
            Assert.Equal(DdhLanguage.Chinese("形态变化"),FsdEngine.RuleItemLabel(dungeon,9,false));
        }
        Assert.Equal("形態變化",DdhLanguage.ToTraditional("形态变化"));
    }

    private static readonly FarmingPlan Plan = new(FarmingMode.DeepProgression, default, 1, 1,
        false, false, true, false, false) { DungeonId = 3 };
    private static readonly ItemRule Emergency = new(3,4,71,80,12,1,ItemTrigger.Emergency,9);

    [Theory]
    [InlineData(true,true,true,true)]
    [InlineData(true,false,true,false)]
    [InlineData(false,true,true,false)]
    [InlineData(true,true,false,false)]
    public void Actual_summary_entry_respects_display_preferences(bool enabled,bool auto,bool climb,bool expectOpen)
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
            var type=typeof(FsdEngine);
            var engine=(FsdEngine)RuntimeHelpers.GetUninitializedObject(type);
            var settings=new FsdSettings { ShowRunSummary=enabled, AutoShowRunSummary=auto, SuppressBackgroundSummary=false };
            type.GetField("_configuration",flags)!.SetValue(engine,settings);
            var history=new HarvestHistory(dir.FullName);
            type.GetField("_history",flags)!.SetValue(engine,history);
            var m=new ExpeditionMetrics();
            m.Observe(Plan,79,25,100,false);
            var record=new HarvestRecord(DateTime.UtcNow,"test",3,climb?"死灵术士":"挖宝藏",71,80,0,100,0,0,0,"已停止")
                { Climb=climb ? m.Snapshot(100,false) : null };
            type.GetMethod("FinishHarvest",flags)!.Invoke(engine,[record]);
            Assert.Equal(expectOpen,type.GetField("_summary",flags)!.GetValue(engine)!=null);
            Assert.Single(history.Rows);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public unsafe void Executor_uses_custom_reserves_and_only_scoped_flight_override()
    {
        var ctx=(RunContext)RuntimeHelpers.GetUninitializedObject(typeof(RunContext));
        ctx.FarmingPlan=Plan;
        var settings=new FsdSettings();
        var duty=new DutyState();
        typeof(DutyState).GetProperty("Floor")!.SetValue(duty,(byte)72);
        typeof(RunContext).GetField("Configuration")!.SetValue(ctx,settings);
        typeof(RunContext).GetField("Duty")!.SetValue(ctx,duty);
        using var executor=new FloorItemExecutor(ctx,new PomanderManager(),null,()=>default,(_,_)=>{},(_,_)=>{});
        InstanceContentDeepDungeon dd=default;
        dd.DeepDungeonId=3;
        dd.Floor=72;
        dd.Items[12].Count=1;
        DeepDungeon.Fsd.Dalamud.ItemInfoCompat.SetUsable(ref dd.Items[12], true);
        dd.Items[5].Count=2;
        bool Dispatch(uint slot,InstanceContentDeepDungeon* state) => executor.CanDispatchPomander(slot,state,
            FarmingMode.DeepProgression,slot==12? FloorItemUsePurpose.EurekaOrthosStormsEmergency:FloorItemUsePurpose.Automatic,
            false,FixedPartyOptions.Disabled,1000,()=>3);
        settings.Strategies.Rules=[Emergency,Emergency with {Slot=5,Trigger=ItemTrigger.Floor}];
        Assert.True(Dispatch(12,&dd));
        Assert.False(Dispatch(5,&dd));
        settings.Strategies.Smart=false;
        Assert.False(Dispatch(12,&dd));
        dd.Items[12].Count=2;
        Assert.True(Dispatch(12,&dd));
        Assert.True(Dispatch(5,&dd));
        foreach (uint slot in new[]{11u,15u})
        {
            dd.Items[(int)slot].Count=2;
            Assert.False(Dispatch(slot,&dd));
            settings.Strategies.Rules.Add(Emergency with { Slot=(int)slot, Trigger=ItemTrigger.Floor });
            Assert.True(Dispatch(slot,&dd));
        }
        settings.Strategies.Rules=[Emergency with { Priority=0 }, Emergency with {Slot=3,Trigger=ItemTrigger.PassageOpen}];
        dd.Items[3].Count=2;
        dd.PassageProgress=10;
        Assert.False(Dispatch(3,&dd));
        Assert.False(Dispatch(12,&dd));
        dd.PassageProgress=11;
        typeof(DutyState).GetProperty("PassageOpen")!.SetValue(duty,true);
        Assert.True(Dispatch(3,&dd));
        settings.Strategies.Rules=[Emergency with {Slot=3,Trigger=ItemTrigger.Default,Priority=0}];
        Assert.False(Dispatch(3,&dd));
        Assert.False(executor.CanDispatchPomander(3,&dd,FarmingMode.DeepProgression,FloorItemUsePurpose.GoldChestOvercap,
            false,FixedPartyOptions.Disabled,1000,()=>0));
        settings.Strategies.Rules=[Emergency,Emergency with {Slot=5,Trigger=ItemTrigger.Floor},Emergency with {Slot=11,Trigger=ItemTrigger.Floor}];
        dd.DeepDungeonBanId=1;
        Assert.False(Dispatch(11,&dd));
        Assert.False(Dispatch(5,&dd));
        Assert.False(Dispatch(12,&dd));
    }

    [Fact]
    public void Passage_rule_preserves_saved_trigger_numbers_and_zero_never_dispatches()
    {
        Assert.Equal(ItemTrigger.Never,(ItemTrigger)6);
        var open = Emergency with { Slot=3, Trigger=ItemTrigger.PassageOpen };
        Assert.False(open.Allows(3,false,false,false,0));
        Assert.True(open.Allows(3,false,false,false,0,true));
        Assert.False(open.Allows(1,false,false,false,0,true));
        foreach (var trigger in Enum.GetValues<ItemTrigger>())
            Assert.False((open with { Priority=0, Trigger=trigger }).Allows(3,false,true,true,5,true));
        var book=new StrategyBook();
        Assert.True(book.Import(StrategyBook.Export(new StrategyPreset(1,"开门",45,75,false,[open]))));
        Assert.Equal(open,book.Saved.Single().Rules.Single());
    }

    [Fact]
    public void Dungeon_specific_items_have_distinct_names_and_survive_sharing()
    {
        var entries = Enumerable.Range(1,4).SelectMany(d => new[] { 11,12,15 }
            .Concat(Enumerable.Range(101,StrategyBook.StoneTypes(d)))
            .Select(slot => Emergency with { Dungeon=d, Slot=slot })).ToArray();
        Assert.Equal(22,entries.Length);
        foreach (bool english in new[] { false,true })
        {
            string[] labels = entries.Select(r => FsdEngine.RuleItemLabel(r.Dungeon,r.Slot,english)).ToArray();
            Assert.Equal(22, labels.Distinct().Count());
            Assert.All(labels,label=>Assert.Contains("·",label));
        }
        Assert.Equal("U宫专属·大漩涡",FsdEngine.RuleItemLabel(3,12,false));
        Assert.Equal("妖宫魔香·敏慧",FsdEngine.RuleItemLabel(4,102,false));
        Assert.Equal("天宫魔石·奥丁",FsdEngine.RuleItemLabel(2,104,false));
        var book=new StrategyBook();
        Assert.True(book.Import(StrategyBook.Export(new StrategyPreset(1,"四宫",45,75,false,entries))));
        var settings=new FsdSettings();
        Assert.True(StrategyBook.Apply(settings,book.Saved.Single()));
        foreach (var r in entries) Assert.Equal(r,settings.Strategies.Find((uint)r.Dungeon,4,76,(uint)r.Slot));
        Assert.All(new[]{0,1,3,4},d=>Assert.False(StrategyBook.Valid(Emergency with {Dungeon=d,Slot=104})));
        Assert.False(StrategyBook.Valid(Emergency with {Dungeon=0,Slot=101}));
        Assert.True(StrategyBook.Valid(Emergency with {Dungeon=0,Slot=12}));
        Assert.Null(settings.Strategies.Find(1,4,76,101));
    }

    [Fact]
    public void Stone_reserve_and_confirmation_only_suppress_the_selected_type()
    {
        var ctx=(RunContext)RuntimeHelpers.GetUninitializedObject(typeof(RunContext));
        ctx.FarmingPlan=Plan;
        var settings=new FsdSettings();
        var duty=new DutyState();
        typeof(DutyState).GetProperty("Floor")!.SetValue(duty,(byte)72);
        typeof(RunContext).GetField("Configuration")!.SetValue(ctx,settings);
        typeof(RunContext).GetField("Duty")!.SetValue(ctx,duty);
        using var executor=new FloorItemExecutor(ctx,new PomanderManager(),null,()=>default,(_,_)=>{},(_,_)=>{});
        settings.Strategies.Smart=false;
        settings.Strategies.Rules=[Emergency with {Slot=101}, Emergency with {Slot=102,Trigger=ItemTrigger.Never}];
        Assert.False(executor.StoneRuleAllows(1,1,true,4));
        Assert.False(executor.StoneRuleAllows(1,2,true,2));
        Assert.True(executor.StoneRuleAllows(1,2,true,3));
        Assert.False(executor.StoneRuleAllows(2,3,true,4));
        var pending=executor.Session.Begin(new FloorItemUseKey(FloorItemUseKind.Stone,1),
            FloorItemUsePurpose.ConfiguredStone,3,DateTime.UtcNow,"test",false,0,0,0);
        executor.ConfirmPending(pending,1000);
        Assert.False(executor.StoneRuleAllows(1,2,true,3));
        Assert.True(executor.StoneRuleAllows(3,1,true,3));
        settings.Strategies.Rules.Add(Emergency with {Slot=103,Priority=0,Trigger=ItemTrigger.Default});
        Assert.False(executor.StoneRuleAllows(3,3,true,4));
        settings.Strategies.Smart=true;
        Assert.True(executor.StoneRuleAllows(2,1,true,4));
    }

    [Fact]
    public void Existing_settings_are_opt_in_and_blank_slots_do_not_disable_items()
    {
        var settings = JsonSerializer.Deserialize<FsdSettings>("{}")!;
        var remote = JsonSerializer.Deserialize<RemoteNotificationSettings>("{}")!;
        Assert.True(settings.Strategies.Smart);
        Assert.False(settings.PartyMonitor || remote.ApproachingFloor || remote.RaiseTriggered);
        settings.Strategies.Rules.Add(Emergency);
        Assert.Null(settings.Strategies.Find(3,4,71,12));
        settings.Strategies.Smart = false;
        Assert.Null(settings.Strategies.Find(3,4,71,13));
        Assert.Null(settings.Strategies.Find(3,4,81,12));
        Assert.Null(settings.Strategies.Find(3,8,71,12));
        Assert.Null(settings.Strategies.Find(4,4,71,12));
        Assert.Same(Emergency,settings.Strategies.Find(3,4,80,12));
    }

    [Fact]
    public void Narrow_scopes_win_and_conditions_keep_the_reserve()
    {
        var narrow = Emergency with { First=78, Last=78, Trigger=ItemTrigger.Never };
        var wide = Emergency with { Dungeon=0, Mode=0 };
        var b = new StrategyBook { Smart=false, Rules=[narrow,Emergency,wide] };
        Assert.Same(narrow,b.Find(3,4,78,12));
        Assert.Same(Emergency,b.Find(3,4,79,12));
        Assert.Same(wide,b.Find(1,4,79,12));
        Assert.False(narrow.Allows(3,false,true,false,5));
        Assert.False(Emergency.Allows(1,false,true,false,4));
        Assert.False(Emergency.Allows(2,true,true,false,4));
        Assert.False(Emergency.Allows(2,false,true,false,2));
        Assert.True(Emergency.Allows(2,false,true,false,3));
        Assert.True((Emergency with {Trigger=ItemTrigger.Boss}).Allows(2,true,false,false,0));
        Assert.False((Emergency with {Trigger=ItemTrigger.Hoard}).Allows(2,false,false,false,0));
    }

    [Fact]
    public void Enemy_lists_match_whole_names_and_avoid_wins()
    {
        var book = new StrategyBook { Avoid="交错路卡玛， Wolf ; 920", Allow="wolf、123" };
        Assert.True(book.Excluded("Wolf",123,false));
        Assert.True(book.Excluded("怪",920,false));
        Assert.False(book.Excluded("怪",123,true));
        Assert.False(book.Excluded("Dire Wolf",0,false));
        Assert.True(book.Excluded("交错路卡玛",0,false));
        Assert.True(book.Excluded("Other",0,true));
    }

    [Fact]
    public void Import_is_separate_from_apply_and_round_trips_multiple_presets()
    {
        var s = new FsdSettings { PartyMonitor=true };
        var b = s.Strategies;
        b.Avoid="Wolf";
        var p = new StrategyPreset(1,"下底",100,50,false,[Emergency]);
        Assert.True(b.Import(StrategyBook.Export(p)));
        Assert.True(b.Import(StrategyBook.Export(p with { Name="挖宝", DungeonHp=45, GeneralHp=75, Smart=true })));
        Assert.True(b.Smart);
        Assert.Empty(b.Rules);
        Assert.True(StrategyBook.Apply(s,b.Saved[0]));
        b.Rules.Clear();
        Assert.Single(b.Saved[0].Rules);
        var copy = JsonSerializer.Deserialize<StrategyBook>(JsonSerializer.Serialize(b))!;
        Assert.True(StrategyBook.Apply(s,copy.Saved[1]));
        Assert.Equal(45,s.RecoveryPotionHpThresholdPercent);
        Assert.Equal(75,s.GenericRecoveryPotionHpThresholdPercent);
        Assert.True(s.PartyMonitor && b.Smart);
        Assert.Equal("Wolf",b.Avoid);
    }

    [Fact]
    public void Invalid_import_does_not_replace_active_or_saved_rules()
    {
        var s = new FsdSettings();
        var b = s.Strategies;
        var p = new StrategyPreset(1,"A",75,50,false,[Emergency]);
        string encoded = StrategyBook.Export(p);
        Assert.True(b.Import(encoded));
        var before = JsonSerializer.Serialize(b);
        foreach(var bad in new[]{ encoded, "{", "{}", "null", new string('x',70000),
            encoded.Replace("\"A\"","\"a\""),
            encoded.Replace("\"Name\"","\"Other\""),
            encoded.Replace("\"Name\"","\"Name\":\"B\",\"Name\"") })
            Assert.False(b.Import(bad));
        foreach (var bad in new[]{p with {Version=StrategyBook.LatestVersion+1}, p with {GeneralHp=0}, p with {Rules=[Emergency,Emergency]},
            p with {Rules=[Emergency with {Last=104}]}, p with {Rules=[Emergency with {Slot=16}]},
            p with {Rules=[Emergency with {Trigger=(ItemTrigger)100}]}, p with {Rules=[null!]} })
        {
            Assert.False(b.Import(StrategyBook.Export(bad with {Name="B"})));
            Assert.False(StrategyBook.Apply(s,bad));
        }
        Assert.Equal(before,JsonSerializer.Serialize(b));
    }

    [Fact]
    public void Entry_and_passage_alerts_are_once_per_visit_including_repeat_sets()
    {
        var m = new ExpeditionMetrics();
        for (int cycle=0;cycle<2;cycle++)
        {
            m.PreparingEntry(71);
            Assert.True(m.AboutToEnter(71));
            m.PreparingEntry(71);
            Assert.False(m.AboutToEnter(71));
            m.Observe(Plan,71,25,0,false);
            Assert.False(m.AboutToEnter(72));
            m.Observe(Plan,71,25,0,true);
            Assert.False(m.AboutToEnter(73));
            Assert.True(m.AboutToEnter(72));
            m.Observe(Plan,71,25,0,true);
            Assert.False(m.AboutToEnter(72));
            m.Observe(Plan,80,25,0,true);
            Assert.False(m.AboutToEnter(81));
            m.EndAttempt(false,10);
        }
        Assert.Contains("71",RemoteMessage.Create(RemoteEvent.FloorSoon,null,default,3,"71").Text);
    }

    [Fact]
    public void Count_observed_changes_once_and_separate_death_from_raising()
    {
        var m = new ExpeditionMetrics();
        m.Observe(Plan,79,25,0,false);
        m.Chest(1,true); m.Chest(2,false); m.Chest(2,true); m.Chest(2,true);
        m.Enemy(1,true,true); m.Enemy(1,false,false); m.Enemy(1,false,false);
        m.Enemy(2,true,false); m.Enemy(2,false,false);
        m.Pomander(); m.Potions(10,20,51,22); m.Potions(10,20,50,21); m.Potions(10,21,50,10);
        m.Trap("触发了陷阱",10); m.Trap("trap triggered",250); m.Trap("trap triggered",3000);
        m.Death(); m.Revived(false); m.Death(); m.Revived(true); m.Revived(true);
        m.Observe(Plan,80,25,100,true);
        var c = m.Snapshot(100,false)!;
        Assert.Equal((1,1,1,2,2,1),(c.Kills,c.Chests,c.Items,c.Potions,c.Traps,c.Raises));
        Assert.Equal(100,c.Average(100)!.Value.Ticks);
        Assert.Equal(2100,c.Estimate(100)!.Value.Ticks);
        Assert.Equal(7,Assert.Single(Assert.Single(c.Attempts).FatalSegments));
    }

    [Fact]
    public void Persistence_preserves_hoards_and_job_specific_attempts()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var history = new HarvestHistory(dir.FullName);
            var old = new HarvestRecord(DateTime.UtcNow,"1",3,"挖宝藏",21,30,1,100,3,0,0,"已完成");
            Assert.True(history.Save(old));
            var m=new ExpeditionMetrics();
            m.Observe(Plan,79,25,0,true); m.Death(); m.EndAttempt(false,100);
            m.Observe(Plan,99,31,100,true);
            var record = old with { Mode="死灵术士",Found=0,Ticks=250,Climb=m.Snapshot(250,true) };
            Assert.True(history.Save(record));
            var loaded = new HarvestHistory(dir.FullName);
            loaded.Load();
            var jobs=loaded.Rows.First().Climb!.Attempts;
            Assert.False(jobs[0].Cleared);
            Assert.Equal(25u,jobs[0].Job);
            Assert.Equal(31u,jobs[1].Job);
            Assert.True(jobs[1].Summit);
            Assert.Equal(150,jobs[1].Ticks);
            Assert.Equal(350,loaded.TotalDuration.Ticks);
            Assert.Equal(100,loaded.HoardDuration.Ticks);
            Assert.Null(loaded.Rows.Last().Climb);
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(FarmingMode.Hoard,0)]
    [InlineData(FarmingMode.Aetherpool,2)]
    [InlineData(FarmingMode.HoardDiscovery,3)]
    [InlineData(FarmingMode.DeepProgression,4)]
    [InlineData(FarmingMode.SpeedLeveling,5)]
    public void Mode_routing_does_not_change_hoard_statistics(FarmingMode mode,int key)
    {
        var m=new ExpeditionMetrics();
        m.Observe(Plan with {Mode=mode},21,31,0,false);
        Assert.Equal(key,m.Snapshot(1,false)?.Mode ?? 0);
        Assert.Equal(6,StrategyBook.ModeKey(FarmingMode.DeepProgression,false,true));
        Assert.Equal(7,StrategyBook.ModeKey(FarmingMode.Hoard,true,false));
        Assert.Equal(8,StrategyBook.ModeKey(FarmingMode.DeepProgression,true,false));
        Assert.Equal(9,StrategyBook.ModeKey(FarmingMode.SpeedLeveling,true,false));
    }
}

[Collection("Language")]
public sealed class RuleDescriptionTests
{
    [Theory]
    [InlineData(UiLanguage.Simplified)]
    [InlineData(UiLanguage.Traditional)]
    [InlineData(UiLanguage.English)]
    public void Each_trigger_explains_itself_and_reports_incompatible_selections(UiLanguage language)
    {
        var settings=new FsdSettings();
        var saved=DdhLanguage.Current;
        try
        {
            DdhLanguage.Select(settings,language);
            Assert.Contains(language switch { UiLanguage.English=>"Select Apply", UiLanguage.Traditional=>"應用預設", _=>"应用预设" },
                FsdEngine.ImportedPresetReminder);
            var descriptions=Enum.GetValues<ItemTrigger>().Select(FsdEngine.RuleTriggerHint).ToArray();
            Assert.All(descriptions,x=>Assert.False(string.IsNullOrWhiteSpace(x)));
            Assert.Equal(descriptions.Length,descriptions.Distinct().Count());
            Assert.Contains(language == UiLanguage.English ? "Item Penalty" : "禁止使用道具",
                FsdEngine.RuleTriggerHint(ItemTrigger.ItemPenalty));
            Assert.Empty(FsdEngine.RuleConflict(ItemTrigger.ItemPenalty,3,4,10));
            Assert.NotEmpty(FsdEngine.RuleConflict(ItemTrigger.PassageOpen,3,4,10));
            Assert.NotEmpty(FsdEngine.RuleConflict(ItemTrigger.ItemPenalty,3,4,3));
            Assert.NotEmpty(FsdEngine.RuleConflict(ItemTrigger.Hoard,1,3,14));
            Assert.Empty(FsdEngine.RuleConflict(ItemTrigger.Hoard,1,7,14));
            Assert.NotEmpty(FsdEngine.RuleConflict(ItemTrigger.MagicitePenalty,3,0,10));
            Assert.NotEmpty(FsdEngine.RuleConflict(ItemTrigger.MagicitePenalty,2,0,101));
            Assert.Empty(FsdEngine.RuleConflict(ItemTrigger.MagicitePenalty,2,0,10));
        }
        finally { DdhLanguage.Select(settings,saved); }
    }
}
