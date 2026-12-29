#nullable enable
using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using Xunit;

namespace FsdInteractionChecks;

[Collection("Language")]
public sealed class CombinationRuleTests
{
    private static readonly ItemRule Sealed = new(3,4,91,98,10,0,ItemTrigger.ItemPenalty,9);
    private static readonly ItemRule Double = Sealed with {
        Trigger=ItemTrigger.Combination, Reserve=1, Priority=7,
        Combination=new(CombinationMode.AtLeast,
            FloorMask.AbilityPenalty | FloorMask.HpPenalty | FloorMask.Gloom | FloorMask.RegenPenalty,
            FloorMask.HpMpBoost,2)
    };
    private static readonly ItemRule Mist = Sealed with { Trigger=ItemTrigger.Gloom, Reserve=2, Priority=1 };
    private static StrategyBook Book() => new() { Smart=false, Rules=[Mist,Double,Sealed] };

    [Theory]
    [InlineData(1,FloorMask.Blind)]
    [InlineData(2,FloorMask.HpPenalty)]
    [InlineData(3,FloorMask.DamagePenalty)]
    [InlineData(4,FloorMask.Haste)]
    [InlineData(5,FloorMask.AbilityPenalty)]
    [InlineData(6,FloorMask.HpMpBoost)]
    [InlineData(7,FloorMask.Sprint)]
    public void Status_and_positive_effects_are_counted_once(byte status,FloorMask effect)
    {
        var flags=new FloorEffectIds(status,1,1).Active();
        Assert.Equal(effect | FloorMask.ItemPenalty | FloorMask.Gloom,flags);
        foreach (var mode in Enum.GetValues<CombinationMode>())
        {
            var combo=new FloorCombination(mode,effect|FloorMask.Gloom,0,mode==CombinationMode.AtLeast?2:1);
            Assert.True(combo.Valid(3));
            Assert.True(combo.Matches(flags));
            Assert.Equal(mode==CombinationMode.Any,combo.Matches(effect));
            Assert.False((combo with {Exclude=FloorMask.ItemPenalty}).Matches(flags));
        }
    }

    [Fact]
    public void Replay_93_to_97_sequence_preserves_the_last_serenity_for_item_penalty()
    {
        var b=Book();
        var bag=3;
        void Floor(int floor,FloorEffectIds effects,ItemRule? expected)
        {
            var scope=b.Find(3,4,floor,10,out var multi)!;
            Assert.True(multi);
            var selected=b.SelectInScope(scope,false,false,false,false,effects);
            Assert.Same(expected ?? StrategyBook.Blocked,selected);
            if (selected.Allows(bag,false,false,false,0,false,effects)) bag--;
        }
        Floor(93,new(0,3,1),Mist);
        Assert.Equal(2,bag);
        Floor(94,new(1,0,0),null);
        Assert.Equal(2,bag);
        Floor(95,new(2,0,1),Double);
        Assert.Equal(1,bag);
        Floor(96,new(2,6,0),null);
        Floor(97,new(5,1,1),Sealed);
        Assert.Equal(0,bag);
    }

    private static FloorItemExecutor Executor(StrategyBook book, out DutyState duty)
    {
        var ctx=(RunContext)RuntimeHelpers.GetUninitializedObject(typeof(RunContext));
        ctx.FarmingPlan=new FarmingPlan(FarmingMode.DeepProgression,default,1,1,false,false,true,false,false){DungeonId=3};
        duty=new DutyState();
        typeof(DutyState).GetProperty("Floor")!.SetValue(duty,(byte)97);
        typeof(DutyState).GetProperty("DungeonId")!.SetValue(duty,3u);
        typeof(RunContext).GetField("Configuration")!.SetValue(ctx,new FsdSettings { Strategies=book });
        typeof(RunContext).GetField("Duty")!.SetValue(ctx,duty);
        return new FloorItemExecutor(ctx,new PomanderManager(),null,()=>default,(_,_)=>{},(_,_)=>{});
    }

    private static void Observe(DutyState duty, FloorEffectIds effects) =>
        typeof(DutyState).GetProperty("FloorEffects",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(duty,effects);

    [Fact]
    public unsafe void Executor_checks_live_floor_for_overflow_and_spends_only_once_across_tiers()
    {
        var b=Book();
        using var executor=Executor(b,out var duty);
        InstanceContentDeepDungeon dd=default;
        dd.DeepDungeonId=3;
        dd.Floor=97;
        ItemInfoCompat.SetUsable(ref dd.Items[10],true);
        bool Dispatch(InstanceContentDeepDungeon* state) => executor.CanDispatchPomander(10,state,
            FarmingMode.DeepProgression,FloorItemUsePurpose.GoldChestOvercap,false,FixedPartyOptions.Disabled,1000,()=>0);
        dd.Items[10].Count=3;
        dd.DeepDungeonStatusId=1;
        Observe(duty,DutyState.ReadFloorEffects(&dd));
        Assert.False(Dispatch(&dd));
        dd.DeepDungeonDangerId=1;
        Assert.False(Dispatch(&dd)); // changed since the last duty snapshot
        Observe(duty,DutyState.ReadFloorEffects(&dd));
        Assert.True(Dispatch(&dd));
        dd.Items[10].Count=2;
        Assert.False(Dispatch(&dd));
        dd.DeepDungeonStatusId=2;
        Observe(duty,DutyState.ReadFloorEffects(&dd));
        Assert.True(Dispatch(&dd));
        dd.Items[10].Count=1;
        Assert.False(Dispatch(&dd));
        dd.DeepDungeonStatusId=5;
        dd.DeepDungeonBanId=1;
        Observe(duty,DutyState.ReadFloorEffects(&dd));
        Assert.True(Dispatch(&dd));
        dd.PassageProgress=11;
        Assert.False(Dispatch(&dd));
        dd.PassageProgress=0;
        var pending=executor.Session.Begin(new FloorItemUseKey(FloorItemUseKind.Pomander,10),
            FloorItemUsePurpose.Automatic,1,DateTime.UtcNow,"test",false,0,0,0);
        executor.ConfirmPending(pending,1000);
        dd.Items[10].Count=3;
        dd.DeepDungeonBanId=0;
        Observe(duty,DutyState.ReadFloorEffects(&dd));
        Assert.False(Dispatch(&dd));
    }

    [Fact]
    public void Stone_condition_and_reserve_are_per_type_and_respect_exclusions()
    {
        var b=Book();
        b.Rules=[Double with { Slot=101 }, Sealed with {Slot=101,Trigger=ItemTrigger.Combat,Priority=1,Reserve=2}];
        using var executor=Executor(b,out var duty);
        Observe(duty,new(5,4,1));
        Assert.True(executor.StoneRuleAllows(1,2,true,0));
        Assert.False(executor.StoneRuleAllows(1,1,true,0));
        Observe(duty,new(6,4,1));
        Assert.False(executor.StoneRuleAllows(1,2,true,0));
        Assert.False(executor.StoneRuleAllows(1,3,false,0));
        Assert.True(executor.StoneRuleAllows(1,3,true,0));
        Assert.True(executor.StoneRuleAllows(2,1,false,0));
    }

    [Fact]
    public void Stronger_reserve_cannot_be_undercut_and_exclusion_is_local()
    {
        var b=Book();
        var loose=Mist with { Reserve=0 };
        b.Rules[0]=loose;
        var danger=new FloorEffectIds(5,4,1);
        var chosen=b.SelectInScope(Double,false,true,false,false,danger);
        Assert.Same(Double,chosen);
        Assert.False(chosen.Allows(1,false,true,false,4,false,danger));
        Assert.Same(loose,b.SelectInScope(Double,false,true,false,false,new(6,4,1)));
        b.Rules[1]=Double with { Priority=0 };
        Assert.Same(loose,b.SelectInScope(Double,false,true,false,false,danger));
        b.Rules[1]=Double with { Priority=loose.Priority };
        Assert.Same(loose,b.SelectInScope(Double,false,true,false,false,danger));
        var fallback=Sealed with { Trigger=ItemTrigger.Default };
        b.Rules.Add(fallback);
        Assert.Same(loose,b.SelectInScope(Double,false,true,false,false,danger));
        Assert.Same(fallback,b.SelectInScope(Double,false,true,false,false,default));
    }

    [Fact]
    public void A_narrower_scope_cannot_inherit_an_unrelated_wider_rule()
    {
        var b=Book();
        var special=Sealed with {First=97,Last=97,Trigger=ItemTrigger.Blind};
        b.Rules.Add(special);
        Assert.Same(special,b.Find(3,4,97,10,out bool grouped));
        Assert.False(grouped);
        Assert.Same(Sealed,b.Find(3,4,96,10,out grouped));
        Assert.True(grouped);
        b.Smart=true;
        Assert.Null(b.Find(3,4,97,10));
    }

    [Fact]
    public void Editing_does_not_overwrite_siblings_duplicates_or_saved_rules()
    {
        var b=Book();
        var preset=new StrategyPreset(2,"High floors",45,75,false,b.Rules.ToArray());
        b.Saved.Add(preset);
        var copy=StrategyBook.Export(preset);
        var replacement=Double with {Reserve=0};
        Assert.False(b.SaveRule(replacement,null));
        Assert.False(b.SaveRule(Mist,Double));
        Assert.True(b.SaveRule(replacement,Double));
        Assert.False(b.SaveRule(Sealed with {First=97},Double));
        Assert.True(b.SaveRule(Sealed with {First=97},null));
        Assert.Equal(new[]{Mist,replacement,Sealed,Sealed with {First=97}},b.Rules);
        Assert.Equal(copy,StrategyBook.Export(b.Saved.Single()));
    }

    [Fact]
    public void Old_share_remains_exact_and_v2_roundtrips_without_auto_applying()
    {
        const string original="""{"Version":1,"Name":"old","DungeonHp":45,"GeneralHp":75,"Smart":false,"Rules":[{"Dungeon":3,"Mode":4,"First":91,"Last":98,"Slot":10,"Reserve":1,"Trigger":0,"Priority":6}]}""";
        var s=new FsdSettings();
        var b=s.Strategies;
        Assert.True(b.Import(original));
        Assert.Equal(original,StrategyBook.Export(b.Saved[0]));
        Assert.True(StrategyBook.Apply(s,b.Saved[0]));
        var current=b.Rules.Single();
        Assert.Equal(6,current.Priority);
        Assert.Equal(1,StrategyBook.ShareVersion([current]));
        Assert.Equal(2,StrategyBook.ShareVersion([Double]));
        Assert.Equal(2,StrategyBook.ShareVersion([Sealed,Mist]));
        var share=new StrategyPreset(2,"multi",75,50,false,Book().Rules.ToArray());
        Assert.True(b.Import(StrategyBook.Export(share)));
        Assert.Same(current,b.Rules.Single());
        var restored=JsonSerializer.Deserialize<StrategyBook>(JsonSerializer.Serialize(b))!;
        Assert.True(StrategyBook.Apply(s,restored.Saved[1]));
        Assert.Equal(share.Rules,b.Rules);
        Assert.Equal(original,StrategyBook.Export(b.Saved[0]));
    }

    [Fact]
    public void Invalid_combinations_and_duplicates_do_not_replace_anything()
    {
        var b=Book();
        var ok=new StrategyPreset(2,"test",45,75,false,[Double]);
        var before=JsonSerializer.Serialize(b);
        foreach(var bad in new FloorCombination?[]{
            null,new(CombinationMode.Any,0,0,1),new(CombinationMode.Any,FloorMask.Gloom,FloorMask.Gloom,1),
            new(CombinationMode.All,FloorMask.Haste|FloorMask.Blind,0,1),
            new(CombinationMode.AtLeast,FloorMask.MagicitePenalty|FloorMask.ItemPenalty,0,2),
            new(CombinationMode.AtLeast,FloorMask.Gloom,0,0),new(CombinationMode.AtLeast,FloorMask.Gloom,0,2),
            new(CombinationMode.Any,FloorMask.IncensePenalty,0,1),new(CombinationMode.Any,(FloorMask)65536,0,1),
            new((CombinationMode)8,FloorMask.Gloom,0,1)})
            Assert.False(b.Import(StrategyBook.Export(ok with {Rules=[Double with {Combination=bad}]})));
        Assert.False(b.Import(StrategyBook.Export(ok with {Rules=[Sealed,Mist],Version=1})));
        Assert.False(b.Import(StrategyBook.Export(ok with {Rules=[Double,Double with {Priority=1}]})));
        Assert.False(b.Import(StrategyBook.Export(ok with {Version=1})));
        Assert.False(b.Import(StrategyBook.Export(ok).Replace("\"Minimum\":2","\"Minimum\":1,\"Minimum\":2")));
        Assert.Equal(before,JsonSerializer.Serialize(b));
    }

    [Theory]
    [InlineData(UiLanguage.Simplified)]
    [InlineData(UiLanguage.Traditional)]
    [InlineData(UiLanguage.English)]
    public void Tier_labels_and_descriptions_keep_all_legacy_values(UiLanguage language)
    {
        var saved=DdhLanguage.Current;
        var settings=new FsdSettings();
        try
        {
            DdhLanguage.Select(settings,language);
            Assert.Equal(new[]{0,1,1,1,2,2,2,3,3,4},Enumerable.Range(0,10).Select(FsdEngine.RulePriorityTier));
            Assert.Equal(10,Enumerable.Range(0,10).Select(FsdEngine.RulePriorityLabel).Distinct().Count());
            var label=FsdEngine.CombinationSummary(Double.Combination!);
            Assert.Contains("2",label);
            Assert.Contains(language==UiLanguage.English?"Exclude":"排除",label);
        }
        finally { DdhLanguage.Select(settings,saved); }
    }
}
