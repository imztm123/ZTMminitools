#nullable enable
using System;
using System.Numerics;
using System.Text.Json;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

[Collection("Language")]
public sealed class EntranceTravelTests
{
    private static EntranceRoute Route(uint dungeon)
    {
        Assert.True(EntranceRoute.TryGet(dungeon,out var r));
        return r;
    }

    [Theory]
    [InlineData(1u,153u,5u,1017323u,187.5513f,7.208317f,-39.25242f)]
    [InlineData(2u,613u,106u,1025846u,-2.001869f,3.03082f,-611.3362f)]
    [InlineData(3u,156u,24u,1044504u,670.0607f,-1.194895f,-112.0192f)]
    [InlineData(4u,816u,146u,1054942u,424.1191f,89.42914f,-772.2455f)]
    public void Crystal_then_verified_entrance(uint area,uint zone,uint crystal,uint npc,float x,float y,float z)
    {
        var r=Route(area);
        Assert.Equal(zone,r.Zone);
        Assert.Equal(npc,r.Npc);
        Assert.Equal(crystal,r.Crystal);
        Assert.True(r.MatchesNpc(npc,new(x,y,z)));
        Assert.False(r.MatchesNpc(npc+1,r.Origin));
        Assert.False(r.MatchesNpc(npc,r.Origin+Vector3.UnitY*7f));
        Vector3 at=r.ApproachPoint(null,null);
        Assert.InRange(Vector3.Distance(at,r.Origin),1.87f,1.92f);
        var s=new EntranceRouteState();
        Assert.Equal(EntranceStep.Wait,s.Next(100,r,132,true,false,true,false,false,default,null,false,false));
        Assert.False(s.IssuedCrystal);
        Assert.Equal(EntranceStep.Crystal,s.Next(1000,r,132,true,false,false,false,false,default,null,false,false));
        for(int time=1100;time<8000;time+=100)
            Assert.Equal(EntranceStep.AwaitZone,s.Next(time,r,132,true,false,false,false,false,default,null,false,false));
        Assert.Equal(EntranceStep.Load,s.Next(8800,r,0,true,true,false,false,false,default,null,false,false));
        Assert.Equal(EntranceStep.Load,s.Next(10000,r,zone,true,false,false,false,false,default,null,false,false));
        Assert.Equal(EntranceStep.Navigate,s.Next(11500,r,zone,true,false,false,false,false,default,null,false,false));
        Assert.Equal(EntranceStep.Load,s.Next(12000,r,zone,true,false,false,false,false,at,null,false,false));
        Assert.False(s.HandedOff);
        Assert.Equal(EntranceStep.Load,s.Next(14500,r,zone,true,false,false,false,false,at,null,false,false));
        Assert.Equal(EntranceStep.Wait,s.Next(14700,r,zone,true,false,true,false,false,at,r.Origin,false,false));
        Assert.Equal(EntranceStep.Verify,s.Next(15000,r,zone,true,false,false,false,false,at,r.Origin,false,false));
        Assert.Equal(EntranceStep.Ready,s.Next(16500,r,zone,true,false,false,false,false,at,r.Origin,false,false));
        Assert.True(s.HandedOff);
        s.Recheck();
        Assert.False(s.HandedOff);
        Assert.True(s.IssuedCrystal);
        Assert.Equal(EntranceStep.Navigate,s.Next(17000,r,zone,true,false,false,false,false,default,null,false,false));
        Assert.Equal(EntranceStep.Failed,s.Next(18000,r,132,true,false,false,false,false,default,null,false,false));
    }

    [Fact]
    public void Distance_change_revokes_arrival_and_restarts_walking_without_another_teleport()
    {
        var r=Route(3);
        var s=new EntranceRouteState();
        var crystal=new Vector3(40,24,-668);
        EntranceStep At(int time,Vector3 player) =>
            s.Next(time,r,r.Zone,true,false,false,false,false,player,r.Origin,false,false);
        Assert.Equal(EntranceStep.Load,At(0,crystal));
        Assert.Equal(EntranceStep.Navigate,At(1500,crystal));
        Assert.Equal(EntranceStep.Verify,At(1880,r.Origin));
        Assert.Equal(EntranceStep.Navigate,At(2680,crystal));
        for(int t=4300;t<60000;t+=100)
            Assert.Equal(EntranceStep.Navigate,At(t,crystal));
        Assert.False(s.IssuedCrystal);
        Assert.False(s.HandedOff);
        s=new();
        At(0,r.Origin+Vector3.UnitZ*15);
        Assert.Equal(EntranceStep.Navigate,At(2500,r.Origin+Vector3.UnitZ*15));
        Assert.Equal(EntranceStep.Verify,At(3200,r.Origin));
        Assert.Equal(EntranceStep.Ready,At(3800,r.Origin));
    }

    [Fact]
    public void Manual_travel_unknown_map_and_unavailable_character_do_not_request_movements()
    {
        Assert.False(EntranceRoute.TryGet(0,out _));
        Assert.False(EntranceRoute.TryGet(5,out _));
        var r=Route(1);
        var s=new EntranceRouteState();
        Assert.Equal(EntranceStep.Manual,s.Next(100,r,132,false,false,false,false,false,default,null,false,false));
        Assert.False(s.IssuedCrystal);
        Assert.Equal(EntranceStep.Load,s.Next(150,r,0,true,false,false,false,false,default,null,false,false));
        Assert.Equal(EntranceStep.Load,s.Next(200,r,132,true,false,false,false,false,new(float.NaN,0,0),null,false,false));
        Assert.Equal(EntranceStep.Crystal,s.Next(500,r,132,true,false,false,false,false,default,null,false,false));
        Assert.Equal(EntranceStep.Failed,s.Next(900,r,140,true,false,false,false,false,default,null,false,false));
        Assert.Equal(EntranceStep.Failed,s.Next(1400,r,r.Zone,true,false,false,false,false,default,null,false,false));
        s=new();
        s.Next(1,r,132,true,false,false,false,false,default,null,false,false);
        Assert.Equal(EntranceStep.Failed,s.Next(61000,r,132,true,false,false,false,false,default,null,false,false));
    }

    [Fact]
    public void Team_requires_live_same_zone_and_floor_near_the_npc_and_revalidates_departures()
    {
        var r=Route(2);
        Assert.False(EntranceRoute.MemberPresent(r.Zone,156,true,true,r.Origin,r.Origin));
        Assert.False(EntranceRoute.MemberPresent(r.Zone,r.Zone,false,true,r.Origin,r.Origin));
        Assert.False(EntranceRoute.MemberPresent(r.Zone,r.Zone,true,false,r.Origin,r.Origin));
        Assert.False(EntranceRoute.MemberPresent(r.Zone,r.Zone,true,true,r.Origin+Vector3.UnitY*6,r.Origin));
        Assert.False(EntranceRoute.MemberPresent(r.Zone,r.Zone,true,true,r.Origin+Vector3.UnitY*4,r.Origin));
        Assert.True(EntranceRoute.MemberPresent(r.Zone,r.Zone,true,true,r.ApproachPoint(null,null),r.Origin));
        var s=new EntranceRouteState();
        EntranceStep Tick(int t,bool assembled)=>s.Next(t,r,r.Zone,false,false,false,false,false,r.Origin,r.Origin,true,assembled);
        Assert.Equal(EntranceStep.Verify,Tick(0,false));
        Assert.Equal(EntranceStep.Gather,Tick(2000,false));
        Assert.Equal(EntranceStep.Gather,Tick(2200,true));
        Assert.Equal(EntranceStep.Gather,Tick(2700,false));
        Assert.Equal(EntranceStep.Gather,Tick(3100,true));
        Assert.Equal(EntranceStep.Ready,Tick(3900,true));
        Assert.Equal(EntranceStep.Gather,Tick(4100,false));
        Assert.Equal(EntranceStep.Gather,Tick(4300,true));
        Assert.Equal(EntranceStep.Ready,Tick(5200,true));
        Assert.False(s.IssuedCrystal);
    }

    [Fact]
    public void Mounted_and_airborne_do_not_reposition_or_repeat_dismount()
    {
        var r=Route(2);
        var s=new EntranceRouteState();
        EntranceStep Tick(int t,bool mount,bool air)=>s.Next(t,r,r.Zone,true,false,false,mount,air,default,null,false,false);
        Assert.Equal(EntranceStep.Land,Tick(1,true,true));
        Assert.Equal(EntranceStep.Dismount,Tick(1000,true,false));
        Assert.Equal(EntranceStep.Wait,Tick(3300,true,false));
        Assert.Equal(EntranceStep.Land,Tick(6000,true,false));
        Assert.Equal(EntranceStep.Navigate,Tick(6500,false,false));
    }

    [Theory]
    [InlineData(FarmingMode.DeepProgression,SaveUse.Create)]
    [InlineData(FarmingMode.DeepProgression,SaveUse.SavedClimb)]
    [InlineData(FarmingMode.Hoard,SaveUse.Create)]
    [InlineData(FarmingMode.Aetherpool,SaveUse.Prepared)]
    [InlineData(FarmingMode.HoardDiscovery,SaveUse.Prepared)]
    [InlineData(FarmingMode.SpeedLeveling,SaveUse.Create)]
    public void All_outside_starts_skip_in_duty_and_emergency(FarmingMode mode,SaveUse use)
    {
        foreach(uint zone in new uint[]{1,2,3,4})
        {
            var plan=new FarmingPlan(mode,use,1,1,false,true,true,true,true){DungeonId=zone};
            Assert.True(EntranceRouteState.Applies(plan,false));
            Assert.False(EntranceRouteState.Applies(plan,true));
            Assert.False(EntranceRouteState.Applies(plan with {EmergencyTakeover=true},false));
            foreach(var role in new[]{FixedPartyRole.Leader,FixedPartyRole.Member})
                Assert.True(EntranceRouteState.Applies(plan with {FixedParty=new(true,role)},false));
        }
    }

    [Theory]
    [InlineData(false, DeepDungeonTravelMode.Normal)]
    [InlineData(false, DeepDungeonTravelMode.SmartDiveTp)]
    [InlineData(true, DeepDungeonTravelMode.Normal)]
    [InlineData(true, DeepDungeonTravelMode.SmartDiveTp)]
    [InlineData(true, (DeepDungeonTravelMode)99)]
    public void Travel_mode_roundtrips_and_only_unknown_modes_are_rejected(bool enabled,DeepDungeonTravelMode mode)
    {
        var original=new FsdSettings { AutoTravelToEntrance=enabled, EntranceTravelMode=mode };
        var copy=JsonSerializer.Deserialize<FsdSettings>(JsonSerializer.Serialize(original))!;
        Assert.Equal(enabled,copy.AutoTravelToEntrance);
        Assert.Equal(mode,copy.EntranceTravelMode);
        Assert.Null(EntranceTravel.SelectionError(copy,true));
        string? error=EntranceTravel.SelectionError(copy,false);
        if(enabled && mode==(DeepDungeonTravelMode)99)
            Assert.False(string.IsNullOrWhiteSpace(error));
        else
            Assert.Null(error);
        Assert.Equal(mode,copy.EntranceTravelMode);
        copy.EntranceTravelMode=DeepDungeonTravelMode.Normal;
        Assert.Null(EntranceTravel.SelectionError(copy,false));
    }

    [Theory]
    [InlineData(DeepDungeonTravelMode.Normal,false,false)]
    [InlineData(DeepDungeonTravelMode.SmartDiveTp,false,true)]
    [InlineData(DeepDungeonTravelMode.Normal,true,true)]
    [InlineData(DeepDungeonTravelMode.SmartDiveTp,true,true)]
    public void Quick_travel_request_merges_mode_and_legacy_switch(DeepDungeonTravelMode mode,bool legacy,bool requested)
    {
        var settings=new FsdSettings { AutoTravelToEntrance=true, EntranceTravelMode=mode, SmartDiveTpEnabled=legacy };
        Assert.Equal(requested,EntranceTravel.RequestsSmartDiveTp(settings));
        Assert.Equal(requested&&EntranceTravel.SmartDiveTpSupported,EntranceTravel.UseSmartDiveTp(settings));
        Assert.Equal(requested&&!EntranceTravel.SmartDiveTpSupported,EntranceTravel.QuickTravelFallbackRequested(settings));
        Assert.Null(EntranceTravel.SelectionError(settings,false));
    }

    [Fact]
    public void Unsupported_quick_fallback_is_claimed_once_per_travel()
    {
        var guard=new EntranceTravelFallbackGuard();
        Assert.True(guard.TryClaim(requested:true,supported:false));
        Assert.False(guard.TryClaim(requested:true,supported:false));
        guard.Reset();
        Assert.True(guard.TryClaim(requested:true,supported:false));
        Assert.False(guard.TryClaim(requested:false,supported:false));
        Assert.True(EntranceTravel.SmartDiveTpSupported);
        Assert.False(new EntranceTravelFallbackGuard().TryClaim(requested:true,supported:true));
    }

    [Fact]
    public void Smart_dive_tp_mode_and_distance_threshold_are_explicit()
    {
        Assert.True(EntranceTravel.SmartDiveTpSupported);
        Assert.Equal(75f,EntranceTravel.SmartDiveFlightThreshold);
        Assert.False(EntranceTravel.UseSmartDiveTp(new FsdSettings()));
        Assert.True(EntranceTravel.UseSmartDiveTp(new FsdSettings { SmartDiveTpEnabled=true }));
        Assert.True(EntranceTravel.UseSmartDiveTp(new FsdSettings { EntranceTravelMode=DeepDungeonTravelMode.SmartDiveTp }));
        Assert.True(EntranceTravel.UseSmartDiveTp(new FsdSettings { AutoTravelToEntrance=false, SmartDiveTpEnabled=true }));
    }

    [Theory]
    [InlineData("自动前往深宫")]
    [InlineData("常规移动")]
    [InlineData("快速传送")]
    [InlineData("常規移動")]
    [InlineData("快速傳送")]
    [InlineData("quick travel")]
    [InlineData("normal travel")]
    public void Travel_terms_find_the_existing_settings_section(string term) =>
        Assert.True(FsdEngine.SearchContains(term,"探索设置"));

    [Fact]
    public void Legacy_settings_enable_travel_once_and_remember_opt_out()
    {
        var legacy=JsonSerializer.Deserialize<FsdSettings>("{}")!;
        Assert.True(legacy.AutoTravelToEntrance);
        Assert.Equal(DeepDungeonTravelMode.Normal,legacy.EntranceTravelMode);
        var older=JsonSerializer.Deserialize<FsdSettings>("{\"AutoTravelToEntrance\":false}")!;
        Assert.False(older.AutoTravelToEntrance);
        Assert.Equal(DeepDungeonTravelMode.Normal,older.EntranceTravelMode);
        Assert.False(legacy.EntranceTravelTipDismissed);
        legacy.AutoTravelToEntrance=false;
        legacy.EntranceTravelTipDismissed=true;
        var restored=JsonSerializer.Deserialize<FsdSettings>(JsonSerializer.Serialize(legacy))!;
        Assert.False(restored.AutoTravelToEntrance);
        Assert.True(restored.EntranceTravelTipDismissed);
        Assert.True(FsdEngine.SearchContains("入口","探索设置"));
        Assert.True(FsdEngine.SearchContains("步行","探索设置"));
        Assert.True(FsdEngine.SearchContains("Navex","探索设置"));
        Assert.True(FsdEngine.SearchContains("vnavmesh","探索设置"));
        Assert.True(FsdEngine.SearchContains("傳送","探索设置"));
        Assert.True(FsdEngine.SearchContains("teleport","探索设置"));
    }
}
