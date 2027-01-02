#nullable enable
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using System;
using System.Text.Json;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class HoardOptionTests
{
    private static FarmingPlan Hunt(uint area=3,bool team=false,bool member=false) =>
        new(FarmingMode.Hoard,SaveUse.Create,21,1,true,true,true,true,true)
        { DungeonId=area,FixedParty=new(team,member?FixedPartyRole.Member:FixedPartyRole.Leader) };

    [Theory]
    [InlineData(1u,200,2007544u,16168u)]
    [InlineData(1u,200,2007545u,16169u)]
    [InlineData(2u,100,2009505u,23177u)]
    [InlineData(3u,100,2013285u,38942u)]
    [InlineData(4u,100,2014754u,46187u)]
    public void Confirmed_terminal_target_can_recover_a_stale_total_but_not_old_inventory(uint area,int floor,uint objectId,uint item)
    {
        Assert.True(AltarBagEvidence.ValidTarget(area,floor,objectId,item));
        Assert.False(AltarBagEvidence.ValidTarget(area,floor-1,objectId,item));
        Assert.False(AltarBagEvidence.ValidTarget(area,floor,objectId+1,item));
        Assert.False(AltarBagEvidence.ValidTarget(area,floor,objectId,item+1));
        Assert.False(AltarBagEvidence.ValidTarget(area%4+1,floor,objectId,item));
        var bags=new AltarBagEvidence();
        var at=DateTime.UnixEpoch;
        bags.SampleBefore(item,123,3,3,at);
        bags.SampleBefore(item,123,3,3,at.AddSeconds(1));
        bool Check(int slots,double s,bool proof=true,bool failure=false,ulong actor=123) =>
            bags.Corroborated(item,actor,3,3,slots,at.AddSeconds(s),proof,failure);
        Assert.False(Check(3,2));
        Assert.False(Check(4,3,false));
        Assert.False(Check(4,4,true,true));
        Assert.False(Check(4,4.5,actor:124));
        Assert.False(Check(4,5));
        Assert.False(Check(4,5.2));
        Assert.True(Check(4,5.3));
        bags.SampleBefore(item,124,4,4,at.AddSeconds(6));
        Assert.False(Check(4,7));
        Assert.False(Check(4,8));
    }

    [Fact]
    public void Palace_needs_a_spent_object_or_new_completion_for_the_alternate_reading()
    {
        Assert.False(AltarBagEvidence.WitnessedPotd(false,4,4,false));
        Assert.True(AltarBagEvidence.WitnessedPotd(true,4,4,false));
        Assert.True(AltarBagEvidence.WitnessedPotd(false,4,5,false));
        Assert.False(AltarBagEvidence.WitnessedPotd(true,4,5,true));
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(2u)]
    [InlineData(3u)]
    [InlineData(4u)]
    public void Full_search_and_intuition_only_share_item_checks_but_not_blind_probing(uint dungeon)
    {
        var hunt=Hunt(dungeon);
        var options=new RunOptions {BandedEnabled=true,OpenGold=true,OpenSilver=false,OpenBronze=false};
        var policy=FloorWorkPolicyBuilder.Build(hunt,options,true);
        var fk=new FloorKnowledge(1,dungeon,21,0,0);
        Assert.True(policy.WithIntuition(hunt,false,fk).SearchHoard);
        var empty=policy.WithIntuition(hunt,true,fk);
        Assert.False(empty.SearchHoard);
        Assert.True(empty.HarvestChests && empty.OpenGold);
        Assert.False(empty.OpenBronze || empty.OpenSilver);
        Assert.True(empty.IncludeBanded(false,false,false));
        Assert.False(empty.IncludeBanded(true,false,true));
        Assert.False(policy.WithIntuition(hunt,true,null).SearchHoard);
        fk.ObserveIntuitionUse(false,true);
        Assert.True(policy.WithIntuition(hunt,true,fk).SearchHoard);
        fk.ObserveIntuitionUse(false,false);
        Assert.False(policy.WithIntuition(hunt,true,fk).SearchHoard);
        fk.ObserveNativeIntuition(true);
        Assert.True(policy.WithIntuition(hunt,true,fk).SearchHoard);
        fk.ObserveNativeIntuition(false);
        fk.ObserveIntuitionResult(true);
        Assert.True(policy.WithIntuition(hunt,true,fk).SearchHoard);
        Assert.False(policy.WithIntuition(hunt,true,new(2,dungeon,22,1,0)).SearchHoard);

        var final=HoardBand.For(dungeon)[^1];
        var target=hunt with {Target=new TargetHoard(final.Item,1,0)};
        var rush=target.ForSet(1,new(false,true,false,false));
        Assert.Equal(FarmingMode.SpeedLeveling,rush.Mode);
        var original=FloorWorkPolicyBuilder.Build(rush,new(){BandedEnabled=false,OpenGold=true});
        Assert.Equal(original,original.WithIntuition(rush,true,fk));
        Assert.False(original.SearchHoard);
        Assert.Equal(hunt.Mode,target.ForSet(final.First,default).Mode);
    }

    [Fact]
    public void Master_off_can_opt_into_pickup_without_forcing_old_profiles_to_spend()
    {
        Assert.False(JsonSerializer.Deserialize<FsdSettings>("{}")!.SearchHoardWithIntuitionOnly);
        Assert.True(JsonSerializer.Deserialize<FsdSettings>("{\"SearchHoardWithIntuitionOnly\":true}")!.SearchHoardWithIntuitionOnly);
        var sample=new HoardIntuitionImmediateSnapshot
        {
            Mode=FarmingMode.Hoard, IsInDuty=true, HoardOpportunity=FloorsetHoardOpportunity.Possible,
            CanAttemptPomanderUse=true, IntuitionUsable=true, ImmediateIntuitionEnabled=true,
            HasChatWatchers=true,HasFloor=true,EvidenceState=HoardEvidenceState.Disabled
        };
        Assert.False(HoardIntuitionImmediatePolicy.Decide(sample).ShouldUse);
        var on=sample with { BandedEnabled=FarmingSettings.WantsHoard(sample.Mode,false,true) };
        Assert.True(HoardIntuitionImmediatePolicy.Decide(on).ShouldUse);
        Assert.False(HoardIntuitionImmediatePolicy.Decide(on with {ImmediateIntuitionEnabled=false}).ShouldUse);
        Assert.False(HoardIntuitionImmediatePolicy.Decide(on with {HoardAcquired=true}).ShouldUse);
        Assert.False(HoardIntuitionImmediatePolicy.Decide(on with {ChatSaysNoHoard=true}).ShouldUse);
        Assert.False(HoardIntuitionImmediatePolicy.Decide(on with {NativeIntuitionActive=true}).ShouldUse);
        Assert.False(HoardIntuitionImmediatePolicy.Decide(on with {IntuitionUsable=false}).ShouldUse);
        Assert.False(HoardIntuitionImmediatePolicy.Decide(on with {IsBossFloor=true}).ShouldUse);
        foreach(var mode in Enum.GetValues<FarmingMode>())
        {
            Assert.False(FarmingSettings.WantsHoard(mode,false,false));
            Assert.Equal(mode==FarmingMode.Hoard,FarmingSettings.WantsHoard(mode,false,true));
            Assert.True(FarmingSettings.WantsHoard(mode,true,false));
        }
    }

    [Fact]
    public void Party_member_and_leader_keep_their_distinct_responsibilities()
    {
        var leader=Hunt(3,true);
        var member=Hunt(3,true,true);
        var opt=new RunOptions{BandedEnabled=true};
        var m=FloorWorkPolicyBuilder.Build(member,opt);
        var l=FloorWorkPolicyBuilder.Build(leader,opt);
        Assert.Equal(m,m.WithIntuition(member,true,null));
        Assert.False(m.SearchHoard);
        Assert.True(l.TreasureLeader);
        Assert.False(l.WithIntuition(leader,true,null).SearchHoard);
        Assert.True(FloorExplorationController.UseImmediateIntuition(leader,false));
        Assert.False(FloorExplorationController.UseImmediateIntuition(member,true));
    }

    [Fact]
    public void Solo_high_tiers_warn_without_changing_the_route_or_showing_party_warnings()
    {
        for(uint d=1;d<=4;d++)
        foreach(var tier in HoardBand.For(d))
        {
            bool high=tier.First>=(d==1?101:31);
            Assert.Equal(high,FsdEngine.WarnSoloHoard(d,tier.First,false));
            Assert.False(FsdEngine.WarnSoloHoard(d,tier.First,true));
        }
        var gold=HoardBand.Find(3,38946)!;
        Assert.Equal(21,gold.FirstEntry);
        Assert.True(FsdEngine.WarnSoloHoard(3,gold.First,false));
    }

    [Theory]
    [InlineData(12322u)]
    [InlineData(12323u)]
    [InlineData(12324u)]
    public void Orthos_dread_beasts_are_never_default_openers_or_quota_fallbacks(uint id)
    {
        foreach(var mode in Enum.GetValues<FarmingMode>())
            Assert.False(MobPullPolicy.CanInitiate(mode,3,22,id));
        Assert.False(MobPullPolicy.QuotaEligible(3,id));
        Assert.True(MobPullPolicy.QuotaEligible(2,id));
        Assert.True(MobPullPolicy.QuotaEligible(3,12132));
        Assert.False(MobPullPolicy.CanInitiate(FarmingMode.SpeedLeveling,3,22,0,"亚灵智慧之灵"));
    }

    [Theory]
    [InlineData(12216u,89,"正统冥鬼之眼")]
    [InlineData(12232u,94,"正统浮游炮主板")]
    [InlineData(12235u,98,"正统杜尔迦")]
    public void Lethal_ranged_targets_are_not_ordinary_quota_fallbacks(uint id,int floor,string name)
    {
        foreach (var mode in Enum.GetValues<FarmingMode>())
        {
            Assert.False(MobPullPolicy.CanInitiate(mode,3,floor,id,"translated name"));
            Assert.False(MobPullPolicy.CanInitiate(mode,3,floor,0,name));
        }
        Assert.Equal(AggroThreat.Lethal,PriorityAggroTargeting.PullRisk(3,floor,id));
        Assert.Equal(AggroThreat.Lethal,PriorityAggroTargeting.PullRisk(3,floor,0,name));
        Assert.True(MobPullPolicy.QuotaEligible(3,id));
        Assert.False(MobPullPolicy.QuotaEligible(3,12323));
        Assert.True(MobPullPolicy.QuotaEligible(2,id));
        Assert.True(MobPullPolicy.QuotaEligible(3,12225));
        var rules=new StrategyBook();
        Assert.True(rules.Excluded(name,id,true));
        rules.Allow=id.ToString();
        Assert.False(rules.Excluded(name,id,true));
        rules.Avoid=name;
        Assert.True(rules.Excluded(name,id,true));
    }

}
