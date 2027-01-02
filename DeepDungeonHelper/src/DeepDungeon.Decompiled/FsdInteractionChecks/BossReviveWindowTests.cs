#nullable enable
using System.Collections.Generic;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class BossReviveWindowTests
{
    // TW F190, 18:20:44 KO -> 18:20:48 raise. First target had taken
    // damage; the replacement was at full health and not yet in combat.
    private static readonly BossLife Before=new(1073801895,6176,415492,351928,true);
    private static readonly BossLife Reset=new(1073801926,6176,415492,415492,false);

    private static BossReviveWindow Armed()
    {
        var window=new BossReviveWindow();
        window.Remember(Before);
        Assert.True(window.Arm());
        Assert.False(window.Arm());
        return window;
    }

    [Fact]
    public void Potd190_no_new_pull_11ms_after_raise_and_no_target_during_rebuff()
    {
        var w=Armed();
        // These timings after the first 11ms check simulate holding the
        // attack, not a claim the original player stayed out of combat.
        foreach(long t in new long[]{0,11,272,1460,7200,60000,99000})
        {
            Assert.True(w.Wait(t,Reset,false,true,false));
            Assert.True(w.WaitingForWeakness);
        }
        Assert.True(w.Wait(99100,Reset,false,false,false));
        Assert.True(w.Wait(99400,Reset,false,true,false));
        Assert.True(w.Wait(100100,Reset,false,false,false));
        Assert.False(w.Wait(100651,Reset,false,false,false));
        Assert.Equal(BossReturnStage.Preparing,w.Stage);
        Assert.False(w.CombatResumed);
        Assert.Equal(Reset.Id,w.ConfirmedId);
        // The movement controller may prepare now. Combat is still gated
        // until its ordinary preparation routine returns false.
        Assert.True(w.Holding);
        Assert.False(w.Wait(103700,Reset,false,false,false));
        Assert.True(w.Holding);
        w.Release("prepared");
        Assert.False(w.Holding);
        Assert.False(w.Arm());
    }

    [Theory,InlineData(true,false),InlineData(false,true),InlineData(true,true)]
    public void Self_or_party_combat_releases_the_gate_even_while_weak(bool self,bool boss)
    {
        foreach(bool preparing in new[]{false,true})
        {
            var w=Armed();
            w.Wait(0,Reset,false,!preparing,false);
            w.Wait(1100,Reset,false,!preparing,false);
            Assert.False(w.Wait(1500,Reset with { Fighting=boss },self,true,false));
            Assert.False(w.Holding);
            Assert.False(w.Wait(1800,Reset,false,true,false));
            Assert.Equal("live-combat",w.Reason);
            Assert.True(w.CombatResumed);
        }
    }

    [Fact]
    public void Healthy_entry_no_death_different_boss_add_or_unproven_reset_never_start_weakness_wait()
    {
        var w=new BossReviveWindow();
        Assert.False(w.Arm());
        w.Remember(Reset);
        Assert.False(w.Arm());
        w.Remember(Before);
        Assert.False(w.Wait(0,Reset,false,true,false));
        foreach(var enemy in new[]{ Reset with {Base=1234}, Reset with {Max=500000,Hp=500000},
            Reset with {Hp=410000}, Before with {Fighting=false} })
        {
            var a=Armed();
            Assert.False(a.Wait(0,enemy,false,true,false));
            Assert.False(a.Holding);
        }
        var retained=Armed();
        Assert.True(retained.Wait(0,Before with {Hp=Before.Max,Fighting=false},false,true,false));
        Assert.True(retained.WaitingForWeakness);
        Assert.False(retained.Wait(1,default,false,true,true));
        Assert.False(retained.Holding);
    }

    [Fact]
    public void A_short_loading_gap_is_bounded_and_never_claims_a_confirmed_reset()
    {
        var w=Armed();
        Assert.True(w.Wait(0,default,false,true,false));
        Assert.False(w.WaitingForWeakness);
        Assert.True(w.Wait(1499,default,false,true,false));
        Assert.False(w.Wait(1500,default,false,true,false));
        Assert.False(w.Holding);
        var clean=Armed();
        Assert.True(clean.Wait(0,default,false,false,false));
        Assert.True(clean.Wait(250,Reset,false,false,false));
        Assert.False(clean.Wait(1000,Reset,false,false,false));
        Assert.Equal(BossReturnStage.Preparing,clean.Stage);
    }

    [Theory,InlineData(1u,190),InlineData(2u,80),InlineData(3u,70),InlineData(4u,90)]
    public void Controller_pauses_owned_rotation_before_reselection_and_resumes_once(uint area,int floor)
    {
        var calls=new List<bool>();
        var rotation=new FsdRotationController(_=>FsdRotationState.On,(_,on,_)=>{calls.Add(on);return true;});
        var cfg=new FsdRotationSettings {Provider=FsdRotationProvider.WrathCombo};
        var duty=new DeepDungeonStateSnapshot(true,true,true,area,checked((byte)floor),DeepDungeonFloorKind.Boss,false,1);
        rotation.Update(true,FarmingMode.DeepProgression,duty,true,cfg);
        var w=Armed();
        rotation.UpdateWithGaze(true,FarmingMode.DeepProgression,duty,false,cfg,
            suppressOutput:w.Holding,playerAvailable:false,revivalPause:w.Holding);
        for(long t=0;t<105000;t+=100)
        {
            w.Wait(t,Reset,false,t<100000,false);
            rotation.UpdateWithGaze(true,FarmingMode.DeepProgression,duty,false,cfg,
                suppressOutput:w.Holding,preparationSequence:55,revivalPause:w.Holding);
        }
        Assert.Equal(new[]{true,false},calls);
        w.Release("prepared");
        for(int i=0;i<5;i++)rotation.UpdateWithGaze(true,FarmingMode.DeepProgression,duty,false,cfg,
            preparationSequence:55);
        Assert.Equal(new[]{true,false,true},calls);
    }
}
