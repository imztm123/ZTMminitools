using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Encounter;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Runtime;
using MasterPlayer.MechanicRuntime;
using Xunit;
using GameAction = FFXIVClientStructs.FFXIV.Client.Game.ActionType;

namespace FsdInteractionChecks;

public sealed class ExitAndOutputRegressionTests
{
    private static readonly DateTime Start = DateTime.UnixEpoch;
    private const uint Enemy=1073751657, Self=268880186;
    private static readonly DeepDungeonStateSnapshot State=new(true,true,true,3,23,DeepDungeonFloorKind.Mob,false,1);

    [Theory]
    [InlineData("コンテンツから退出します。\nよろしいですか？","コンテンツから退出します。\r\nよろしいですか?","SCORE RESULT","退出")]
    [InlineData("Abandon duty?", " Abandon\u00A0duty?\u200B", "Results","Exit")]
    [InlineData("Quitter l'instance\u00A0?", "Quitter l’instance ?", "Résultat de l'incursion","Quitter")]
    [InlineData("Den Inhalt abbrechen?", "Den Inhalt\nabbrechen?", "Ergebnis","Verlassen")]
    [InlineData("退出副本吗？","退出副本吗?","结算","退出")]
    [InlineData("退出副本嗎？","退出副本嗎?","結算","退出")]
    public void Require_whole_localized_question_and_paired_result_labels(string expected,string actual,string title,string button)
    {
        var words=new ExitWindowText();
        words.Add(expected,title,button);
        words.Add("Other?","Different title","Other button");
        Assert.Equal(ExitUiKind.DutyConfirmation,words.Prompt(actual));
        Assert.Equal(ExitUiKind.Unknown,words.Prompt("Extra\n"+actual));
        Assert.Equal(ExitUiKind.Unknown,words.Prompt(actual+" penalty"));
        Assert.Equal(ExitUiKind.Unknown,words.Prompt(""));
        Assert.True(words.UniqueResult(title,button,1,1));
        Assert.False(words.UniqueResult(title,"Other button",1,1));
        Assert.False(words.UniqueResult(title,button,2,1));
        Assert.False(words.UniqueResult(title,button,1,2));
        Assert.False(words.UniqueResult("",button,1,1));
        words.AddRest(expected);
        Assert.Equal(ExitUiKind.Unknown,words.Prompt(actual));
    }

    [Fact]
    public void Orthos_30_unknown_UI_is_not_consent_and_cannot_block_for_nineteen_minutes()
    {
        var guard=new CompletedDutyExitGuard();
        var facts=new ExitFacts(false,true,false,false,false,ExitUiKind.Unknown);
        Assert.False(guard.Expired(0));
        guard.Attempted(ExitAction.RequestDutyExit,1500);
        int probes=0;
        for(int t=1600;t<30000;t+=100)
        {
            var current=facts with {Ui=t%300==0 ? ExitUiKind.Incomplete : ExitUiKind.Unknown};
            Assert.False(guard.Expired(t));
            Assert.Equal(ExitAction.Wait,ExitUiPolicy.Decide(current,false));
            if(guard.ShouldRefresh(t,current.Ui)) probes++;
        }
        Assert.Equal(2,probes);
        Assert.True(guard.Expired(30000));
        Assert.Equal(1,guard.Count(ExitAction.RequestDutyExit));
        Assert.Equal(0,guard.Count(ExitAction.ConfirmDutyExit));
        Assert.Equal(0,guard.Count(ExitAction.LeaveResult));
    }

    [Fact]
    public void Transition_is_not_exit_wait_and_recognized_result_still_works()
    {
        var guard=new CompletedDutyExitGuard();
        Assert.False(guard.Expired(10));
        guard.Pause(1010);
        guard.Pause(6000);
        Assert.False(guard.Expired(60010));
        var result=new ExitFacts(false,true,false,false,false,ExitUiKind.Result);
        Assert.Equal(ExitAction.LeaveResult,ExitUiPolicy.Decide(result,false));
        Assert.False(guard.Expired(89009));
        Assert.True(guard.Expired(89010));
        Assert.Equal(ExitAction.Complete,ExitUiPolicy.Decide(result with {InDuty=false},false));
    }

    private static void Call(CombatActionEvidence e, double t, uint act, ulong actual, bool ok=true, ushort? seq=1, bool ground=false) =>
        e.Observe(new CombatActionEvidence.ActionCall(Start.AddSeconds(t),ground,GameAction.Action,act,actual,Enemy,null,false,ok,seq,null,null));

    private static void Effect(CombatActionEvidence e, double t,uint sequence,uint act=16506,uint target=Self,ulong? splash=null) =>
        e.Observe(new CombatActionEvidence.EffectReceipt(Start.AddSeconds(t),Self,1,act,target,sequence,sequence,
            [new MechanicActionEffectTarget(splash??target,new ulong[8])]));

    [Theory]
    [InlineData(10559,10560,10562,2.016,4.017)]
    [InlineData(10681,10683,10685,1.951,3.969)]
    public void Orthos_23_two_recorded_ice_windows_are_self_effects_not_rejected_pulls(
        uint first,uint second,uint third,double t2,double t3)
    {
        using var e=new CombatActionEvidence(null);
        foreach(var (seq,t) in new[] {(first,0d),(second,t2),(third,t3)})
        {
            Call(e,t,16506,Self,seq:(ushort)seq,ground:true);
            Call(e,t,16506,Self,seq:(ushort)seq);
            Call(e,t+1,16506,Self,seq:null);
            Effect(e,t,seq);
        }
        Call(e,5.7,16506,Self,false);
        Assert.False(e.HasRejectedTargetedActionSince(Enemy,Start));
        Assert.False(e.HasUnansweredTargetedActionsSince(Enemy,Start));
        Assert.False(e.HasUnansweredTargetedActionsSince(Enemy,Start,requireSent:true));
        var sample=e.ReadOutput(Enemy,Self,Start);
        Assert.True(sample.SelfLoop);
        Assert.Equal(3,sample.Repeats);
        Assert.Equal(16506u,sample.SelfAction);
    }

    [Fact]
    public void Direct_attempts_splash_hits_duplicate_events_and_normal_self_buffs_are_distinct()
    {
        using var e=new CombatActionEvidence(null);
        Effect(e,0,101);
        Effect(e,2,102);
        Effect(e,4,102);
        Assert.False(e.ReadOutput(Enemy,Self,Start).SelfLoop);
        Effect(e,4,103);
        Assert.True(e.ReadOutput(Enemy,Self,Start).SelfLoop);
        Call(e,5,153,Enemy,false,seq:null);
        Assert.True(e.HasRejectedTargetedActionSince(Enemy,Start));
        Assert.False(e.ReadOutput(Enemy,Self,Start).SelfLoop);
        Call(e,6,153,Enemy,seq:17);
        Assert.True(e.HasUnansweredTargetedActionsSince(Enemy,Start));
        Assert.False(e.HasUnansweredTargetedActionsSince(Enemy,Start,requireSent:true));
        Effect(e,7,104,153,Self,Enemy);
        Assert.False(e.HasRejectedTargetedActionSince(Enemy,Start));
        Assert.False(e.HasUnansweredTargetedActionsSince(Enemy,Start));
        Assert.True(e.ReadOutput(Enemy,Self,Start).Hit);
    }

    private static OutputSample Loop => new(true,false,false,false,16506,3,4);
    private static List<OutputRepair> Replay(Func<int,bool> active,Func<int,uint> hp,Func<int,OutputSample> sample,int seconds)
    {
        var watch=new CombatOutputWatch();
        var repairs=new List<OutputRepair>();
        for(int i=0;i<=seconds*10;i++)
        {
            var now=Start.AddMilliseconds(i*100);
            if(!watch.SampleDue(Enemy,hp(i),active(i),now)) continue;
            var action=watch.Decide(sample(i),now);
            if(action!=OutputRepair.None) repairs.Add(action);
        }
        return repairs;
    }

    [Fact]
    public void Orthos_23_recovers_in_combat_without_endless_restarts_or_rejecting_the_target()
    {
        var result=Replay(_=>true,_=>53944,_=>Loop,165);
        Assert.Equal(new[]{ OutputRepair.Reassert,OutputRepair.Restart,OutputRepair.Reposition,OutputRepair.Alert },result);
        Assert.Empty(Replay(_=>true,i=>53944u-(uint)i/45,_=>Loop,165));
        Assert.Empty(Replay(_=>false,_=>53944,_=>Loop,165));
        Assert.Empty(Replay(i=>i<50 || i>1600,_=>53944,_=>Loop,165));
        Assert.Empty(Replay(_=>true,_=>53944,_=>default,165));
        Assert.Empty(Replay(_=>true,_=>53944,_=>Loop with {Hit=true},165));
        Assert.Empty(Replay(_=>true,_=>53944,_=>Loop with {Other=true},165));
        Assert.Empty(Replay(_=>true,_=>53944,_=>Loop with {Repeats=2},165));
        Assert.Equal(new[]{OutputRepair.Reposition,OutputRepair.Alert},
            Replay(_=>true,_=>53944,_=>Loop with {Attempted=true},165));
        Assert.DoesNotContain(OutputRepair.Restart,Replay(_=>true,_=>53944,_=>new(true,false,false,false,0,0,0),165));
    }

    [Theory]
    [InlineData(FsdRotationProvider.AEAssist4,true)]
    [InlineData(FsdRotationProvider.PromeRotation,true)]
    [InlineData(FsdRotationProvider.WrathCombo,false)]
    [InlineData(FsdRotationProvider.RotationSolverReborn,false)]
    public void Only_confirmed_stall_can_restart_supported_provider(FsdRotationProvider provider,bool restart)
    {
        var sent=new List<bool>();
        var rotation=new FsdRotationController(_=>FsdRotationState.Unknown,(_,on,_)=>{sent.Add(on);return true;});
        var settings=new FsdRotationSettings {Provider=provider};
        Assert.False(rotation.RecoverStalled(State,provider,true,false));
        rotation.Update(true,FarmingMode.DeepProgression,State,true,settings);
        sent.Clear();
        Assert.False(rotation.RecoverStalled(State,provider,true,true));
        Assert.False(rotation.RecoverStalled(State with {IsTransitioning=true},provider,true,false));
        Assert.False(rotation.RecoverStalled(State with {FloorKind=DeepDungeonFloorKind.Boss},provider,true,false));
        Assert.True(rotation.RecoverStalled(State,provider,false,false));
        Assert.True(rotation.RecoverStalled(State,provider,true,false));
        Assert.Equal(restart ? new[]{true,false,true} : new[]{true,true},sent);
        rotation.Update(true,FarmingMode.DeepProgression,State,true,settings,suppressOutput:true);
        Assert.False(rotation.RecoverStalled(State,provider,true,false));
    }

    [Fact]
    public void One_attack_seen_by_both_hooks_is_not_two_unanswered_casts()
    {
        using var e=new CombatActionEvidence(null);
        Call(e,1,153,Enemy,seq:22,ground:true);
        Call(e,1,153,Enemy,seq:22);
        Assert.False(e.HasUnansweredTargetedActionsSince(Enemy,Start));
        Call(e,3,153,Enemy,seq:23);
        Assert.True(e.HasUnansweredTargetedActionsSince(Enemy,Start));
    }

    [Fact]
    public void Changing_targets_or_a_gap_in_observation_starts_a_new_window()
    {
        var watch=new CombatOutputWatch();
        for (int i=0;i<90;i++)
            Assert.False(watch.SampleDue(i<55?Enemy:Enemy+1,53944,true,Start.AddMilliseconds(i*100)));
        Assert.False(watch.SampleDue(Enemy+1,53944,true,Start.AddSeconds(65)));
        Assert.True(watch.Seconds==0);
        var e=new CombatActionEvidence(null);
        for(uint i=1;i<=75;i++)Effect(e,i,i);
        Assert.False(e.ReadOutput(Enemy,Self,Start).Complete);
        Assert.False(e.ReadOutput(Enemy,Self,Start).SelfLoop);
        Assert.False(e.LiveCaptureAvailable);
    }

    [Fact]
    public void A_stall_must_not_repeat_an_unknown_custom_command()
    {
        var sends=0;
        var rotation=new FsdRotationController(_=>FsdRotationState.Unknown,(_,on,_)=>{sends++;return true;});
        var settings=new FsdRotationSettings {Provider=FsdRotationProvider.Custom,CustomEnableCommand="/example on",CustomDisableCommand="/example off"};
        rotation.Update(true,FarmingMode.DeepProgression,State,true,settings);
        Assert.Equal(1,sends);
        Assert.False(rotation.RecoverStalled(State,FsdRotationProvider.Custom,true,false));
        Assert.False(rotation.RecoverStalled(State,FsdRotationProvider.AEAssist4,true,false));
        Assert.Equal(1,sends);
    }

    [Fact]
    public void A_failed_optional_reassert_does_not_stop_the_run_but_lost_restart_is_reported()
    {
        bool start=true;
        var rotation=new FsdRotationController(_=>FsdRotationState.Unknown,(_,on,_)=>!on || start);
        var settings=new FsdRotationSettings {Provider=FsdRotationProvider.AEAssist4};
        rotation.Update(true,FarmingMode.DeepProgression,State,true,settings);
        start=false;
        Assert.False(rotation.RecoverStalled(State,settings.Provider,false,false));
        Assert.Null(rotation.FailedProvider);
        Assert.False(rotation.RecoverStalled(State,settings.Provider,true,false));
        Assert.Equal(settings.Provider,rotation.FailedProvider);
    }
}
