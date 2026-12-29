using System.Collections.Generic;
using System.Numerics;
using System.Text.Json;
using System.Reflection;
using DeepDungeon.Fsd.Dalamud.GameState;
using MasterPlayer.MechanicRuntime;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Combat;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

[Collection("Language")]
public class StabilityAndNoticeTests
{
    [Theory]
    [InlineData(16.22f,14,3,true)]
    [InlineData(16.999f,13.9997f,3,true)]
    [InlineData(17.01f,14,3,false)]
    [InlineData(4,0.5f,3,false)]
    [InlineData(39,14,25,true)]
    [InlineData(39.1f,14,25,false)]
    public void PreparationUsesHitbox(float center,float radius,float range,bool expected)
    {
        var r = CombatReach.Measure(Vector3.Zero,new(center,0,0),radius,range);
        Assert.Equal(center-radius,r.Adjusted,3);
        Assert.Equal(expected,r.CanPrepare(false,false,false,false,false,true));
        Assert.False(r.CanPrepare(true,false,false,false,false,true));
        Assert.False(r.CanPrepare(false,true,false,false,false,true));
        Assert.False(r.CanPrepare(false,false,true,false,false,true));
        Assert.False(r.CanPrepare(false,false,false,true,false,true));
        Assert.False(r.CanPrepare(false,false,false,false,true,true));
        Assert.False(r.CanPrepare(false,false,false,false,false,false));
    }

    [Fact]
    public void BossRetriesOnlyWhileSelectedAndOff()
    {
        var w = new BossStartWatch();
        var events = new List<FsdRotationControlEvent>();
        var controller = new FsdRotationController(_ => FsdRotationState.Off, (_,_,_) => true, events.Add);
        var s = new FsdRotationSettings { Provider = FsdRotationProvider.RotationSolverReborn };
        var stage = new DeepDungeonStateSnapshot(true,true,true,4,30,DeepDungeonFloorKind.Boss,false,1);
        controller.Update(true,FarmingMode.SpeedLeveling,stage,false,s);
        var r = CombatReach.Measure(Vector3.Zero,new(16.22f,0,0),14,3);
        using var ctx = new RunContext(DispatchProxy.Create<IEncounterSource, PriorityAggroTests.Fake>(),
            new FsdSettings(), new DutyState(), new DetailedMapRunSnapshot(DetailedMapRuntimePolicy.PalantirOnly, null, null));
        if (r.CanPrepare(false,false,false,false,false,true)) ctx.PrepareCombat(17929);
        ctx.PrepareCombat(17929);
        long sequence = ctx.CombatPreparationSequence;
        Assert.Equal(1,sequence);
        controller.Update(true,FarmingMode.SpeedLeveling,stage,false,s,false,sequence);
        Assert.Equal("combat-preparation",events[^1].Reason);
        Assert.True(w.SampleDue(17929,0));
        Assert.False(w.Retry(0,FsdRotationState.Off));
        Assert.False(w.SampleDue(17929,100));
        Assert.True(w.SampleDue(17929,1600));
        if (w.Retry(1600,FsdRotationState.Off)) ctx.PrepareCombat(17929,retry:true);
        sequence=ctx.CombatPreparationSequence;
        Assert.Equal(2,sequence);
        controller.Update(true,FarmingMode.SpeedLeveling,stage,false,s,false,sequence);
        Assert.Equal(3,events.Count);
        Assert.True(events[^1].Enabled);
        Assert.Equal("combat-preparation",events[^1].Reason);
        Assert.False(w.Retry(1800,FsdRotationState.Off));
        Assert.False(w.Retry(4000,FsdRotationState.On));
        Assert.False(w.Retry(4100,FsdRotationState.Off));
        Assert.True(w.SampleDue(55,6000));
        Assert.False(w.Retry(6000,FsdRotationState.Off));
        w.Reset();
        Assert.False(w.Retry(9000,FsdRotationState.Off));
        controller.Update(true,FarmingMode.SpeedLeveling,stage,false,s,true,++sequence);
        Assert.False(events[^1].Enabled);
    }

    [Theory]
    [InlineData(30,23,10,14)]
    [InlineData(83,81,70,9)]
    public void HoHReceiptIsSingleUse(int weapon,int armor,int reserve,int count)
    {
        var v=GripVendor.For(2).Value;
        var batch=new GripBatch(new(weapon,armor),reserve,count,v.AetherpoolCost);
        batch.RecordMenuSelection();
        Assert.False(GripRecovery.Authorize(batch,reserve,count,false,true));
        Assert.False(GripRecovery.Authorize(batch,reserve,count,true,false));
        Assert.False(batch.Pending);
        Assert.True(GripRecovery.Authorize(batch,reserve,count,true,true));
        Assert.False(GripRecovery.Authorize(batch,reserve,count,true,true));
        Assert.Equal(GripReceipt.Received,batch.ObserveCount(count+1));
        Assert.Equal(1,batch.Received);
        Assert.Equal(0,batch.Remaining(reserve));
        Assert.Equal(GripReceipt.Unexpected,batch.ObserveCount(count+2));
    }

    [Fact]
    public void HoHDialogNeverAcceptsOtherTransactions()
    {
        var v=GripVendor.For(2).Value;
        const string cn="确定要制作「天之聚魔柄」吗？\n※天之御柱的「聚魔装备（武器・盾）」和「聚魔装备（防具）」的强化等级会减少10。";
        const string en="Forge an empyrean aetherpool grip?\n※The strength of your empyrean aetherpool arm and armor will be reduced by 10.";
        Assert.True(v.MatchesPrompt(cn));
        Assert.True(v.MatchesPrompt(cn.Replace("・","•").Replace("天之御柱","深层迷宫")));
        Assert.True(v.MatchesPrompt(en,true));
        Assert.False(v.MatchesPrompt(en));
        Assert.False(v.MatchesPrompt(cn,true));
        foreach (string wrong in new[]{"30","100","-10","1.0","10.5","10及20"})
        {
            Assert.False(v.MatchesPrompt(cn.Replace("10",wrong)));
            Assert.False(v.MatchesPrompt(en.Replace("10",wrong),true));
        }
        Assert.False(v.MatchesPrompt(cn.Replace("天之聚魔柄","聚魔柄")));
        Assert.False(v.MatchesPrompt(cn.Replace("和「聚魔装备（防具）」","")));
        Assert.False(v.MatchesPrompt("确定删除存档？"+cn));
        Assert.False(v.MatchesPrompt(cn.Replace("天之御柱","正统优雷卡")));
        Assert.False(v.MatchesPrompt(en.Replace("empyrean","illumed"),true));
        Assert.False(v.MatchesPrompt(en.Replace(" and armor",""),true));
        Assert.False(v.MatchesPrompt(en+" Delete save?",true));
    }

    [Fact]
    public void CostsFollowClientTablesAndBudgetIsNotHardcoded()
    {
        for(uint d=1;d<=4;d++)
        {
            var v=GripVendor.For(d).Value;
            Assert.Equal(10,v.AetherpoolCost);
            Assert.True(v.MatchesPrompt(v.ExpectedPrompt(false)));
            Assert.False(v.MatchesPrompt(v.ExpectedPrompt(false).Replace("10","30")));
        }
        var alt=GripVendor.For(1).Value with { AetherpoolCost=30 };
        Assert.True(alt.MatchesPrompt(alt.ExpectedPrompt(true),true));
        Assert.False(alt.MatchesPrompt(alt.ExpectedPrompt(false).Replace("30","10")));
        var batch=new GripBatch(new(99,90),30,0,alt.AetherpoolCost);
        Assert.Equal(2,batch.Remaining(30));
        Assert.True(batch.BeginConfirmation(30,0));
        batch.ObserveCount(1);
        Assert.Equal(new GripLevels(69,60),batch.Levels);
        Assert.Equal(1,batch.Remaining(30));
        Assert.Equal(0,batch.Remaining(31));
    }

    [Fact]
    public void NpcIdentityAndBoundedRecovery()
    {
        const uint id=1025848;
        Assert.True(NpcInteractionGuard.BetterCandidate(id,id,true,true,4,6));
        Assert.False(NpcInteractionGuard.BetterCandidate(id,id,false,true,2,4));
        Assert.False(NpcInteractionGuard.BetterCandidate(id,id,true,false,2,4));
        Assert.False(NpcInteractionGuard.BetterCandidate(id,id+1,true,true,2,4));
        Assert.False(NpcInteractionGuard.BetterCandidate(id,id,true,true,5,4));
        Assert.True(NpcInteractionGuard.NeedsRetarget(null,42));
        Assert.True(NpcInteractionGuard.NeedsRetarget(41,42));
        Assert.False(NpcInteractionGuard.NeedsRetarget(42,42));
        Assert.True(GripRecovery.InRange(id,id,5.4f));
        Assert.False(GripRecovery.InRange(id,id+1,4));
        Assert.False(GripRecovery.InRange(id,null,null));
        Assert.False(GripRecovery.InRange(id,id,5.51f));
        Assert.Equal(GripRecovery.Step.Wait,GripRecovery.LostTarget(1200,true,true,0));
        Assert.Equal(GripRecovery.Step.Reapproach,GripRecovery.LostTarget(1800,false,true,1));
        Assert.Equal(GripRecovery.Step.Skip,GripRecovery.LostTarget(1800,false,true,2));
        Assert.Equal(GripRecovery.Step.Skip,GripRecovery.LostTarget(1800,false,false,0));
        Assert.Equal(GripRecovery.Step.Skip,GripRecovery.LostTarget(1800,true,true,0));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DamageDeathAndRaisingShareSnapshot(bool english)
    {
        var old=DdhLanguage.Current;
        try
        {
            DdhLanguage.English=english;
            var tracker=new DeathEvidence();
            tracker.Observe(1,100,false,5);
            tracker.Hit(1,true,10,20,30,10);
            tracker.Hit(1,true,11,21,DeathEvidence.Damage((80UL<<48)|3UL),20);
            tracker.Hit(1,true,12,22,999,16);
            var hit=tracker.Observe(1,0,true,100);
            string mob=english?"Chimera":"奇美拉",skill=english?"Cold Thunder":"寒雷";
            var cause=DeathEvidence.Resolve(hit, i=>i==11?mob:null,i=>i==21?skill:null);
            Assert.NotNull(cause);
            var run=new RemoteRun(0);
            var config=new RemoteNotificationSettings { Enabled=true,Death=true,RaiseTriggered=true };
            run.Death(config,1,cause);
            run.Death(config,1);
            Assert.Equal(RemoteEvent.Death,run.Tick(config,0,default));
            tracker.Hit(1,true,13,99,1000,101);
            Assert.Null(tracker.Observe(1,0,true,102));
            foreach(var kind in new[]{RemoteEvent.Death,RemoteEvent.Raised})
            {
                string body=RemoteMessage.Create(kind,null,default,3,cause:run.LastDeath).Text;
                Assert.Contains(english?$"killed by {mob} with {skill}":$"被{mob}的「{skill}」击杀",body);
            }
            run.Death(config,2);
            Assert.Null(run.LastDeath);
            Assert.Contains(english?"source not captured":"未捕获到击杀来源",RemoteMessage.Create(RemoteEvent.Raised,null,default,3,cause:run.LastDeath).Text);
            Assert.Contains(english?"free, open-source":"开源免费",LocalNoticeClock.Message);
            Assert.Contains("1141438784",LocalNoticeClock.Message);
            Assert.Contains("https://discord.gg/9p9yw6bqPb",LocalNoticeClock.Message);
        }
        finally { DdhLanguage.Select(new FsdSettings(),old); }
    }

    [Fact]
    public void NonlethalOldOrFriendlyEffectsNeverNameAKiller()
    {
        Assert.Equal(0,DeathEvidence.Damage((400UL<<48)|4));
        Assert.Equal(0,DeathEvidence.Damage((400UL<<48)|15));
        Assert.Equal(0,DeathEvidence.Damage((400UL<<48)|(128UL<<40)|3));
        Assert.Equal(65537,DeathEvidence.Damage((1UL<<48)|(64UL<<40)|(1UL<<32)|5));
        foreach(var (hostile,player,amount,when) in new[]{(false,1,999,9),(true,2,400,15),(true,1,50,20),(true,1,400,2500)})
        {
            var t=new DeathEvidence();
            t.Observe(1,100,false,1);
            t.Hit((uint)player,hostile,1,2,amount,5);
            Assert.Null(t.Observe(1,0,true,when));
        }
        var healed=new DeathEvidence();
        healed.Observe(1,100,false,1);
        healed.Hit(1,true,1,2,70,5);
        healed.Observe(1,30,false,10);
        healed.Observe(1,100,false,30);
        Assert.Null(healed.Observe(1,0,true,50));
    }

    [Fact]
    public void LocalNoticeFollowsPluginClockAndNotDutySessions()
    {
        const long period=7200000;
        var n=new LocalNoticeClock();
        Assert.True(n.Due(true,0));
        Assert.True(n.Take(0,false));
        Assert.False(n.Due(true,1));
        Assert.False(n.Take(period-1,false));
        Assert.True(n.Due(true,period));
        Assert.False(n.Take(period,true));
        Assert.False(n.Take(period*3,true));
        Assert.True(n.Take(period*3+123,false));
        Assert.False(n.Take(period*3+124,false));
        Assert.False(n.Take(period*4,false));
        Assert.True(n.Take(period*4+123,false));
        Assert.False(n.Take(period*5+123,true));
        Assert.False(n.Due(false,period*6));
        Assert.False(n.Take(period*6,false));
        Assert.False(n.Due(true,period*7));
        Assert.False(n.Due(true,period*8-1));
        Assert.True(n.Take(period*8,false));
        Assert.True(JsonSerializer.Deserialize<FsdNotificationSettings>("{}")!.LocalCommunityNotice);
        var s = new FsdNotificationSettings { LocalCommunityNotice=false };
        Assert.False(JsonSerializer.Deserialize<FsdNotificationSettings>(JsonSerializer.Serialize(s))!.LocalCommunityNotice);
    }
}
