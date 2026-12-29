#nullable enable
using System;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Dalamud.Game.ClientState.Objects.Types;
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
public class RangedThreatTests
{
    private static readonly ItemRule Rule = new(3,4,91,98,10,0,ItemTrigger.ItemPenalty,9)
        {Threat=new(ThreatKind.Unavoidable,false)};
    private static readonly FloorEffectIds Ban = new(5,1,1);
    private static readonly RangedThreat Idle = new(true,true,false,false,true);
    private static readonly RangedThreat Pull = Idle with {Pull=true};
    private static readonly RangedThreat Engaged = Idle with {Engaged=true};

    [Theory]
    [InlineData(1,"5479 4996 5005 5017 5019 5020 5026 5301 5303 5305 5335 5480 5381 5375 5390 5399 5402 5404 5405 5412 5437 5431 5433 5434 5463 5472 5473 5331")]
    [InlineData(2,"7276 7280 7288 7290 7291 7313 7315 7322 7330 7332 7336 7344 7358 7378 7379 7380 7387")]
    [InlineData(3,"12112 12118 12114 12121 12120 12132 12134 12169 12161 12180 12222 12216 12229 12224 12223 12232 12212 12225 12235 12322")]
    [InlineData(4,"8642 14136 14137 14145 14180 14210 14213 14207 14219 14204")]
    public void Offset_reports_are_separate_from_attack_rank(int dungeon,string ids)
    {
        foreach(var id in ids.Split(' ').Select(uint.Parse))
        {
            Assert.True(OffsetRangedCatalog.Contains((uint)dungeon,id));
            for(uint other=1;other<=4;other++)
                if (other!=dungeon) Assert.False(OffsetRangedCatalog.Contains(other,id));
        }
        Assert.False(OffsetRangedCatalog.Contains((uint)dungeon,0));
        foreach(uint melee in new uint[]{4981,5366,12146,12195,12205,12230,12227})
            Assert.False(OffsetRangedCatalog.Contains((uint)dungeon,melee));
    }

    [Theory]
    [InlineData(ThreatKind.Observed,true,true,true,true)]
    [InlineData(ThreatKind.Nearby,false,true,true,true)]
    [InlineData(ThreatKind.BeforePull,false,false,true,false)]
    [InlineData(ThreatKind.Engaged,false,false,false,true)]
    [InlineData(ThreatKind.Unavoidable,false,false,true,true)]
    public void Extra_filter_is_anded_with_floor_and_reserve(ThreatKind kind,bool far,bool near,bool pull,bool aggro)
    {
        var r=Rule with { Threat=new(kind,true), Reserve=1 };
        bool Test(RangedThreat state)=>r.Allows(2,false,state.Engaged,false,0,false,Ban,state);
        Assert.False(Test(default));
        Assert.Equal(far,Test(Idle with {Nearby=false}));
        Assert.Equal(near,Test(Idle));
        Assert.Equal(pull,Test(Pull));
        Assert.Equal(aggro,Test(Engaged));
        var threat=pull?Pull:Engaged;
        Assert.False(Test(threat with {Underground=false}));
        Assert.False(r.Allows(1,false,true,false,4,false,Ban,threat));
        Assert.False(r.Allows(2,false,true,false,4,false,new(5,0,1),threat));
        Assert.False(r.Allows(2,true,true,false,4,false,Ban,threat));
        Assert.False((r with {Priority=0}).Allows(2,false,false,false,0,false,Ban,threat));
    }

    private static IBattleNpc Mob(uint name,float distance)
    {
        var npc=DispatchProxy.Create<IBattleNpc,PriorityAggroTests.Fake>();
        var actor=(PriorityAggroTests.Fake)npc;
        actor.NameId=name;
        actor.Hp=1;
        actor.InCombat=false;
        actor.Position=new(distance,0,0);
        return npc;
    }

    [Fact]
    public void Loaded_objects_update_when_approaching_dying_or_unloading()
    {
        var drone=Mob(12223,26);
        var fake=(PriorityAggroTests.Fake)drone;
        bool mine=false;
        RangedObservation Scan() => RangedObservation.Scan(3,new Vector3(0,-7,0),42,
            new[]{Mob(12227,1),drone,Mob(14180,1)},(_,_)=>mine);
        Assert.Equal(new RangedObservation(12223,0,0),Scan());
        fake.Position=new(25,0,0);
        Assert.Equal(new RangedObservation(12223,12223,0),Scan());
        Assert.True(RangedObservation.WillPull(drone,Vector3.Zero,25,false,false));
        Assert.False(RangedObservation.WillPull(drone,Vector3.Zero,15,false,false));
        Assert.False(RangedObservation.WillPull(drone,Vector3.Zero,25,false,true));
        Assert.False(RangedObservation.WillPull(drone,Vector3.Zero,25,true,false));
        fake.InCombat=true;
        Assert.False(RangedObservation.WillPull(drone,Vector3.Zero,25,false,false));
        Assert.False(Scan().Snapshot(true,false).Engaged);
        mine=true;
        Assert.Equal(Engaged,Scan().Snapshot(true,false));
        fake.Targetable=false;
        Assert.Equal(default,Scan());
        fake.Targetable=true;
        fake.Dead=true;
        Assert.Equal(default,Scan());
        fake.Dead=false;
        fake.Hp=0;
        Assert.Equal(default,Scan());
        Assert.Equal(default,RangedObservation.Scan(3,default,42,Array.Empty<IBattleNpc>(),(_,_)=>true));
    }

    [Fact]
    public void No_wait_without_stock_or_threat_and_continuous_wait_cannot_restart()
    {
        var wait=new SerenityWait();
        Assert.False(wait.Update(0,true,false));
        Assert.True(wait.Update(1,true,true));
        for(int i=101;i<4001;i+=100) Assert.True(wait.Update(i,true,true));
        for(int i=4001;i<12000;i+=100) Assert.False(wait.Update(i,true,true));
        Assert.False(wait.Update(12000,false,true));
        Assert.True(wait.Update(14000,true,true));
        Assert.False(wait.Update(14001,true,false));
        Assert.True(wait.Update(16000,true,true));
        Assert.True(wait.Update(19000,true,true));
        Assert.False(wait.Update(20500,true,true));
    }

    [Fact]
    public unsafe void Dispatcher_rechecks_imminent_pull_reserve_member_and_passage()
    {
        var ctx=(RunContext)RuntimeHelpers.GetUninitializedObject(typeof(RunContext));
        ctx.FarmingPlan=new FarmingPlan(FarmingMode.DeepProgression,default,1,1,false,false,true,false,false){DungeonId=3};
        var book=new StrategyBook { Smart=false, Rules=[Rule] };
        var duty=new DutyState();
        typeof(DutyState).GetProperty("Floor")!.SetValue(duty,(byte)97);
        typeof(DutyState).GetProperty("DungeonId")!.SetValue(duty,3u);
        typeof(DutyState).GetProperty("FloorEffects",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(duty,Ban);
        typeof(RunContext).GetField("Configuration")!.SetValue(ctx,new FsdSettings { Strategies=book });
        typeof(RunContext).GetField("Duty")!.SetValue(ctx,duty);
        using var executor=new FloorItemExecutor(ctx,new PomanderManager(),null,()=>default,(_,_)=>{},(_,_)=>{});
        InstanceContentDeepDungeon dd=default;
        dd.DeepDungeonId=3; dd.Floor=97; dd.DeepDungeonBanId=1; dd.DeepDungeonStatusId=5; dd.DeepDungeonDangerId=1;
        dd.Items[10].Count=1;
        ItemInfoCompat.SetUsable(ref dd.Items[10],true);
        bool Dispatch(InstanceContentDeepDungeon* state,bool member=false)=>executor.CanDispatchPomander(10,state,
            FarmingMode.DeepProgression,FloorItemUsePurpose.GoldChestOvercap,false,
            new FixedPartyOptions(member,FixedPartyRole.Member),1000,()=>0);
        Assert.False(Dispatch(&dd));
        typeof(FloorItemExecutor).GetProperty("MonitoringRanged",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(executor,true);
        var flag=typeof(FloorItemExecutor).GetField("_pull",BindingFlags.Instance|BindingFlags.NonPublic)!;
        flag.SetValue(executor,true);
        Assert.True(Dispatch(&dd));
        Assert.False(Dispatch(&dd,true));
        dd.PassageProgress=11;
        Assert.False(Dispatch(&dd));
        dd.PassageProgress=0;
        dd.Items[10].Count=0;
        Assert.False(Dispatch(&dd));
        dd.Items[10].Count=1;
        dd.DeepDungeonBanId=0;
        Assert.False(Dispatch(&dd));
        dd.DeepDungeonBanId=1;
        flag.SetValue(executor,false);
        Assert.False(Dispatch(&dd));
    }

    [Fact]
    public void Filtered_rules_preserve_priority_and_v4_shares_without_mutating_old_rules()
    {
        var earlier=Rule with { Threat=new(ThreatKind.Nearby,false),Priority=5,Reserve=2 };
        var b=new StrategyBook {Smart=false};
        Assert.True(b.SaveRule(Rule,null));
        Assert.True(b.SaveRule(earlier,null));
        Assert.False(b.SaveRule(Rule with {Reserve=1},null));
        ItemRule Pick(RangedThreat state)=>b.SelectInScope(Rule,false,false,false,false,Ban,threat:state);
        Assert.Same(earlier,Pick(Idle));
        Assert.Same(Rule,Pick(Pull));
        Assert.Same(StrategyBook.Blocked,Pick(default));
        Assert.Equal(4,StrategyBook.ShareVersion(b.Rules.ToArray()));
        var p=new StrategyPreset(4,"ranged",75,50,false,b.Rules.ToArray());
        var imported=new StrategyBook();
        Assert.True(imported.Import(StrategyBook.Export(p)));
        Assert.Equal(p.Rules,imported.Saved[0].Rules);
        Assert.False(StrategyBook.Valid(p with {Version=3}));
        Assert.False(StrategyBook.Valid(Rule with {Threat=new((ThreatKind)99,false)}));
        Assert.False(StrategyBook.Valid(Rule with {Trigger=ItemTrigger.Boss}));
        Assert.False(StrategyBook.Valid(Rule with {Trigger=ItemTrigger.Combat,Threat=new(ThreatKind.BeforePull,false)}));
        Assert.DoesNotContain("Threat",StrategyBook.Export(p with {Version=1, Rules=[Rule with {Threat=null}]}));
    }

    [Theory]
    [InlineData(UiLanguage.Simplified)]
    [InlineData(UiLanguage.Traditional)]
    [InlineData(UiLanguage.English)]
    public void Filter_labels_cover_all_five_choices(UiLanguage language)
    {
        var old=DdhLanguage.Current;
        var config=new FsdSettings();
        try
        {
            DdhLanguage.Select(config,language);
            var labels=Enum.GetValues<ThreatKind>().Select(k=>FsdEngine.RangedFilterSummary(new(k,true))).ToArray();
            Assert.Equal(5,labels.Distinct().Count());
            Assert.Contains("25",labels[1]);
        }
        finally { DdhLanguage.Select(config,old); }
    }
}
