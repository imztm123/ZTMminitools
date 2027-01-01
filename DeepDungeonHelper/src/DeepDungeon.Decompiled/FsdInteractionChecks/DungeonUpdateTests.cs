using System;
using System.Numerics;
using System.Collections.Generic;
using DeepDungeon.Fsd.Dalamud.Coord;
using System.Reflection;
using System.Text.Json;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using Xunit;

namespace FsdInteractionChecks;

[Collection("Language")]
public sealed class DungeonUpdateTests
{
    [Fact]
    public void Switch_and_reload_preserve_ids_and_search_across_languages()
    {
        var old = DdhLanguage.Current;
        var settings = new FsdSettings();
        try
        {
            DdhLanguage.Select(settings, UiLanguage.Traditional);
            var json = JsonSerializer.Serialize(settings);
            DdhLanguage.Select(settings, UiLanguage.English);
            Assert.Equal("Search", DdhLanguage.Text("搜索","Search"));
            DdhLanguage.Load(JsonSerializer.Deserialize<FsdSettings>(json)!);
            Assert.Equal("傳送門開啟##设置",DdhLanguage.Text("传送门开启##设置","Passage open##设置"));
            Assert.Equal("戰鬥",DdhLanguage.Text("战斗","Battle"));
            Assert.Equal("U宮專屬·大漩渦",FsdEngine.RuleItemLabel(3,12,false));
            Assert.Equal("測試訊息",RemoteMessage.Test.Subject);
            Assert.Equal("正統優雷卡",GenericRecoveryPotionCatalog.GetOption(38956).Hint);
            Assert.True(FsdEngine.SearchContains("強制移動","移动辅助"));
            Assert.True(FsdEngine.SearchContains("SPRINT","移动辅助"));
            Assert.True(FsdEngine.SearchContains("分宫","移动辅助"));
            DdhLanguage.Select(settings,UiLanguage.Simplified);
            Assert.Equal("正统优雷卡",GenericRecoveryPotionCatalog.GetOption(38956).Hint);
            Assert.False(settings.UseEnglishUi || settings.UseTraditionalChineseUi);
        }
        finally { DdhLanguage.Select(settings,old); }
    }

    [Fact]
    public void Shared_settings_and_separate_skip_lists_roundtrip_without_saving_guard()
    {
        var settings=JsonSerializer.Deserialize<FsdSettings>("""{"AutoSprint":true,"MovementSpeedIncrease":1.4,"AutoSprintCustomSkipStatusIds":[987654]}""")!;
        Assert.False(settings.SeparateMovement);
        Assert.Same(settings,settings.MovementFor(3));
        settings.SeparateMovement=true;
        for(uint id=1;id<=4;id++)
        {
            var item = settings.MovementFor(id);
            Assert.True(item.AutoSprint);
            Assert.Equal(1.4f,item.MovementSpeedIncrease);
            Assert.NotSame(settings.AutoSprintCustomSkipStatusIds,item.AutoSprintCustomSkipStatusIds);
            item.MovementSpeedIncrease=id;
        }
        settings.MovementFor(2).AutoSprintCustomSkipStatusIds.Clear();
        settings.MovementFor(3).AntiKnockback=true;
        settings.SelectMovementScope(3,true);
        Assert.True(settings.UseAntiKnockback() && settings.UseForceMovement());
        Assert.False(settings.MovementFor(3).ForceMovementEnabled);
        var restored = JsonSerializer.Deserialize<FsdSettings>(JsonSerializer.Serialize(settings))!;
        restored.SelectMovementScope(3,false);
        Assert.True(restored.UseAntiKnockback());
        Assert.False(restored.UseForceMovement());
        Assert.Equal(3f,restored.ActiveMovement().MovementSpeedIncrease);
        restored.SelectMovementScope(2,true);
        Assert.False(restored.UseAntiKnockback() || restored.UseForceMovement());
        Assert.Empty(restored.ActiveMovement().AutoSprintCustomSkipStatusIds);
        restored.SeparateMovement=false;
        Assert.Equal(1.4f,restored.ActiveMovement().MovementSpeedIncrease);
        Assert.Single(restored.ActiveMovement().AutoSprintCustomSkipStatusIds);
    }

    [Fact]
    public void Orthos_guard_is_limited_to_the_live_floor_80_battle()
    {
        var state=new DeepDungeonStateSnapshot(true,true,true,3,80,DeepDungeonFloorKind.Boss,false,1);
        Assert.True(BossKiteSpeedPauseBridge.OrthosGuard(state,true,true));
        Assert.False(BossKiteSpeedPauseBridge.OrthosGuard(state,true,false));
        Assert.False(BossKiteSpeedPauseBridge.OrthosGuard(state,false,true));
        Assert.False(BossKiteSpeedPauseBridge.OrthosGuard(state with {IsTransitioning=true},true,true));
        Assert.False(BossKiteSpeedPauseBridge.OrthosGuard(state with {DungeonId=4},true,true));
        Assert.False(BossKiteSpeedPauseBridge.OrthosGuard(state with {Floor=90},true,true));
    }

    [Theory]
    [InlineData(1,193,300)]
    [InlineData(2,71,600)]
    [InlineData(3,95,600)]
    [InlineData(4,21,60)]
    public void Mini_preserves_previous_times_and_carries_next_floor_effects(int dungeon,int floor,int period)
    {
        uint area=(uint)dungeon;
        Assert.Equal(period,FloorPanelTracker.Interval(area,floor));
        Assert.Equal(0,FloorPanelTracker.Interval(area,80));
        var tracker=new FloorPanelTracker();
        var initial=tracker.Sample(area,floor,6,1|8,2,1000);
        Assert.Contains("50%",initial.Passage);
        Assert.True(initial.Enabled(3));
        Assert.False(initial.Enabled(0));
        Assert.Equal(2,initial.Aggro);
        tracker.Sample(area,floor,11,1,0,11000);
        tracker.Pause();
        var next=tracker.Sample(area,floor+1,1,0,0,41000);
        Assert.True(next.Enabled(0));
        Assert.False(next.Enabled(3));
        Assert.Equal("00:10",next.Times[(floor-1)%10]);
        Assert.Equal("00:00",next.Times[floor%10]);
        tracker.Reset();
        Assert.False(tracker.Sample(area,floor,11,0,0,42000).Enabled(0));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Revealed_only_and_interrupted_gold_are_separate_from_blind_search(int area)
    {
        var options=new RunOptions { OpenGold=true, BandedEnabled=false };
        var plan=new FarmingPlan(FarmingMode.DeepProgression,default,1,1,false,false,true,false,false){ DungeonId=(uint)area };
        foreach (var mode in new[]{ FarmingMode.DeepProgression,FarmingMode.SpeedLeveling,FarmingMode.Aetherpool })
        {
            var policy=FloorWorkPolicyBuilder.Build(plan with {Mode=mode},options);
            Assert.True(policy.IncludeBanded(true,false,false));
            Assert.False(policy.IncludeBanded(true,false,true));
            Assert.False(policy.SearchHoard);
            Assert.Equal(mode==FarmingMode.DeepProgression,policy.ResumeGold);
        }
        Assert.False(FloorWorkPolicyBuilder.Build(plan with { Mode=FarmingMode.HoardDiscovery },options).IncludeBanded(false,false,false));
        Assert.True(FloorWorkPolicyBuilder.Build(plan with { FixedParty=new(true,FixedPartyRole.Leader) },options).ResumeGold);
        Assert.False(FloorWorkPolicyBuilder.Build(plan with { FixedParty=new(true,FixedPartyRole.Member) },options).CollectRevealed);
        options.OpenGold=false;
        Assert.False(FloorWorkPolicyBuilder.Build(plan,options).ResumeGold);
    }

    [Fact]
    public void Live_banded_interaction_is_allowed_even_with_all_normal_chests_disabled()
    {
        var options = new RunOptions { BandedEnabled = false };
        var plan = new FarmingPlan(FarmingMode.SpeedLeveling,default,1,1,false,false,true,false,false);
        var chest = new FsdChestInteraction(new FsdSettings(),new RunOptionsProvider(options))
        {
            CollectRevealed = current => FloorWorkPolicyBuilder.Build(plan, current).CollectRevealed
        };
        Assert.True(chest.IsAllowedChest(FloorChestKind.Banded,options));
        Assert.False(chest.IsAllowedChest(FloorChestKind.Gold,options));
        Assert.False(options.BandedEnabled);
        plan = plan with { Mode = FarmingMode.DeepProgression };
        Assert.True(chest.IsAllowedChest(FloorChestKind.Banded,options));
        plan = plan with { Mode = FarmingMode.HoardDiscovery };
        Assert.False(chest.IsAllowedChest(FloorChestKind.Banded,options));
        plan = plan with { Mode = FarmingMode.Hoard };
        Assert.False(chest.IsAllowedChest(FloorChestKind.Banded,options));
    }

    [Fact]
    public void Cancelled_gold_remains_required_across_combat_and_other_chest_outcomes()
    {
        var knowledge = new RunKnowledge();
        knowledge.BeginFloor(1L, 4u, 71, 0, 0);
        using var driver = new ObjectiveSiteDriver();
        var policy = new FloorWorkPolicy(false,false,false,true,false,false) { ResumeGold = true };
        driver.ConfigureWork(null!, knowledge, () => policy, (_, _) => { }, _ => true);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(ObjectiveSiteDriver);
        type.GetField("_workPolicy", flags)!.SetValue(driver,policy);
        var pinned = (HashSet<string>)type.GetField("_interruptedGold", flags)!.GetValue(driver)!;
        var commit = type.GetMethod("CommitHead", flags)!;
        var gold = new ObjectiveSite(1, ObjectiveSiteKind.ConfirmedChest, 0, Vector3.Zero, 0f, 0f,
            ObjectiveSiteStatus.Open, null, FloorChestKind.Gold, "chest:1", 777uL);
        foreach (var site in new[] { gold, gold with { Key = "chest:2" } })
        {
            commit.Invoke(driver,[site]);
            driver.SetActivity(new FloorActivity(false,true));
            driver.ReportWorkOutcome(driver.HeadToken,site,SiteWorkOutcome.Cancelled,null,null,null,null);
            driver.SetActivity(new FloorActivity(true,false));
            Assert.Contains(site.Key,pinned);
        }
        Assert.Equal(2,pinned.Count);
        commit.Invoke(driver,[gold]);
        driver.ReportWorkOutcome(driver.HeadToken,gold,SiteWorkOutcome.Completed,null,null,null,null);
        Assert.Equal("chest:2",Assert.Single(pinned));
    }

    [Fact]
    public void Orthos_neutral_cast_scope_preserves_both_species()
    {
        for (int floor = 92; floor <= 99; ++floor)
        {
            Assert.Equal(floor is >= 93 and <= 98, ZaghnalEscape.ScansFloor(3, floor));
            Assert.Equal(floor is >= 95 and <= 98, ZaghnalEscape.Applies(3, floor, 12227));
            Assert.Equal(floor is >= 93 and <= 95, ZaghnalEscape.Applies(3, floor, 12230));
            Assert.False(ZaghnalEscape.Applies(2, floor, 12227));
        }
        Assert.True(ZaghnalEscape.MatchesAction(12227,32931));
        Assert.False(ZaghnalEscape.MatchesAction(12230,32931));
        Assert.False(ZaghnalEscape.MatchesAction(12227,32937));
        Assert.Equal(10f,ZaghnalEscape.Radius(32888));
        ZaghnalEscape.Circle[] hazards = [new(Vector3.Zero,ZaghnalEscape.Radius(32931))];
        var goal = ZaghnalEscape.Find(hazards,new Vector3(12,-7,0),p=>p);
        Assert.True(goal.HasValue && ZaghnalEscape.Clearance(hazards,goal.Value)>=5.5f);
    }

    [Theory]
    [InlineData(32931,30)]
    [InlineData(32937,30)]
    [InlineData(33080,60)]
    public void Roar_leaves_five_metres_after_arrival_even_with_height_offset(int action,int radius)
    {
        Assert.Equal(75f,ZaghnalEscape.ScanRadius);
        Assert.Equal((float)radius,ZaghnalEscape.Radius((uint)action));
        ZaghnalEscape.Circle[] circles = [new(Vector3.Zero,radius)];
        var start = new Vector3(radius + 4,-7,0);
        var end = ZaghnalEscape.Find(circles,start,x=>x);
        Assert.NotNull(end);
        Assert.True(ZaghnalEscape.Clearance(circles,end.Value) >= 5.5f);
        Assert.Null(ZaghnalEscape.Find(circles,new Vector3(radius+5,-7,0),x=>x));
    }

    [Fact]
    public void Overlapping_roars_require_a_common_exit_and_no_shortcut_through_another_circle()
    {
        ZaghnalEscape.Circle[] circles = [new(new(-22,0,0),30),new(new(22,0,0),30)];
        var goal = ZaghnalEscape.Find(circles,Vector3.Zero,x=>x);
        Assert.NotNull(goal);
        Assert.True(ZaghnalEscape.Clearance(circles,goal.Value) >= 5.5f);
        Assert.InRange(goal.Value.Length(),27,30);
        ZaghnalEscape.Circle[] neighbour = [new(new(40,0,0),30)];
        Assert.False(ZaghnalEscape.SafeSegment(neighbour,Vector3.Zero,new(80,-7,0)));
        Assert.True(ZaghnalEscape.SafeSegment(neighbour,Vector3.Zero,new(0,-7,80)));
    }

    [Fact]
    public void Three_surrounding_roars_can_escape_between_casters_without_crossing_a_fourth()
    {
        ZaghnalEscape.Circle[] areas = [
            new(new(15,0,0),30),new(new(-7.5f,0,13),30),new(new(-7.5f,0,-13),30),
            new(new(-40,0,0),30)];
        var goal = ZaghnalEscape.Find(areas,Vector3.Zero,x=>x);
        Assert.NotNull(goal);
        Assert.True(ZaghnalEscape.Clearance(areas,goal.Value)>=5.5f);
        Assert.True(ZaghnalEscape.SafeSegment(areas.AsSpan(3),Vector3.Zero,goal.Value));
    }

    [Fact]
    public void Roar_replans_from_a_reachable_corner_if_the_full_escape_is_blocked()
    {
        ZaghnalEscape.Circle[] circles = [new(Vector3.Zero,30)];
        var start = new Vector3(10,-7,0);
        var corner = ZaghnalEscape.Find(circles,start,x=>x.X<=16 && Math.Abs(x.Z)<1 ? x : null);
        Assert.NotNull(corner);
        Assert.True(corner.Value.X > start.X);
        var goal = ZaghnalEscape.Find(circles,corner.Value,x=>x);
        Assert.NotNull(goal);
        Assert.True(ZaghnalEscape.Clearance(circles,goal.Value)>=5.5f);
    }

    [Fact]
    public void Preventive_pull_never_overrides_aggro_passage_interaction_or_evasion()
    {
        Assert.True(ZaghnalEscape.MayPull(false,false,false,false));
        Assert.False(ZaghnalEscape.MayPull(true,false,false,false));
        Assert.False(ZaghnalEscape.MayPull(false,true,false,false));
        Assert.False(ZaghnalEscape.MayPull(false,false,true,false));
        Assert.False(ZaghnalEscape.MayPull(false,false,false,true));
        Assert.Equal(0f,ZaghnalEscape.Radius(0));
    }

    [Fact]
    public void Zaghnal_escape_chooses_a_clear_stand_and_never_fabricates_one()
    {
        Assert.True(ZaghnalEscape.Applies(3,95,12230));
        Assert.False(ZaghnalEscape.Applies(3,96,12230));
        Assert.False(ZaghnalEscape.Applies(4,95,12230));
        ZaghnalEscape.Circle[] hazards=[new(new Vector3(0,8,0),30),new(new Vector3(28,0,0),10)];
        var player=new Vector3(22,-7,0);
        var goal=ZaghnalEscape.Find(hazards,player,x=>x);
        Assert.NotNull(goal);
        Assert.True(ZaghnalEscape.Clearance(hazards,goal.Value)>ZaghnalEscape.Clearance(hazards,player));
        Assert.Null(ZaghnalEscape.Find(hazards,player,_=>null));
        Assert.Null(ZaghnalEscape.Find(hazards,new Vector3(60,0,0),x=>x));
    }

    [Fact]
    public void Orthos_floor_92_keeps_respawn_estimate()
    {
        var tracker = new FloorPanelTracker();
        tracker.Sample(3,92,6,0,0,0);
        Assert.Equal("~06:27",tracker.Sample(3,92,6,0,0,213000).Respawn);
    }

    [Fact]
    public void Temporary_pilgrim_guard_is_knockback_only_and_never_persisted()
    {
        var state=new DeepDungeonStateSnapshot(true,true,true,4,90,DeepDungeonFloorKind.Boss,false,1);
        Assert.True(BossKiteSpeedPauseBridge.PilgrimGuard(state,true,true));
        Assert.False(BossKiteSpeedPauseBridge.PilgrimGuard(state,true,false));
        Assert.False(BossKiteSpeedPauseBridge.PilgrimGuard(state,false,true));
        foreach(var bad in new[]{state with {DungeonId=3},state with {Floor=89},state with {Floor=99},
            state with {IsTransitioning=true},state with {IsInDuty=false},state with {IsValid=false},
            state with {FloorKind=DeepDungeonFloorKind.Mob}})
            Assert.False(BossKiteSpeedPauseBridge.PilgrimGuard(bad,true,true));
        foreach(bool separate in new[]{true,false})
        {
            var s=new FsdSettings{SeparateMovement=separate};
            s.SelectMovementScope(4,false,true);
            Assert.True(s.UseAntiKnockback());
            Assert.False(s.UseForceMovement());
            Assert.False(s.ActiveMovement().AntiKnockback);
            var saved=JsonSerializer.Serialize(s);
            Assert.DoesNotContain("PilgrimKnockbackGuard",saved);
            Assert.False(JsonSerializer.Deserialize<FsdSettings>(saved)!.UseAntiKnockback());
            s.SelectMovementScope(4,false);
            Assert.False(s.UseAntiKnockback());
            s.ActiveMovement().AntiKnockback=true;
            s.SelectMovementScope(4,false,true);
            s.SelectMovementScope(4,false);
            Assert.True(s.UseAntiKnockback());
        }
    }

    [Theory,InlineData(14f),InlineData(26f),InlineData(48f)]
    public void Floating_icon_defaults_bounds_and_drag_area(float em)
    {
        var old=JsonSerializer.Deserialize<FsdSettings>("{}")!;
        Assert.Equal(MathF.Round(Math.Clamp(em*2.45f,32,62)),LauncherGesture.Edge(em,old.LauncherScalePercent));
        foreach(int x in new[]{-1,60,80,100,125,200,500})
        {
            old.LauncherScalePercent=x;
            var config=JsonSerializer.Deserialize<FsdSettings>(JsonSerializer.Serialize(old))!;
            Assert.Equal(Math.Clamp(x,60,200),config.LauncherScalePercent);
            var space=new Vector2(600,340)-new Vector2(8+LauncherGesture.Edge(em,config.LauncherScalePercent));
            var point=LauncherGesture.Restore(Vector2.One,new Vector2(4),space,em);
            Assert.Equal(Vector2.One,LauncherGesture.Normalize(point,new Vector2(4),space));
        }
    }

}
