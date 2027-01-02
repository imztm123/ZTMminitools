#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using Xunit;

namespace FsdInteractionChecks;

public sealed class FloorRecoveryTests
{
    private static readonly DateTime At=DateTime.UnixEpoch.AddDays(1);
    // Relative milliseconds per distinct mob from the two observed stalls.
    // No imaginary early unlock from missing sight data or from walking.
    [Theory,InlineData(31,95,160544u),InlineData(37,63,165388u)]
    public void Repeated_no_shot_samples_are_bounded_if_hp_stays_flat(int floor,int total,uint hp)
    {
        int[][] failures=floor==31 ?
        [
            [0,40770,83151,103895,134044,177082,220683,262312,304968,348515,390671,451867,477969,509368,552119,594828,638281,684399,727151,769878,812662,856034,898787,919514,949535,991639,1038719,1084816,1131928,1152816,1183776,1227344,1269578,1312396,1333295,1368857,1391184,1426356,1468264,1511141,1554203],
            [902,41602,87322,134900,177917,219967,263124,305833,349350,391497,452752,477228,510229,553192,595982,641430,685245,728000,770594,813777,856755,902198,950369,992532,1039393,1085639,1133449,1154167,1184636,1226610,1270396,1315659,1336433,1371321,1392005,1424900,1469048,1512014,1554904],
            [1038002,1083971,1127077,1147983,1183034,1225776,1268857,1311611,1332492,1365604,1388125,1425623,1467419,1510387,1553356]] :
        [
            [852,31035,84026,105396,126638,148547,169414,191058,214645,235753,256701,278299,299159,320266,341186,362059,383177,404861,425961,446834,468781],
            [1734,31848,80479,102078,122943,143893,165563,186548,207934,229537,250376,271470,292826,313639,334644,356101,377759,398926,420540,442413,463751],
            [0,30253,81307,103128,124288,145468,167079,188008,209172,230483,251792,272766,293797,315129,337566,358898,380299,401425,422375,443406,464540]];
        var history=new PullFailureHistory();
        int expected=0, attempts=0;
        for(int index=0;index<failures.Length;index++)
        {
            ulong id=(ulong)index+1;
            foreach(var ms in failures[index])
            {
                ++expected;
                var now=At.AddMilliseconds(ms);
                if(history.Hold(id,hp,false,false,now)) continue;
                ++attempts;
                history.Fail(id,hp,Vector3.Zero,Vector3.One,-7,false,now);
            }
            Assert.True(history.Hold(id,hp,false,false,At.AddHours(1)));
        }
        Assert.Equal(total,expected);
        Assert.Equal(9,attempts);
        Assert.Equal(3,history.Blocked);
        Assert.True(history.Sweep(false,At.AddHours(1)));
        Assert.True(history.PauseSurvey(At.AddHours(1).AddSeconds(5)));
        Assert.False(history.Hold(10,hp,false,false,At.AddHours(1)));
        history.Observe(1,false);
        Assert.False(history.Any || history.Stalled);
    }

    [Fact]
    public void Only_a_clear_fresh_ray_or_real_progress_releases_a_blocked_pull()
    {
        for(int reason=0;reason<6;reason++)
        {
            var h=new PullFailureHistory();
            var p=Vector3.Zero;
            var q=new Vector3(15,0,2);
            Assert.Equal(1,h.Fail(42,700,p,q,-7,false,At));
            Assert.True(h.Hold(42,700,false,false,At.AddSeconds(19)));
            Assert.False(h.Hold(42,700,false,false,At.AddSeconds(20)));
            Assert.Equal(2,h.Fail(42,700,p,q,-7,false,At.AddSeconds(21)));
            var now=At.AddSeconds(24);
            Assert.False(h.MayProbe(42,p,q,-7,now));
            Assert.True(h.MayProbe(42,p,q,0,now));
            Assert.False(h.MayProbe(42,new(10,0,3),q,-7,now));
            Assert.True(h.Hold(42,700,false,false,now));
            if(reason==0) h.ClearShot(42);
            if(reason==1) h.Reset();
            if(reason==2) h.Observe(0,true);
            Assert.False(h.Hold(42,reason==3?699u:700u,reason==4,reason==5,now.AddSeconds(1)));
            Assert.False(h.Any);
        }
    }

    [Theory]
    [InlineData(1u,89)]
    [InlineData(2u,98)]
    [InlineData(3u,89)]
    [InlineData(3u,98)]
    [InlineData(4u,98)]
    public void Reviving_does_not_repull_in_the_same_frame_even_at_full_hp(uint area,int floor)
    {
        var guard=new RevivalWindow();
        Assert.True(guard.Death(area,floor));
        Assert.False(guard.Death(area,floor));
        Assert.True(guard.PauseOutput);
        // F89/F98: real second pulls followed in 0, 94 or 837 ms.
        foreach (long now in new long[]{0,1,94,837,1800,3150})
            Assert.True(guard.Hold(now,70412,70412,false,false,false,true));
        Assert.True(guard.Hold(3200,70412,70412,false,true,false,true));
        Assert.True(guard.Hold(3300,70412,70412,false,false,true,true));
        Assert.True(guard.Hold(3500,70412,70412,false,false,false,true));
        Assert.False(guard.Hold(4080,70412,70412,false,false,false,true));
        Assert.False(guard.PauseOutput);
        Assert.True(guard.Death(area,floor));
        Assert.True(guard.Hold(5000,70412,70412,true,true,false,true));
        Assert.True(guard.Defending);
        Assert.False(guard.PauseOutput);
        Assert.True(guard.Hold(5300,70412,70412,false,false,false,true));
        Assert.True(guard.PauseOutput);
        Assert.False(guard.Applies(area,floor-1));
        guard.Reset();
        Assert.False(guard.Death(area,90));
        Assert.False(guard.Death(area,100));
        Assert.False(guard.Active);
    }

    [Fact]
    public void Low_hp_wait_is_bounded_and_repeated_death_rearms_the_window()
    {
        var guard=new RevivalWindow();
        guard.Death(3,89);
        Assert.True(guard.Hold(0,50,100,false,false,false,false));
        Assert.True(guard.Hold(4000,50,100,false,false,false,false));
        Assert.True(guard.Death(3,89));
        Assert.True(guard.Hold(6000,50,100,false,false,false,false));
        Assert.True(guard.Hold(11500,50,100,false,false,false,false));
        Assert.False(guard.Hold(12500,50,100,false,false,false,false));
        guard.Death(3,98);
        Assert.True(guard.Hold(14000,1,100,false,false,true,true));
        Assert.False(guard.Hold(23000,1,100,false,false,true,true));
        Assert.False(guard.Death(3,99));
        Assert.False(guard.Death(4,99));
        Assert.False(guard.Death(1,200));
    }

    [Theory,InlineData(true),InlineData(false)]
    public void ACR_pause_is_sent_once_on_death_no_early_start_and_existing_gaze_still_wins(bool accepts)
    {
        var calls=new List<bool>();
        var r=new FsdRotationController(_=>FsdRotationState.On,(_,enabled,_)=>{calls.Add(enabled);return enabled||accepts;});
        var cfg=new FsdRotationSettings {Provider=FsdRotationProvider.AEAssist4};
        var s=new DeepDungeonStateSnapshot(true,true,true,3,89,DeepDungeonFloorKind.Mob,false,1);
        r.Update(true,FarmingMode.DeepProgression,s,true,cfg);
        for(int i=0;i<100;i++)
            r.UpdateWithGaze(true,FarmingMode.DeepProgression,s,false,cfg,
                preparationSequence:i+1,playerAvailable:i>=30,revivalPause:true);
        Assert.Equal(new[]{true,false},calls);
        Assert.Null(r.FailedProvider);
        r.UpdateWithGaze(true,FarmingMode.DeepProgression,s,false,cfg,gazePause:true);
        Assert.Equal(2,calls.Count);
        r.Update(true,FarmingMode.DeepProgression,s,false,cfg);
        Assert.Equal(new[]{true,false,true},calls);
    }

    [Theory]
    [InlineData(1u,179,43u)]
    [InlineData(2u,85,44u)]
    [InlineData(3u,89,43u)]
    [InlineData(4u,98,44u)]
    public void Wait_for_the_actual_status_without_charging_idle_time(uint dungeon,int floor,uint debuff)
    {
        // F89 log: Weakness from 04:50:13.872 through 04:51:53.888 (100.016 s).
        var w=new RevivalWindow();
        var watchdog=new FloorNoProgressWatchdog();
        var idle=new FloorNoProgressConditions(true,true,true,false,true,false,false,false,false,true,5);
        Assert.Equal(FloorNoProgressAction.None,watchdog.Observe(idle,At.AddSeconds(-59)));
        Assert.True(w.Death(dungeon,floor));
        Assert.False(RevivalWindow.Weakness(50));
        Assert.False(RevivalWindow.Weakness(148));
        for (int ms=0;ms<=100000;ms+=250)
        {
            Assert.True(w.Hold(ms,70412,70412,false,false,false,false,RevivalWindow.Weakness(debuff)));
            Assert.True(w.PauseOutput);
            Assert.Equal(ms>=1800,w.CanLoot);
            var now=At.AddMilliseconds(ms);
            Assert.Equal(FloorNoProgressAction.None,watchdog.Observe(idle with {Recovering=w.Active},now));
            Assert.Equal(0,watchdog.IdleSeconds(now));
        }
        Assert.True(w.Hold(100016,70412,70412,false,false,false,false));
        Assert.False(w.CanLoot);
        Assert.False(w.Hold(100566,70412,70412,false,false,false,false));
        Assert.False(w.PauseOutput);
        Assert.Equal(FloorNoProgressAction.None,watchdog.Observe(idle,At.AddSeconds(101)));
        Assert.Equal(FloorNoProgressAction.Recalculate,watchdog.Observe(idle,At.AddSeconds(116)));
        Assert.Equal(FloorNoProgressAction.Stop,watchdog.Observe(idle,At.AddSeconds(161)));
    }

    [Fact]
    public void No_loot_on_low_health_aggro_dodge_item_use_or_debuff_swap()
    {
        var w=new RevivalWindow();
        w.Death(3,98);
        Assert.True(w.Hold(0,25,100,false,false,false,true,true));
        Assert.True(w.Hold(4000,50,100,false,false,false,true,true));
        Assert.False(w.CanLoot);
        Assert.True(w.Hold(5000,80,100,false,false,false,true,true));
        Assert.True(w.CanLoot);
        w.DuringEscape(true);
        Assert.False(w.CanLoot);
        Assert.False(w.PauseOutput);
        w.DuringEscape(false);
        Assert.True(w.PauseOutput);
        Assert.True(w.Hold(6000,80,100,true,false,false,true,true));
        Assert.False(w.PauseOutput);
        Assert.False(w.CanLoot);
        Assert.True(w.Hold(7000,90,100,false,true,false,true,true));
        Assert.True(w.PauseOutput);
        Assert.False(w.CanLoot);
        Assert.True(w.Hold(9500,90,100,false,false,true,true,true));
        Assert.False(w.CanLoot);
        Assert.True(w.Hold(10000,90,100,false,false,false,true,false));
        Assert.True(w.Hold(10250,90,100,false,false,false,true,RevivalWindow.Weakness(44)));
        Assert.True(w.Hold(190000,90,100,false,false,false,true,true));
        Assert.True(w.CanLoot);
        Assert.True(w.Death(3,98));
        Assert.False(w.CanLoot);
        Assert.False(w.Weak);
        Assert.True(w.WaitingForLife);
    }

    [Fact]
    public void No_blind_scout_quota_or_exit_while_weakened_even_when_the_gate_is_lit()
    {
        var sites=new List<ObjectiveSite>();
        foreach (var kind in Enum.GetValues<ObjectiveSiteKind>())
            if (kind!=ObjectiveSiteKind.ConfirmedChest)
                sites.Add(new ObjectiveSite(1,kind,1,Vector3.Zero,1,1,ObjectiveSiteStatus.Open));
        var a=new ObjectiveSite(2,ObjectiveSiteKind.ConfirmedChest,3,new Vector3(20,0,3),
            1,1,ObjectiveSiteStatus.Open,Key:"chest:2");
        sites.Add(a with { Status=ObjectiveSiteStatus.Done });
        sites.Add(a with { Status=ObjectiveSiteStatus.Unreachable });
        Assert.Null(ObjectiveSiteDriver.RecoveryChest(sites,Vector3.Zero,"chest:2"));
        sites.Add(a);
        sites.Add(a with { Position=Vector3.One,Key="chest:3" });
        Assert.Equal("chest:3",ObjectiveSiteDriver.RecoveryChest(sites,Vector3.Zero,"quota")?.Key);
        Assert.Equal("chest:2",ObjectiveSiteDriver.RecoveryChest(sites,Vector3.Zero,"chest:2")?.Key);
    }

}
