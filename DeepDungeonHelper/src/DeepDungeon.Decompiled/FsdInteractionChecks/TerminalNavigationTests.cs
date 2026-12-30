using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.moveHelper;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

[Collection("Language")]
public sealed class TerminalNavigationTests
{
    private static readonly DateTime Start = new(2026,12,29,11,32,14,345,DateTimeKind.Utc);
    private static readonly Vector3 Spawn = new(0.282f,-712.0013f,77.24666f);
    private static readonly Vector3 Altar = new(0,-699.4203f,-8.35f);
    private static readonly TerminalTarget Pt = new(TerminalLeg.Altar,2014754,Altar,1073753706,"小型祭坛",true,DungeonId:4,Floor:100);

    private sealed class Driver(string name) : IRouteDriver, ITerminalGround
    {
        public string Name => name;
        public bool Ready { get; set; } = true;
        public bool Busy { get; private set; }
        public int Starts, Failures, Queries;
        public Vector3? Shift = Vector3.Zero;
        public Vector3 Last;
        public RouteState State = RouteState.Moving;
        public Vector3? Nearest(Vector3 actor, float radius, float height)
        {
            Queries++;
            // Deliberately return out-of-bounds points to test local validation.
            return actor + Shift;
        }
        public bool Start(Vector3 destination, bool fly)
        {
            Last = destination;
            return Busy = ++Starts > Failures;
        }
        public RouteState Poll(out int remaining) { remaining = 1; return State; }
        public bool Stop() { Busy = false; return true; }
    }

    private readonly Driver _navex = new("Navex");
    private readonly Driver _mesh = new("vnavmesh") { Ready = false };
    private readonly Driver _direct = new("Direct");
    private readonly NavigationRouter _router;
    private readonly TerminalNavigation _nav;
    private readonly List<JsonElement> _events = new();
    private long _ms;

    public TerminalNavigationTests()
    {
        _router = new(_navex, _mesh, _direct, () => _ms, _ => { });
        _nav = Create((_, data) => _events.Add(JsonSerializer.SerializeToElement(data)));
    }

    private TerminalNavigation Create(Action<string, object> record) =>
        new(_router, () => _router.ExternalReady, () => _router.State == RouteState.Moving,
            () => _router.State == RouteState.Planning, record);

    private TerminalStep Tick(TerminalTarget target, int halfSeconds, Vector3? player = null, float offset = 0)
    {
        _ms = halfSeconds * 500;
        _router.Tick();
        return _nav.Tick(target, Start.AddMilliseconds(_ms), player ?? Spawn, offset);
    }

    // 20261230-075534, EO 99 -> 100. The object table at spawn listed
    // only the player. The first verified actor was still 103 m away.
    private static readonly Vector3 EoSpawn=new(15.808821f,-629.4851f,420.3583f);
    private static readonly Vector3 EoSeen=new(-12.357526f,-692.7152f,108.55961f);
    private static readonly Vector3 EoStone=new(0,-694.955f,6);

    [Fact]
    public void Orthos_unloaded_stone_starts_mesh_then_hands_off_to_live_actor_only()
    {
        var player=EoSpawn;
        int steps=0;
        foreach(var position in new[]{EoSpawn,new Vector3(15.8f,-639.8f,385.5f),new(9.08f,-655.47f,323.62f),
            new(-37,-668.5f,237.3f),new(-49.2f,-678.7f,166.7f),EoSeen})
        {
            player=position;
            Assert.True(OrthosSummitApproach.TryWaypoint(3,100,1108,2013285,player,false,false,out var step));
            Assert.True(OrthosSummitApproach.IsLeg(step));
            Assert.False(TerminalRewardWalk.IsReward(step));
            Assert.Equal(0ul,step.ObjectId);
            Assert.Equal(TerminalStep.Moving,Tick(step,steps++ * 3,player));
            Assert.True(_navex.Last.Z<position.Z);
        }
        Assert.Equal(1,_navex.Starts);
        Assert.Equal(EoStone,_navex.Last);
        Assert.True(OrthosSummitApproach.TryWaypoint(3,100,1108,2013285,EoSeen,false,false,out var fake));
        Assert.False(OrthosSummitApproach.IsLeg(fake with {Position=Vector3.One}));
        Assert.False(OrthosSummitApproach.TryWaypoint(3,100,1108,2013285,EoStone,false,false,out _));
        var stone=new TerminalTarget(TerminalLeg.Altar,2013285,EoStone,1073766062,"正统神典石",true,DungeonId:3,Floor:100);
        Assert.False(OrthosSummitApproach.Expired(Start,default,default,Start.AddSeconds(121)));
        Assert.Equal(TerminalStep.Moving,Tick(stone,242,EoSeen));
        Assert.Equal(TerminalStep.Arrived,Tick(stone,274,EoStone+Vector3.UnitX*2));
        Assert.Equal(0,_direct.Starts);
        Assert.True(OrthosSummitApproach.Expired(Start,default,default,Start.AddSeconds(240)));
        Assert.False(OrthosSummitApproach.Expired(Start,Start.AddSeconds(119),default,Start.AddSeconds(200)));
        Assert.True(OrthosSummitApproach.Expired(Start,Start.AddSeconds(119),Start.AddSeconds(140),Start.AddSeconds(230)));
    }

    [Theory]
    [InlineData(-70f,-661f,262.4f)]
    [InlineData(36f,-655.47f,323.62f)]
    [InlineData(9f,-677.9f,181.1f)]
    public void Orthos_partial_descent_only_replans_forward_when_long_request_fails(float x,float y,float z)
    {
        Vector3 offTrack=new(x,y,z);
        Assert.True(OrthosSummitApproach.TryWaypoint(3,100,1108,2013285,offTrack,false,false,out var leg));
        _navex.Failures=1;
        Assert.Equal(TerminalStep.Waiting,Tick(leg,0,offTrack));
        Assert.Equal(EoStone,_navex.Last);
        Assert.Equal(TerminalStep.Moving,Tick(leg,2,offTrack));
        Assert.True(_navex.Last.Z<z-6);
        Assert.NotEqual(EoStone,_navex.Last);
        Assert.Equal(0,_direct.Starts);
    }

    [Fact]
    public void Descent_rejects_wrong_scope_completion_failure_and_wrong_stage()
    {
        Assert.False(OrthosSummitApproach.TryWaypoint(3,99,1108,2013285,EoSpawn,false,false,out _));
        Assert.False(OrthosSummitApproach.TryWaypoint(4,100,1290,2014754,EoSpawn,false,false,out _));
        Assert.False(OrthosSummitApproach.TryWaypoint(3,100,1107,2013285,EoSpawn,false,false,out _));
        Assert.False(OrthosSummitApproach.TryWaypoint(3,100,1108,2013287,EoSpawn,false,false,out _));
        Assert.False(OrthosSummitApproach.TryWaypoint(3,100,1108,2013285,EoSpawn,true,false,out _));
        Assert.False(OrthosSummitApproach.TryWaypoint(3,100,1108,2013285,EoSpawn,false,true,out _));
        Assert.False(OrthosSummitApproach.TryWaypoint(3,100,1108,2013285,Vector3.Zero,false,false,out _));
        Assert.True(OrthosSummitApproach.TryWaypoint(3,100,1108,2013285,EoSpawn,false,false,out var target));
        _navex.Ready=false;
        Assert.Equal(TerminalStep.Waiting,Tick(target,0,EoSpawn));
        Assert.Equal(TerminalStep.Expired,Tick(target,62,EoSpawn));
        Assert.Equal(0,_direct.Starts);
    }

    [Fact]
    public void Orthos_descent_stall_rotates_to_backup_without_claiming_interaction()
    {
        _mesh.Ready=true;
        Assert.True(OrthosSummitApproach.TryWaypoint(3,100,1108,2013285,EoSpawn,false,false,out var target));
        Assert.Equal(TerminalStep.Moving,Tick(target,0,EoSpawn));
        for(int i=1;i<=10;i++) Assert.NotEqual(TerminalStep.Arrived,Tick(target,i,EoSpawn));
        Assert.True(_mesh.Starts>0);
        Assert.Equal(0,_direct.Starts);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(10)]
    [InlineData(60)]
    public void Pt100_recovers_on_a_later_request_without_stopping(int failures)
    {
        _navex.Failures = failures;
        for (int i = 0; i < failures; i++) Assert.Equal(TerminalStep.Waiting, Tick(Pt,i));
        Assert.Equal(TerminalStep.Moving, Tick(Pt,failures));
        Assert.Equal(failures + 1, _navex.Starts);
        Assert.Equal(TerminalStep.Arrived, Tick(Pt,failures + 1,Altar));
        Assert.Equal(0, _direct.Starts);
    }

    public static IEnumerable<object[]> Legs()
    {
        foreach (int id in new[]{2009505,2013285,2014754}) yield return new object[]{id,"Altar"};
        yield return new object[]{0,"Chest"};
        yield return new object[]{2014940,"PtPortal"};
        yield return new object[]{2014756,"PtPassage"};
        yield return new object[]{2013287,"EoPassage"};
        yield return new object[]{0,"PotdStairs"};
        yield return new object[]{2007544,"PotdReward"};
        yield return new object[]{2007545,"PotdReward"};
    }

    [Theory, MemberData(nameof(Legs))]
    public void Every_leg_waits_for_mesh_projection_then_recovers(int id,string leg)
    {
        var target = new TerminalTarget(Enum.Parse<TerminalLeg>(leg),(uint)id,
            leg == "PotdStairs" ? Potd200RewardPolicy.Approach : Altar);
        _navex.Ready = false;
        Assert.Equal(TerminalStep.Waiting,Tick(target,0));
        Assert.Equal(0,_navex.Queries);
        _navex.Ready = true;
        _navex.Shift = null;
        for (int i = 1; i <= 10; i++) Assert.Equal(TerminalStep.Waiting, Tick(target,i));
        Assert.Equal(0,_navex.Starts);
        _navex.Shift = new Vector3(0.1f,-0.5f,0);
        _navex.Failures = 10;
        for (int i = 11; i <= 20; ++i) Assert.Equal(TerminalStep.Waiting,Tick(target,i));
        Assert.Equal(TerminalStep.Moving,Tick(target,21));
        Assert.Equal(target.Position.Value + _navex.Shift.Value,_navex.Last);
        Assert.Equal(TerminalStep.Arrived,Tick(target,22,_navex.Last));
        Assert.False(_router.Active);
        Assert.Equal(0,_direct.Starts);
    }

    [Theory, MemberData(nameof(Legs))]
    public void Every_leg_allows_full_thirty_seconds_and_ends_with_review_evidence(int id,string leg)
    {
        var target = new TerminalTarget(Enum.Parse<TerminalLeg>(leg),(uint)id,Altar);
        _navex.Failures = int.MaxValue;
        for (int i=0;i<=60;i++) Assert.Equal(TerminalStep.Waiting, Tick(target,i));
        Assert.Equal(TerminalStep.Expired, Tick(target,61));
        _nav.Final("review",Start.AddSeconds(30.5));
        Assert.Equal("review",_events.Last().GetProperty("failureReason").GetString());
        Assert.Equal(62,_events.Sum(e=>e.GetProperty("pathfindResults").GetArrayLength()));
        Assert.InRange(_events.Count,16,17);
        Assert.Equal(0,_direct.Starts);
    }

    [Fact]
    public void Missing_mesh_or_projection_or_nonzero_offset_never_dispatches()
    {
        _navex.Ready = false;
        for(int i=0;i<20;i++) Assert.Equal(TerminalStep.Waiting,Tick(Pt,i));
        _navex.Ready = true;
        for(int i=20;i<40;i++) Assert.Equal(TerminalStep.Waiting,Tick(Pt,i,offset:-7));
        _navex.Shift = new Vector3(0,4.1f,0);
        for(int i=40;i<=60;i++) Assert.Equal(TerminalStep.Waiting,Tick(Pt,i));
        Assert.Equal(TerminalStep.Expired,Tick(Pt,61));
        Assert.Equal(0,_navex.Starts + _mesh.Starts + _direct.Starts);
    }

    [Fact]
    public void Projected_platform_is_not_arrived_on_a_different_level_or_outside_interact_range()
    {
        _navex.Shift = new Vector3(1.9f,-1,0);
        Assert.Equal(TerminalStep.Moving, Tick(Pt,0,Altar + new Vector3(1.9f,-12,0)));
        Assert.Equal(TerminalStep.Moving, Tick(Pt,1,Altar + new Vector3(3.2f,-1,0)));
        Assert.Equal(TerminalStep.Arrived, Tick(Pt,2,Altar + _navex.Shift));
        Assert.False(PassageNavigationPolicy.TryProjectActor(Altar,Altar + _navex.Shift,out _));
        Assert.False(TerminalNavigation.ValidPoint(Altar,Altar + Vector3.UnitX * 2.1f,2));
        Assert.False(TerminalNavigation.ValidPoint(Altar,new(float.NaN,0,0),2));
        Assert.Equal(TerminalStep.Waiting,Tick(new(TerminalLeg.PtPassage,2014756,Altar),3));
    }

    [Fact]
    public void Late_async_failure_never_triggers_direct_and_second_mesh_must_project_for_itself()
    {
        _navex.State = RouteState.Failed;
        _mesh.Ready = true;
        Assert.Equal(TerminalStep.Moving,Tick(Pt,0));
        _mesh.Shift = Vector3.UnitX;
        Assert.Equal(TerminalStep.Moving,Tick(Pt,2));
        Assert.Equal(Altar + Vector3.UnitX, _mesh.Last);
        Assert.Equal(0,_direct.Starts);
    }

    [Fact]
    public void StuckGiveUp_retries_then_allows_arrival()
    {
        for(int i=0;i<18;i++) Assert.NotEqual(TerminalStep.Expired,Tick(Pt,i));
        Assert.Equal(TerminalStep.Waiting,Tick(Pt,18));
        Assert.Equal("StuckGiveUp",_nav.State);
        Assert.Equal(TerminalStep.Moving,Tick(Pt,19));
        Assert.Equal(TerminalStep.Arrived,Tick(Pt,20,Altar));
    }

    [Fact]
    public void Room_busy_cancels_the_owned_route_and_has_its_own_deadline()
    {
        Assert.Equal(TerminalStep.Moving,Tick(Pt,0));
        var busy = new TerminalTarget(TerminalLeg.Room,0,null,DungeonId:4,Floor:100);
        var since = Start.AddSeconds(1);
        for (int i=0; i<=120; i++)
        {
            var now = since.AddSeconds(i);
            Assert.Equal(TerminalStep.Waiting,_nav.Tick(busy,now,Spawn,0,"combat-or-cast"));
            Assert.False(_router.Active);
            Assert.Equal(i==120,TerminalTiming.ApproachExpired(since,default,now));
        }
        Assert.Equal(1,_navex.Starts);
        Assert.Equal(0,_direct.Starts);
    }

    [Fact]
    public void Landing_gives_a_new_grace_period_and_is_bounded_even_after_a_late_jump()
    {
        _navex.Failures = int.MaxValue;
        Assert.Equal(TerminalStep.Waiting,Tick(new(TerminalLeg.PtPortal,2014940,Altar),0));
        var pad=new TerminalTarget(TerminalLeg.PtPassage,2014756,new(-600,-1.53f,-377.0512f));
        Assert.Equal(TerminalStep.Waiting,Tick(pad,220));
        Assert.Equal(TerminalStep.Waiting,Tick(pad,280));
        Assert.Equal(TerminalStep.Expired,Tick(pad,281));
        Assert.False(TerminalTiming.ApproachExpired(Start,Start.AddSeconds(110),Start.AddSeconds(140)));
        Assert.True(TerminalTiming.ApproachExpired(Start,Start.AddSeconds(110),Start.AddSeconds(170)));
        Assert.Equal(2014940u,Pt99TransitionPolicy.ResultPortalBaseId);
        Assert.Equal(2014756u,Pt99TransitionPolicy.PassageBaseId);
        Assert.Equal(2013287u,Eo99TransitionPolicy.PassageBaseId);
    }

    [Fact]
    public void Terminal_diagnostics_reach_real_ddrun_with_throttled_dispatch_batches()
    {
        var dir = Directory.CreateTempSubdirectory("ddh-terminal-");
        try
        {
            string path;
            using (var recorder = new DeepDungeonRunRecorder("ddrun",logDirectory:dir.FullName))
            {
                path = recorder.FilePath;
                var nav = Create(recorder.Record);
                _navex.Failures=4;
                for(int i=0;i<=4;i++) nav.Tick(Pt,Start.AddMilliseconds(i*500),Spawn,0);
            }
            var events=File.ReadLines(path).Select(s=>JsonSerializer.Deserialize<JsonElement>(s))
                .Where(e=>e.GetProperty("eventType").GetString()=="terminal-navigation").Select(e=>e.GetProperty("data")).ToArray();
            Assert.Equal(2,events.Length);
            Assert.Equal(new[]{false,false,false,false,true},events.SelectMany(e=>e.GetProperty("pathfindResults").EnumerateArray()).Select(e=>e.GetProperty("accepted").GetBoolean()));
            var first=events[0];
            Assert.Equal(4,first.GetProperty("dungeonId").GetInt32());
            Assert.Equal(100,first.GetProperty("floor").GetInt32());
            Assert.Equal("小型祭坛",first.GetProperty("name").GetString());
            Assert.InRange(first.GetProperty("horizontalDistance").GetDouble(),85.59,85.61);
            Assert.InRange(first.GetProperty("verticalDistance").GetDouble(),12.57,12.59);
            Assert.True(first.GetProperty("navmeshReady").GetBoolean());
            Assert.True(first.GetProperty("projected").GetBoolean());
            foreach(string name in new[]{"walkingPosition","player","actor","currentYOffset","PathfindInProgress","IsPathRunning","retryCount","elapsedSeconds"})
                Assert.True(first.TryGetProperty(name,out _),name);
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(2,2009505)]
    [InlineData(3,2013285)]
    [InlineData(4,2014754)]
    public void Each_altar_requires_real_evidence_after_interaction(int dungeon, int id)
    {
        Assert.True(ResultAltarPolicy.TryGet((uint)dungeon,100,out var profile));
        Assert.Equal((uint)id,profile.BaseId);
        Assert.Equal(2005809u,ResultAltarPolicy.ExitBaseId);
        Assert.Equal(TerminalStep.Arrived,Tick(Pt with { BaseId=(uint)id },0,Altar));
        Assert.False(ResultAltarPolicy.CanConfirm(profile,0,5,false,1,2,0,7,false));
        Assert.False(ResultAltarPolicy.CanConfirm(profile,5,5,true,1,2,0,7,false));
        Assert.False(ResultAltarPolicy.CanConfirm(profile,5,5,false,1,2,0,7,true));
        Assert.Equal(dungeon==2, ResultAltarPolicy.CanConfirm(profile,5,5,false,1,1,0,7,false));
        Assert.Equal(dungeon!=2, ResultAltarPolicy.CanConfirm(profile,5,5,false,1,2,0,0,false));
        var sent = Start.AddSeconds(112);
        Assert.False(TerminalTiming.InteractionExpired(Start,Start,sent,sent.AddSeconds(89)));
        Assert.True(TerminalTiming.InteractionExpired(Start,Start,sent,sent.AddSeconds(90)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Long_approaches_after_slow_mesh_load_do_not_spend_retry_budget_while_moving(int dungeon)
    {
        // Synthetic movement between CN layout markers, not recorded paths.
        var (start,end) = dungeon switch
        {
            1 => (new Vector3(405.56f,54.97f,411), Potd200RewardPolicy.Approach),
            2 => (new Vector3(0,590,50), new Vector3(0,600,0)),
            _ => (new Vector3(0,-639.9308f,300), new Vector3(0,-629.9308f,0))
        };
        TerminalTarget target = dungeon == 1 ? new(TerminalLeg.PotdStairs,0,end)
            : new(TerminalLeg.Altar,dungeon == 2 ? 2009505u : 2013285u,end);
        _navex.Ready = false;
        for (int i=0;i<60;i++) Assert.Equal(TerminalStep.Waiting,Tick(target,i,start));
        _navex.Ready = true;
        int steps = (int)Math.Ceiling(Vector3.Distance(start,end)/2);
        for (int i=0;i<steps;i++)
        {
            var state = Tick(target,60+i,Vector3.Lerp(start,end,(float)i/steps));
            if (state == TerminalStep.Arrived) break;
            Assert.Equal(TerminalStep.Moving,state);
        }
        Assert.Equal(TerminalStep.Arrived,Tick(target,60+steps,end));
        Assert.False(TerminalTiming.ApproachExpired(Start,Start,Start.AddSeconds(30+steps*0.5)));
        Assert.Equal(1,_navex.Starts);
        Assert.Equal(0,_direct.Starts);
    }

    [Fact]
    public void Potd_confirmation_requires_delta_even_with_a_consumed_actor_and_new_completion()
    {
        Assert.True(Potd200RewardPolicy.CanConfirm(7,8,false,1,1,false));
        Assert.False(Potd200RewardPolicy.CanConfirm(null,null,true,1,2,false));
        Assert.False(Potd200RewardPolicy.CanConfirm(7,7,false,1,2,false));
        Assert.False(Potd200RewardPolicy.CanConfirm(null,8,false,1,1,false));
        Assert.False(Potd200RewardPolicy.CanConfirm(7,null,true,1,1,false));
        Assert.False(Potd200RewardPolicy.CanConfirm(7,8,true,1,2,true));
    }

    [Theory]
    [InlineData(2007544,16168)]
    [InlineData(2007545,16169)]
    public void Potd_stairs_and_reward_mapping(int id,int item)
    {
        Assert.Equal(new Vector3(400.4518f,0.4192103f,199.8325f),Potd200RewardPolicy.Approach);
        Assert.Equal(2005809u,Potd200RewardPolicy.ExitBaseId);
        Assert.True(Potd200RewardPolicy.TryGet((uint)id,out var profile));
        Assert.Equal((uint)item,profile.ItemId);
        Assert.False(Potd200RewardPolicy.TryGet(2005809,out _));
        Assert.True(TerminalTiming.StairsSeconds >= 180 && TerminalTiming.RewardApproachSeconds >= 180);
        Assert.True(TerminalTiming.RewardSpawnSeconds >= 45 && TerminalTiming.ConfirmationSeconds >= 60);
    }

    [Theory]
    [InlineData(UiLanguage.English)]
    [InlineData(UiLanguage.Simplified)]
    [InlineData(UiLanguage.Traditional)]
    public void Summit_alert_is_at_the_actual_top_and_does_not_claim_receipt(UiLanguage language)
    {
        var old=DdhLanguage.Current;
        var settings=new FsdSettings();
        try
        {
            DdhLanguage.Select(settings,language);
            var remote=new RemoteNotificationSettings();
            Assert.Null(RemoteMessage.Summit(remote,4,100));
            remote.Enabled=true;
            Assert.Null(RemoteMessage.Summit(remote,1,100));
            Assert.Null(RemoteMessage.Summit(remote,4,99));
            foreach(uint dungeon in new uint[]{1,2,3,4})
            {
                byte floor = dungeon == 1 ? (byte)200 : (byte)100;
                var alert=RemoteMessage.Summit(remote,dungeon,floor);
                Assert.Contains(floor.ToString(),alert.Text);
                Assert.Contains(language == UiLanguage.English ? "Take over" : "接管",alert.Text);
                var state=new DeepDungeonStateSnapshot(true,true,true,dungeon,floor,DeepDungeonFloorKind.Result,false,1);
                Assert.Equal(0f,DeepDungeonFloorClassifier.AutomaticYOffset(state));
            }
            remote.SummitReached=false;
            Assert.Null(RemoteMessage.Summit(remote,1,200));
        }
        finally { DdhLanguage.Select(settings,old); }
    }

    [Theory]
    [InlineData(true,true)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(false,false)]
    public void Altar_accepted_without_motion_rotates_without_duplicate_or_reset(bool idle, bool backup)
    {
        _mesh.Ready=backup;
        _navex.State=_mesh.State=idle ? RouteState.Idle : RouteState.Moving;
        _navex.Shift=new(0,2.4403f,-.05f);
        var destinations=new HashSet<Vector3>();
        for(int i=0;i<=60;i++)
        {
            if(idle){_navex.Stop();_mesh.Stop();}
            int before=_navex.Starts+_mesh.Starts;
            Assert.NotEqual(TerminalStep.Expired,Tick(Pt,i));
            Assert.InRange(_navex.Starts+_mesh.Starts-before,0,1);
            if(_navex.Starts>0) destinations.Add(_navex.Last);
        }
        Assert.True(destinations.Count>=2);
        Assert.Equal(backup,_mesh.Starts>0);
        Assert.Equal(0,_direct.Starts);
        Assert.Equal(TerminalStep.Expired,Tick(Pt,61));
    }

    [Fact]
    public void Real_altar_precedes_projection_and_native_rejection_changes_approach()
    {
        var p=new Vector3(-.77159745f,-700.2f,-6.240143f);
        _navex.Shift=new(0,2.4403f,-.05f);
        Assert.Equal(TerminalStep.Arrived,Tick(Pt,0,p));
        Assert.Equal(0,_navex.Starts);
        _nav.RejectInteraction();
        _navex.Shift=Vector3.Zero;
        Assert.Equal(TerminalStep.Moving,Tick(Pt,1,p));
        Assert.NotEqual(Altar,_navex.Last);
        Assert.Equal(TerminalStep.Arrived,Tick(Pt,2,Altar));
        Assert.NotEqual(TerminalStep.Arrived,Tick(Pt,3,Altar+Vector3.UnitY*2.44f));
        Assert.NotEqual(TerminalStep.Arrived,Tick(Pt,4,p,-7));
    }

    [Fact]
    public void External_completion_never_grants_a_reward()
    {
        Assert.True(ResultAltarPolicy.UnverifiedCompletion(2014754,0,4,5,false));
        Assert.False(ResultAltarPolicy.UnverifiedCompletion(2014754,0,4,4,false));
        Assert.False(ResultAltarPolicy.UnverifiedCompletion(2014754,7,4,5,false));
        Assert.False(ResultAltarPolicy.UnverifiedCompletion(2014754,0,4,5,true));
        Assert.True(ResultAltarPolicy.UnverifiedCompletion(2013285,0,4,5,false));
        Assert.False(ResultAltarPolicy.UnverifiedCompletion(2009505,0,4,5,false));
    }

    [Fact]
    public void Altar_long_climb_keeps_one_plan_while_moving()
    {
        for(int i=0;i<100;i++)
            Assert.Equal(TerminalStep.Moving,Tick(Pt,i,Vector3.Lerp(Spawn,Altar,i/110f)));
        Assert.Equal(1,_navex.Starts);
        Assert.Equal(TerminalStep.Arrived,Tick(Pt,100,Altar));
    }

    [Fact]
    public void Early_idle_with_a_lingering_plan_releases_only_the_owned_request()
    {
        _navex.State=RouteState.Idle;
        _mesh.Ready=true;
        Tick(Pt,0);
        long first=_router.RequestId;
        Tick(Pt,1);
        Tick(Pt,2);
        Assert.Equal(1,_mesh.Starts);
        Assert.False(_navex.Busy);
        _router.ReleaseIdlePlan(first,_mesh);
        Assert.True(_mesh.Busy);
        Assert.Equal(0,_direct.Starts);
    }

    private sealed class Walker : IRewardWalk
    {
        public bool Active { get; private set; }
        public bool Manual { get; set; }
        public bool Safe=true;
        public int Attempts;
        public Vector3 Goal;
        public bool TryStart(TerminalTarget target,Vector3 player,int attempt,out Vector3 point,out string reason)
        {
            Attempts++;
            reason = "test-ground";
            Active=TerminalRewardWalk.TryPoint(player,target.Position!.Value,attempt,
                p => p with { Y=Spawn.Y+(Spawn.Z-p.Z)*(Altar.Y-Spawn.Y)/(Spawn.Z-Altar.Z) },
                (_,_)=>Safe,out point);
            Goal=point;
            return Active;
        }
        public void Refresh() { if(Manual) Stop(); }
        public void Stop() => Active=false;
    }

    private TerminalNavigation WithWalker(Walker walk) => new(_router,()=>_router.ExternalReady,
        ()=>_router.State==RouteState.Moving,()=>_router.State==RouteState.Planning,(_,_)=>{},walk);

    [Theory]
    [InlineData(1,2007544,16168)]
    [InlineData(1,2007545,16169)]
    [InlineData(2,2009505,23177)]
    [InlineData(3,2013285,38942)]
    [InlineData(4,2014754,46187)]
    public void Only_verified_steps_can_replace_two_stalled_meshes_at_final_rewards(int dungeon,int obj,int item)
    {
        var walk=new Walker();
        var nav=WithWalker(walk);
        _mesh.Ready=true;
        var target=Pt with { DungeonId=(uint)dungeon, Floor=dungeon==1 ? 200 : 100, BaseId=(uint)obj,
            Leg=dungeon==1 ? TerminalLeg.PotdReward : TerminalLeg.Altar, ItemId=(uint)item };
        if(dungeon!=1)
        {
            Assert.True(ResultAltarPolicy.TryGet((uint)dungeon,100,out var profile));
            Assert.Equal((uint)item,profile.RewardItem);
        }
        Assert.True(TerminalRewardWalk.IsReward(target));
        Assert.False(TerminalRewardWalk.IsReward(target with { Floor=99 }));
        Assert.False(TerminalRewardWalk.IsReward(target with { BaseId=2014940 }));
        var player=Spawn;
        bool reached=false;
        for(int i=0;i<=100;i++)
        {
            _ms=i*500;
            _router.Tick();
            var step=nav.Tick(target,Start.AddMilliseconds(_ms),player,0);
            if(step==TerminalStep.Arrived){reached=true; break;}
            if(i<18) Assert.Equal(0,walk.Attempts);
            if(!walk.Active) continue;
            Assert.False(_router.Active);
            Assert.InRange(Vector3.Distance(player,walk.Goal),.55f,3.2f);
            player=walk.Goal;
            walk.Stop();
        }
        Assert.True(reached);
        Assert.True(walk.Attempts>20);
        Assert.True(_navex.Starts>0 && _mesh.Starts>0);
        Assert.Equal(0,_direct.Starts);
    }

    [Fact]
    public void Walk_never_steers_on_unknown_terrain_over_gaps_through_walls_or_to_another_storey()
    {
        var to=new Vector3(10,0,0);
        Assert.False(TerminalRewardWalk.TryPoint(default,to,0,_=>null,(_,_)=>true,out _));
        Assert.False(TerminalRewardWalk.TryPoint(default,to,0,p=>p,(_,_)=>false,out _));
        Assert.False(TerminalRewardWalk.TryPoint(default,to,0,p=>p+Vector3.UnitY*2,(_,_)=>true,out _));
        Assert.False(TerminalRewardWalk.TryPoint(default,new(1,4,0),0,p=>p,(_,_)=>true,out _));
        Assert.False(TerminalRewardWalk.InCorridor(default,to,new(2,0,1)));
        Assert.False(TerminalRewardWalk.InCorridor(default,to,new(11,0,0)));
        Assert.True(TerminalRewardWalk.InCorridor(default,to,new(1,0,.1f)));
    }

    [Fact]
    public void Manual_input_cancels_reward_walk_and_prevents_restart()
    {
        var walk=new Walker();var nav=WithWalker(walk);
        _navex.Ready=false;
        nav.Tick(Pt,Start,Spawn,0);
        nav.Tick(Pt,Start.AddSeconds(10),Spawn,0);
        Assert.True(walk.Active);
        walk.Manual=true;
        nav.RefreshWalk();
        Assert.False(walk.Active);
        Assert.Equal(TerminalStep.Expired,nav.Tick(Pt,Start.AddSeconds(11),Spawn,0));
        Assert.Equal(1,walk.Attempts);
    }

    [Fact]
    public void Missing_mesh_and_unsafe_steps_stop_without_blind_direct_or_transfer_movement()
    {
        var walk=new Walker { Safe=false };var nav=WithWalker(walk);
        _navex.Ready=false;
        foreach(var leg in new[]{TerminalLeg.PtPortal,TerminalLeg.PtPassage,TerminalLeg.EoPassage,TerminalLeg.PotdStairs,TerminalLeg.Chest})
        {
            var target=Pt with { Leg=leg };
            nav.Tick(target,Start,Spawn,0);
            nav.Tick(target,Start.AddSeconds(15),Spawn,0);
        }
        Assert.Equal(0,walk.Attempts);
        nav.Tick(Pt,Start,Spawn,0);
        nav.Tick(Pt,Start.AddSeconds(10),Spawn,-7);
        Assert.Equal(0,walk.Attempts);
        nav.Tick(Pt,Start.AddSeconds(12),Spawn,0);
        Assert.True(walk.Attempts>0);
        Assert.False(walk.Active);
        Assert.Equal(TerminalStep.Expired,nav.Tick(Pt,Start.AddSeconds(31),Spawn,0));
        Assert.Equal(0,_direct.Starts);
    }

    [Theory]
    [InlineData(16168)]
    [InlineData(16169)]
    [InlineData(23177)]
    [InlineData(38942)]
    [InlineData(46187)]
    public void Reward_requires_stable_before_and_positive_delta_on_the_bound_item_and_instance(uint item)
    {
        var receipt=new TerminalRewardReceipt();
        Assert.False(receipt.Prepare(item,10,null,Start));
        Assert.False(receipt.Increased(item,10,90,false));
        Assert.False(receipt.Prepare(item,10,0,Start.AddSeconds(1)));
        Assert.False(receipt.Prepare(item,10,90,Start.AddSeconds(2)));
        Assert.True(receipt.Prepare(item,10,90,Start.AddSeconds(3)));
        Assert.False(receipt.Increased(item,10,90,false));
        Assert.False(receipt.Increased(item,10,89,false));
        Assert.False(receipt.Increased(item,10,null,false));
        Assert.False(receipt.Increased(item,10,91,true));
        Assert.False(receipt.Increased(item+1,10,91,false));
        Assert.False(receipt.Increased(item,11,91,false));
        Assert.False(receipt.Increased(item,0,91,false));
        Assert.True(receipt.Increased(item,10,91,false));
        Assert.Equal(1,receipt.Delta);
    }

    [Theory]
    [InlineData(1,200)]
    [InlineData(2,100)]
    [InlineData(3,100)]
    [InlineData(4,100)]
    public void No_auto_exit_or_cleanup_before_verification_even_on_failure(uint dungeon,int floor)
    {
        Assert.True(TerminalRewardReceipt.BlockExit(false,false,dungeon,floor,true,false,false));
        Assert.True(TerminalRewardReceipt.BlockExit(false,true,dungeon,floor,true,true,true));
        Assert.True(TerminalRewardReceipt.BlockExit(false,true,0,0,true,false,false));
        Assert.True(TerminalRewardReceipt.BlockExit(false,false,dungeon,floor-1,true,true,false));
        Assert.False(TerminalRewardReceipt.BlockExit(true,true,dungeon,floor,false,true,false));
        Assert.False(TerminalRewardReceipt.BlockExit(false,false,dungeon,floor-1,true,false,true));
    }
}
