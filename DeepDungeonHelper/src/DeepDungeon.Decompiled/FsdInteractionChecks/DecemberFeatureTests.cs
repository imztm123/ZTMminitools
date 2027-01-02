#nullable enable
using System.Numerics;
using BossMod;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Runtime;
using MasterPlayer.MechanicRuntime;
using NewFolder3;
using Xunit;

namespace FsdInteractionChecks;

[Collection("Language")]
public sealed class DecemberFeatureTests
{
    private static readonly DateTime Now = DateTime.UnixEpoch;
    private static readonly FarmingPlan Hoard = new(FarmingMode.Hoard,SaveUse.Create,1,2,false,true,true,false,false);
    private static EncounterPlanningSnapshot Attack() =>
        new(1103,42,15772,Now,new(0,0,10),6,true,false,default,new ArenaBoundsCircle(19.5f),
            [new(new SDCircle(default,4),Now.AddSeconds(2.7),EncounterHazardKind.Persistent)],[],[],[])
        { Hints = new([],default,AIHints.SpecialMode.Normal,default,default,false,0,0,0,0,0,false,default) };

    [Fact]
    public void Old_defaults_allow_manual_play_and_no_new_coffer_sweep()
    {
        var prior = System.Text.Json.JsonSerializer.Deserialize<FsdSettings>("{}")!;
        Assert.False(prior.ManualBossMovement);
        Assert.False(prior.Farming.FinishSelectedHoardCoffers);
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(2u)]
    [InlineData(3u)]
    [InlineData(4u)]
    public void All_solo_hoard_coffer_selections_keep_the_treasure_search(uint area)
    {
        for (int mask=0;mask<8;mask++)
        foreach (bool dig in new[]{false,true})
        {
            var opts = new RunOptions {OpenGold=(mask&1)!=0,OpenSilver=(mask&2)!=0,
                OpenBronze=(mask&4)!=0,BandedEnabled=dig};
            var plan = Hoard with { DungeonId=area };
            var old = FloorWorkPolicyBuilder.Build(plan,opts);
            var all = FloorWorkPolicyBuilder.Build(plan,opts,true);
            Assert.Equal(dig,all.SearchHoard);
            Assert.Equal(dig,all.IncludeBanded(false,false,false));
            Assert.Equal(old with { HarvestChests = mask != 0, AllowBandedOnHarvest = mask == 0 || dig },all);
            Assert.Equal((opts.OpenGold,opts.OpenSilver,opts.OpenBronze),(all.OpenGold,all.OpenSilver,all.OpenBronze));
            Assert.False(old.HarvestChests);
        }
        Assert.False(ObjectiveSiteDriver.PassageSearchAllowedAfterHoardAbandon(true,false,true,false));
        Assert.False(ObjectiveSiteDriver.PassageSearchAllowedAfterHoardAbandon(true,true,true,true));
        Assert.True(ObjectiveSiteDriver.PassageSearchAllowedAfterHoardAbandon(true,false,true,true));
    }

    [Fact]
    public void Other_modes_and_party_assignments_stay_the_same()
    {
        var opts = new RunOptions{ OpenSilver=true,BandedEnabled=true };
        foreach (var m in Enum.GetValues<FarmingMode>())
        {
            var plan = Hoard with {Mode=m};
            if (m!=FarmingMode.Hoard)
                Assert.Equal(FloorWorkPolicyBuilder.Build(plan,opts),FloorWorkPolicyBuilder.Build(plan,opts,true));
            foreach (var role in new[]{FixedPartyRole.Leader, FixedPartyRole.Member})
            {
                var party = plan with {FixedParty=new(true,role)};
                Assert.Equal(FloorWorkPolicyBuilder.Build(party,opts),FloorWorkPolicyBuilder.Build(party,opts,true));
            }
        }
        opts.DiscoveryOnly=true;
        Assert.False(FloorWorkPolicyBuilder.Build(Hoard,opts,true).HarvestChests);
    }

    [Theory]
    [InlineData(1u,200)]
    [InlineData(2u,100)]
    [InlineData(3u,100)]
    [InlineData(4u,100)]
    public void Idle_assist_only_during_live_boss_combat(uint area, int last)
    {
        for (byte f=1;f<=last;f++)
        {
            var stage = new DeepDungeonStateSnapshot(true,true,true,area,f,DeepDungeonFloorClassifier.Classify(area,f),false,1);
            bool allowed = f != last && (f%10==0 || area is 3 or 4 && f==99);
            Assert.Equal(allowed,ManualBossMovement.Eligible(stage,true,false,false,true,true));
            Assert.False(ManualBossMovement.Eligible(stage,true,true,false,true,true));
            Assert.False(ManualBossMovement.Eligible(stage,false,false,false,true,true));
            Assert.False(ManualBossMovement.Eligible(stage,true,false,true,true,true));
            Assert.False(ManualBossMovement.Eligible(stage,true,false,false,false,true));
            Assert.False(ManualBossMovement.Eligible(stage,true,false,false,true,false));
            Assert.False(ManualBossMovement.Eligible(stage with {IsValid=false},true,false,false,true,true));
            Assert.False(ManualBossMovement.Eligible(stage with {IsTransitioning=true},true,false,false,true,true));
            Assert.False(ManualBossMovement.Eligible(stage with {IsInDuty=false},true,false,false,true,true));
        }
    }

    [Fact]
    public void No_motion_if_manual_override_or_untrusted_frame_or_no_mechanics()
    {
        var a = Attack();
        bool Accept(EncounterPlanningSnapshot? s) => ManualBossMovement.ShouldDodge(s,true,false,1103,Now,default);
        Assert.True(Accept(a));
        Assert.False(Accept(null));
        Assert.False(Accept(a with { BossDead=true }));
        Assert.False(Accept(a with { Territory=1102 }));
        Assert.False(Accept(a with { CapturedAt=Now.AddMilliseconds(-501) }));
        Assert.False(Accept(a with { Hazards=[] }));
        Assert.False(ManualBossMovement.ShouldDodge(a,true,true,1103,Now,default));
        Assert.False(ManualBossMovement.ShouldDodge(a,false,false,1103,Now,default));
        Assert.False(ManualBossMovement.ShouldDodge(a,true,false,1103,Now,new(42,0,0)));
        var noMove = new EncounterHintState([],default,AIHints.SpecialMode.NoMovement,Now,default,false,0,0,0,0,0,false,default);
        Assert.False(Accept(a with {Hints=noMove}));
    }

    [Fact]
    public void Real_boss_planner_leaves_a_circle_without_a_combat_target_goal()
    {
        var snapshot = Attack();
        var planner = new NavigationPlanner();
        Vector2 p = default;
        for (int i=0;i<25;i++)
        {
            var now = Now.AddMilliseconds(100*i);
            var s = snapshot with {CapturedAt=now};
            var route = planner.Plan(new NavigationRequest(now,p,p,.15f,6,null,s),default);
            if (route.Kind != EncounterRouteKind.Ready) continue;
            var follower = new NavigationFollower();
            follower.Adopt(route);
            var cmd = follower.Step(new NavigationObservation(p,default,now,new(20)));
            if (cmd.Kind != NavigationCommandKind.Move) continue;
            var v = cmd.Target-p;
            if (v.LengthSquared() > 0) p += Vector2.Normalize(v) * Math.Min(.6f,v.Length());
        }
        Assert.InRange(p.Length(),4.01f,19.5f);
    }

    [Fact]
    public void Supporter_names_are_literal_in_every_language()
    {
        var list = SupporterList.Entries;
        Assert.Equal("transparent-duck", Assert.Single(list, x => x.Tier==SupporterTier.Sun).Nickname);
        Assert.Equal(3,list.Count(x=>x.Tier==SupporterTier.Moon));
        Assert.Equal(2,list.Count(x=>x.Tier==SupporterTier.Star));
        var fox = Assert.Single(list,x=>x.Tier==SupporterTier.Moon && x.Nickname=="狐狸");
        Assert.Equal("狐狸",fox.Nickname);
        var rin = Assert.Single(list,x=>x.Tier==SupporterTier.Moon && x.Nickname=="Rin");
        var shinyu = Assert.Single(list,x=>x.Tier==SupporterTier.Moon && x.Nickname=="Shinyu");
        var star=Assert.Single(list,x=>x.Tier==SupporterTier.Star && x.Nickname=="chiy");
        var anonymous=Assert.Single(list,x=>x.Tier==SupporterTier.Star && x.Nickname==null);
        Assert.True(SupporterList.Fits(90,75,10,175));
        Assert.False(SupporterList.Fits(90,75,10,174));
        var saved=DdhLanguage.Current;
        try
        {
            foreach(var lang in Enum.GetValues<UiLanguage>())
            {
                DdhLanguage.Select(new(),lang);
                Assert.All(list,x=>Assert.NotEmpty(x.Label));
                Assert.Equal("狐狸",fox.Label);
                Assert.Equal("Rin",rin.Label);
                Assert.Equal("Shinyu",shinyu.Label);
                Assert.Equal("chiy",star.Label);
                Assert.Equal(DdhLanguage.Text("匿名支持者","Anonymous supporter"),anonymous.Label);
                Assert.Equal(3,list.Select(x=>x.Tooltip).Distinct().Count());
                Assert.True(FsdEngine.SearchContains(DdhLanguage.Text("特别鸣谢","Special thanks"),"特别鸣谢"));
            }
        }
        finally { DdhLanguage.Select(new(),saved); }
    }

    [Fact]
    public void Keys_and_support_targets_match_each_client()
    {
        Assert.True(FsdEngine.SearchContains("开完本层","宝箱选择"));
        Assert.True(FsdEngine.SearchContains("manual","自动位移"));
        Assert.True(FsdEngine.SearchContains("hide chat","截图模式"));
#if DDH_CN
        Assert.Equal("https://ifdian.net/a/LeftEarbud", FsdWindow.SupportUrl);
#else
        Assert.Equal("https://www.patreon.com/17395251/join", FsdWindow.SupportUrl);
#endif
    }

    [Fact]
    public void The_entrance_screen_and_the_packaged_backend_agree()
    {
        var asm=typeof(FsdEngine).Assembly;
        bool supported=EntranceTravel.SmartDiveTpSupported;
        Assert.Equal(supported,asm.GetType("DeepDungeon.Fsd.Dalamud.DdhSmartDiveTpEnvironment")!=null);
        Assert.Equal(supported,asm.GetType("DeepDungeon.Fsd.Dalamud.DdhSmartDiveTpFeature")!=null);
        var settings = new FsdSettings { AutoTravelToEntrance=true, SmartDiveTpEnabled=true };
        Assert.Equal(supported,EntranceTravel.UseSmartDiveTp(settings));
        Assert.Null(EntranceTravel.SelectionError(settings,false));
        Assert.Equal(!supported,EntranceTravel.QuickTravelFallbackRequested(settings));
        settings.EntranceTravelMode=DeepDungeonTravelMode.SmartDiveTp;
        Assert.Null(EntranceTravel.SelectionError(settings,false));
        for(uint i=1;i<=4;i++)
        {
            Assert.True(EntranceRoute.TryGet(i,out var route));
            var state=new EntranceRouteState();
            Assert.Equal(EntranceStep.Crystal,
                state.Next(0,route,42,true,false,false,false,false,default,null,false,false));
            state.Next(1000,route,route.Zone,true,false,false,false,false,default,null,false,false);
            Assert.Equal(EntranceStep.Navigate,
                state.Next(2500,route,route.Zone,true,false,false,false,false,default,null,false,false));
        }
    }

    [Fact]
    public void Supporter_marks_remain_legible_on_all_three_theme_backgrounds()
    {
        static double Channel(float x) => x <= .04045f ? x/12.92 : Math.Pow((x+.055)/1.055,2.4);
        static double L(Vector4 v)=>.2126*Channel(v.X)+.7152*Channel(v.Y)+.0722*Channel(v.Z);
        foreach (var (paper,block,rgb) in new[]{(false,false,0x292f47),(true,false,0xe9dfc6),(false,true,0xc3c5bf)})
        {
            var bg=L(GuideTheme.Rgb(rgb));
            foreach(var tier in Enum.GetValues<SupporterTier>())
            {
                var fg=L(SupporterList.Ink(tier,paper,block));
                Assert.True((Math.Max(bg,fg)+.05)/(Math.Min(bg,fg)+.05)>=3);
            }
        }
    }
}
