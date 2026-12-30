#nullable enable
using System.Runtime.CompilerServices;
using System.Text.Json;
using BossMod;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Encounter;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class DungeonGazeRegressionTests
{
    private readonly WorldState _world = (WorldState)RuntimeHelpers.GetUninitializedObject(typeof(WorldState));
    private readonly DeepDungeonGaze _guard = new();
    private readonly AIHints _hints = new();
    private readonly DateTime _now = new(2026,12,29,22,49,0,DateTimeKind.Utc);
    private const ulong Self = 100;
    public DungeonGazeRegressionTests()
    {
        typeof(WorldState).GetField("Actors")!.SetValue(_world, new ActorState());
        _world.CurrentZone = 1107;
    }

    private Actor Cast(uint action, uint name, float x = 0, float z = 3, ulong target = Self)
    {
        var actor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
        actor.InstanceID = (ulong)_world.Actors.Actors.Count + 1;
        actor.NameID = name;
        actor.Type = ActorType.Enemy;
        actor.PosRot = new(x, 0, z, 0);
        actor.CastInfo = new ActorCastInfo
        {
            Action = new(BossMod.ActionType.Spell, action), TargetID = target, Rotation = new(MathF.PI),
            TotalTime = 5f, ElapsedTime = 4.6f
        };
        _world.Actors.Actors.Add(actor.InstanceID, actor);
        return actor;
    }

    private DeepDungeonGaze.Turn? Tick(uint dungeon = 3, int floor = 84, int ms = 0, bool module = false,
        float heading = 0, WPos pos = default, bool otter = false, int? hintsMs = null) =>
        _guard.Update(_world, dungeon, floor, module, pos, heading, _now.AddMilliseconds(ms),
            _hints, _now.AddMilliseconds(hintsMs ?? ms), Self, otter);

    // Frozen handoff windows. The line number keeps positive and negative
    // observations from the same mob separate. No saved player identity.
    [Theory]
    [InlineData(447,81,32762,1,-0.5078311f,1.9109489f,138.59f,true)]
    [InlineData(707,81,32762,1,2.907137f,0.20135574f,155.03f,true)]
    [InlineData(1617,81,32762,2,2.0943952f,1.8540407f,13.77f,false)]
    [InlineData(6307,83,32737,1,2.8291028f,-3.126816f,18.75f,false)]
    [InlineData(6460,83,32762,1,2.3257146f,-3.0268703f,53.32f,false)]
    [InlineData(6516,83,32737,1,2.480596f,-3.0268703f,44.45f,false)]
    [InlineData(6536,83,32762,1,2.6109805f,2.498557f,6.44f,false)]
    [InlineData(6727,83,32762,1,2.1158442f,-1.2362455f,167.94f,true)]
    [InlineData(6750,83,32737,1,1.6948107f,1.6948107f,0.0f,false)]
    [InlineData(6988,83,32737,1,-1.6389422f,1.5026506f,180.0f,false)]
    [InlineData(7426,83,32737,1,-1.636817f,1.5047759f,180.0f,false)]
    [InlineData(8421,83,32737,1,1.7473234f,-1.3942693f,180.0f,false)]
    [InlineData(8761,83,32762,1,1.7142597f,1.7142597f,0.0f,false)]
    [InlineData(8974,83,32762,2,-2.8797934f,-2.9906693f,6.35f,false)]
    [InlineData(10157,83,32762,1,-2.305153f,1.817686f,123.78f,false)]
    [InlineData(10328,83,32762,1,-1.60075f,-1.6450512f,2.54f,false)]
    [InlineData(10777,83,32762,1,-2.8095608f,-2.8095608f,0.0f,false)]
    [InlineData(11177,84,32762,1,1.9486413f,0.6281797f,75.66f,false)]
    [InlineData(11215,84,32762,1,2.0475798f,0.6281797f,81.33f,false)]
    [InlineData(11913,84,32762,1,2.8077388f,-0.0012710112f,160.94f,true)]
    [InlineData(12066,84,32762,1,3.1303165f,1.7097737f,81.39f,false)]
    [InlineData(12468,84,32737,1,0.8744478f,-2.267145f,180.0f,false)]
    [InlineData(12641,84,32737,1,0.8744478f,-2.267145f,180.0f,false)]
    public void Check_real_next_frame_samples_not_same_frame_assignments(
        int line, int floor, int action, int directions, float requested, float following, float recordedError, bool stone)
    {
        Assert.True(line > 0);
        Assert.InRange(MathF.Abs(DeepDungeonGaze.Difference(requested, following) * 180f / MathF.PI - recordedError), 0, .011f);
        // A multi-eye heading by itself cannot reconstruct the actual bearings.
        if (directions != 1) { Assert.False(stone); return; }
        uint name = action == 32762 ? 12218u : 12210u;
        Cast((uint)action, name, -MathF.Sin(requested) * 5, -MathF.Cos(requested) * 5, 0);
        var turn = Tick(floor:floor, heading:following)!.Value;
        Assert.InRange(DeepDungeonGaze.Difference(turn.Heading, requested), 0, .001f);
        float readbackMargin = _guard.Margin(following);
        Assert.Equal(recordedError > 135, readbackMargin < 0);
        if (stone) Assert.True(readbackMargin < 0 && action == 32762);
        var feedback = new GazeFacingPolicy();
        var first = feedback.Observe(1, turn, _now, following, readbackMargin, false, false);
        if (readbackMargin > .15f) { Assert.False(first.Correct); return; }
        Assert.True(first.Native);
        feedback.Sent(_now, first, true, requested, _guard.Margin(requested));
        var retry = feedback.Observe(1, turn, _now.AddMilliseconds(20), following, readbackMargin, false, false);
        Assert.True(retry.CounterRebound && retry.Correct);
        Assert.Equal(1, feedback.Rebounds);
        Assert.False(retry.Native);
        Assert.True(MechanicExecutionController.CanCounterRebound(true,true,false,following,following,readbackMargin,false));
        feedback.Sent(_now.AddMilliseconds(20), retry, false, requested, _guard.Margin(requested));
        // Simulate the corrected direction being retained. A permanently
        // overwriting client is separately tested and must not report success.
        Assert.False(feedback.Observe(1, turn, _now.AddMilliseconds(50), requested, _guard.Margin(requested), false, false).Correct);
        Assert.True(feedback.FollowingMargin > 0);
    }

    [Theory]
    [InlineData(1,14,562,6351,4997,false,true)]
    [InlineData(1,22,563,6356,5003,false,true)]
    [InlineData(1,125,600,6356,5388,false,false)]
    [InlineData(1,35,564,6379,5023,false,false)]
    [InlineData(1,50,565,6403,5038,true,true)]
    [InlineData(1,51,593,6939,5299,false,false)]
    [InlineData(1,151,603,6939,5429,false,false)]
    [InlineData(1,54,593,6953,5308,false,true)]
    [InlineData(1,153,603,6953,5437,false,true)]
    [InlineData(1,65,594,6957,5313,false,false)]
    [InlineData(1,166,604,6957,5441,false,false)]
    [InlineData(1,135,601,7034,5408,false,false)]
    [InlineData(1,135,601,6444,5408,false,false)]
    [InlineData(1,147,602,7043,5420,false,false)]
    [InlineData(1,193,607,7043,5420,false,false)]
    [InlineData(2,6,770,6351,7268,false,false)]
    [InlineData(2,6,770,11973,7268,false,false)]
    [InlineData(2,15,771,12322,7281,false,true)]
    [InlineData(2,20,771,11900,7481,true,true)]
    [InlineData(2,21,772,12174,7288,false,true)]
    [InlineData(2,27,772,12190,7296,false,false)]
    [InlineData(2,36,782,12357,7313,false,true)]
    [InlineData(2,50,773,11922,7485,true,true)]
    [InlineData(2,51,783,12397,7337,false,false)]
    [InlineData(2,66,774,12416,7347,false,true)]
    [InlineData(2,71,784,12261,7362,false,true)]
    [InlineData(2,81,775,12442,7368,false,true)]
    [InlineData(2,94,785,12281,7584,false,false)]
    [InlineData(3,7,1099,32386,12114,false,false)]
    [InlineData(3,21,1101,32427,12142,false,false)]
    [InlineData(3,31,1102,32437,12149,false,true)]
    [InlineData(3,34,1102,32448,12155,false,false)]
    [InlineData(3,65,1105,32967,12190,false,false)]
    [InlineData(3,75,1106,32667,12206,false,true)]
    [InlineData(3,81,1107,32731,12212,false,true)]
    [InlineData(3,81,1107,32761,12218,false,true)]
    [InlineData(3,81,1107,32762,12218,false,true)]
    [InlineData(3,83,1107,32737,12210,false,true)]
    [InlineData(3,94,1108,32915,12228,false,true)]
    [InlineData(3,95,1108,32896,12227,false,true)]
    [InlineData(3,1,1099,32721,12322,false,true)]
    [InlineData(3,1,1099,32722,12322,false,true)]
    [InlineData(3,1,1099,32723,12322,false,true)]
    [InlineData(3,11,1100,32721,12322,false,true)]
    [InlineData(3,11,1100,32722,12322,false,true)]
    [InlineData(3,11,1100,32723,12322,false,true)]
    [InlineData(3,21,1101,32721,12322,false,true)]
    [InlineData(3,21,1101,32722,12322,false,true)]
    [InlineData(3,21,1101,32723,12322,false,true)]
    [InlineData(3,31,1102,32721,12322,false,true)]
    [InlineData(3,31,1102,32722,12322,false,true)]
    [InlineData(3,31,1102,32723,12322,false,true)]
    [InlineData(3,41,1103,32721,12322,false,true)]
    [InlineData(3,41,1103,32722,12322,false,true)]
    [InlineData(3,41,1103,32723,12322,false,true)]
    [InlineData(3,51,1104,32721,12322,false,true)]
    [InlineData(3,51,1104,32722,12322,false,true)]
    [InlineData(3,51,1104,32723,12322,false,true)]
    [InlineData(3,61,1105,32721,12322,false,true)]
    [InlineData(3,61,1105,32722,12322,false,true)]
    [InlineData(3,61,1105,32723,12322,false,true)]
    [InlineData(3,71,1106,32721,12322,false,true)]
    [InlineData(3,71,1106,32722,12322,false,true)]
    [InlineData(3,71,1106,32723,12322,false,true)]
    [InlineData(3,81,1107,32721,12322,false,true)]
    [InlineData(3,81,1107,32722,12322,false,true)]
    [InlineData(3,81,1107,32723,12322,false,true)]
    [InlineData(3,91,1108,32721,12322,false,true)]
    [InlineData(3,91,1108,32722,12322,false,true)]
    [InlineData(3,91,1108,32723,12322,false,true)]
    [InlineData(4,38,1284,44687,14143,false,false)]
    [InlineData(4,85,1289,44782,14214,false,false)]
    [InlineData(4,96,1290,44355,14221,false,false)]
    [InlineData(4,67,1287,0,0,false,true)]
    [InlineData(1,50,565,0,0,true,true)]
    [InlineData(2,20,771,0,0,true,true)]
    [InlineData(3,31,1102,0,0,false,true)]
    [InlineData(3,81,1107,0,0,false,true)]
    public void Handoff_matrix(int dungeon, int floor, int zone, int action, int name, bool boss, bool active)
    {
        _world.CurrentZone = (ushort)zone;
        if (action == 0) _hints.ForbiddenDirections.Add((new(0), new(MathF.PI/4), _now.AddSeconds(.6)));
        else Cast((uint)action, (uint)name);
        var result = Tick((uint)dungeon, floor, module:boss);
        Assert.Equal(active, result != null);
        if (active) Assert.Equal((uint)action, result!.Value.Action);
    }

    [Theory]
    [InlineData(1,50,565,6403)]
    [InlineData(2,20,771,11900)]
    [InlineData(2,50,773,11922)]
    public void Real_boss_readback_does_not_require_active_module_or_change_orbit(int dungeon,int floor,int zone,int action)
    {
        _world.CurrentZone = (ushort)zone;
        Cast((uint)action, 0);
        Assert.True(DeepDungeonBossPolicy.UsesSpin((uint)dungeon,floor,FarmingMode.DeepProgression));
        Assert.False(DeepDungeonBossPolicy.UsesSpin((uint)dungeon,floor,FarmingMode.Hoard));
        Assert.NotNull(Tick((uint)dungeon, floor, module:false));
        Assert.NotNull(Tick((uint)dungeon, floor, module:true));
        _hints.ForbiddenDirections.Add((new(0), new(MathF.PI/4), _now.AddSeconds(.6)));
        Assert.Null(Tick((uint)dungeon, floor-1, module:true));
    }

    [Fact]
    public void Single_target_ignores_party_unknown_retarget_and_bad_module_hint()
    {
        _world.CurrentZone = 562;
        var cobra = Cast(6351, 4997, target:Self+1);
        _hints.ForbiddenDirections.Add((new(0), new(MathF.PI/4), _now.AddSeconds(.7)));
        Assert.Null(Tick(1,14));
        cobra.CastInfo!.TargetID = 0;
        Assert.Null(Tick(1,14,5));
        cobra.CastInfo.TargetID = Self;
        Assert.Equal(6351u, Tick(1,14,10)!.Value.Action);
        cobra.CastInfo.TargetID = Self+2;
        Assert.Null(Tick(1,14,15));
        _world.CurrentZone = 599;
        cobra.NameID = 5382;
        cobra.CastInfo.TargetID = Self;
        Assert.Null(Tick(1,114,20));
    }

    [Theory]
    [InlineData(1,22,563,6356,5003)]
    [InlineData(3,94,1108,32915,12228)]
    public void Cone_misses_side_and_back_even_with_stale_direction(int dungeon,int floor,int zone,int action,int name)
    {
        _world.CurrentZone = (ushort)zone;
        var a = Cast((uint)action, (uint)name);
        Assert.NotNull(Tick((uint)dungeon, floor));
        _hints.ForbiddenDirections.Add((new(0), new(MathF.PI/4), _now.AddSeconds(.7)));
        a.CastInfo!.Rotation = new(0);
        Assert.Null(Tick((uint)dungeon, floor, 10));
        a.CastInfo.Rotation = new(.7f);
        Assert.Null(Tick((uint)dungeon, floor, 20));
    }

    [Fact]
    public void Otter_does_not_turn_away_from_its_cure()
    {
        _world.CurrentZone = 782;
        Cast(12357,7313);
        Assert.NotNull(Tick(2,37));
        _hints.ForbiddenDirections.Add((new(0), new(MathF.PI/4), _now.AddSeconds(.7)));
        Assert.Null(Tick(2,37,20,otter:true));
    }

    [Fact]
    public void An_unknown_cast_does_not_command_a_turn_but_a_real_direction_has_its_own_evidence()
    {
        _world.CurrentZone = 1290;
        Cast(44355, 14221);
        Assert.Null(Tick(4,96));
        _hints.ForbiddenDirections.Add((new(0), new(MathF.PI/4), _now.AddSeconds(.7)));
        Assert.Equal(44355u, Tick(4,96,10)!.Value.Action);
        Assert.Null(Tick(4,96,401,hintsMs:0));
    }

    [Fact]
    public void A_late_receipt_cannot_hide_a_second_cast_and_does_not_extend_any_other_eyes()
    {
        _world.CurrentZone = 1108;
        var fear = Cast(32896,12227);
        var other = Cast(32915,12228,z:-6);
        other.CastInfo!.Rotation = new(0);
        Assert.Equal(2,Tick(3,96)!.Value.Count);
        _guard.ObserveEffect(fear.InstanceID,32896,_now.AddMilliseconds(400),MathF.PI/2);
        _guard.ObserveEffect(other.InstanceID,32915,_now.AddMilliseconds(530),MathF.PI/2);
        fear.CastInfo = other.CastInfo = null;
        Assert.Equal(2,Tick(3,96,600)!.Value.Count);
        var single = Tick(3,96,900)!.Value;
        Assert.Equal(32896u,single.Action);
        Assert.Equal(1,single.Count);
        Assert.Equal(32896u,Tick(3,96,1700)!.Value.Action);
        Assert.Null(Tick(3,96,1751));
    }

    [Fact]
    public void Do_not_turn_for_a_ground_aoe_barely_similar_in_name()
    {
        _world.CurrentZone = 1287;
        Cast(44746,14186);
        _hints.ForbiddenDirections.Add((new(0),new(MathF.PI/4),_now.AddSeconds(.65)));
        _hints.AddForbiddenZone(new SDCone(new(0,3),10,new(MathF.PI),new(MathF.PI/4)),_now.AddSeconds(.7));
        Assert.Null(Tick(4,68));
        Assert.Single(_hints.ForbiddenZones);
        _world.CurrentZone = 1290;
        _hints.Clear();
        Cast(44354,14221);
        Assert.Null(Tick(4,98));
    }

    [Fact]
    public void An_inverse_direction_is_not_a_regular_eye_and_a_stale_hint_is_ignored()
    {
        _hints.ForbiddenDirections.Add((new(0),new(MathF.PI*.75f),_now.AddSeconds(.7)));
        var t=Tick()!.Value;
        Assert.InRange(t.Margin,.78f,.79f);
        Assert.Null(Tick(ms:360,hintsMs:0));
        Assert.Null(Tick(ms:365,hintsMs:370));
        _hints.Clear();
        _hints.ForbiddenDirections.Add((new(0),new(.32f),_now.AddSeconds(.7)));
        Assert.Null(Tick(ms:450));
    }

    [Fact]
    public void Bearing_is_recomputed_and_generic_hint_cannot_strip_caster_id_during_settlement()
    {
        var caster = Cast(32762,12218,0,12,target:0);
        var t = Tick()!.Value;
        Assert.True(_guard.Margin(0)<0);
        var fromSide = Tick(ms:10,pos:new(8,12))!.Value;
        Assert.True(DeepDungeonGaze.Difference(t.Heading,fromSide.Heading)>1.5f);
        caster.CastInfo!.ElapsedTime=4.98f;
        Tick(ms:300);
        _guard.ObserveEffect(caster.InstanceID,32762,_now.AddMilliseconds(380),MathF.PI);
        caster.CastInfo=null;
        _hints.ForbiddenDirections.Add((new(0),new(MathF.PI/4),_now.AddMilliseconds(605)));
        Assert.Equal(32762u,Tick(ms:395)!.Value.Action);
        Assert.Equal(caster.InstanceID,_guard.Source);
        _hints.Clear();
        Assert.Null(Tick(ms:731));
    }

    [Fact]
    public void Cancellation_manual_input_stuck_cast_and_death_are_bounded()
    {
        var eye=Cast(32762,12218);
        Tick();
        eye.CastInfo=null;
        Assert.Null(Tick(ms:215));
        eye=Cast(32762,12218);
        var turn=Tick(ms:250)!.Value;
        var loop=new GazeFacingPolicy();
        Assert.False(loop.Observe(1,turn,_now,0,-.78f,true,false).Correct);
        Assert.True(loop.Observe(1,turn,_now.AddMilliseconds(12),0,-.78f,false,false).Native);
        Assert.Null(Tick(ms:2000));
        eye.IsDead=true;
        Assert.Null(Tick(ms:2001));
        _guard.Reset("transition");
        Assert.Null(_guard.Current);
        Assert.Equal(0UL,_guard.Source);
    }

    [Fact]
    public void Disputed_variants_without_a_confirmed_source_and_foreign_instances_are_passive()
    {
        Cast(32723,12218);
        Assert.Null(Tick());
        _world.CurrentZone=770;
        Cast(6351,7268);
        _hints.ForbiddenDirections.Add((new(0),new(MathF.PI/4), _now.AddSeconds(.7)));
        Assert.Null(Tick(2,6,5));
        Assert.Null(Tick(3,6,10));
        Assert.Null(Tick(2,87,15));
        Assert.Null(Tick(2,0,20));
        _world.CurrentZone=1333;
        Assert.Null(Tick(4,1,25));
    }

    [Fact]
    public void Conflicting_sectors_do_not_pretend_success_or_erase_ground_hazards()
    {
        Cast(32762,12218);
        Cast(32761,12218,0,-7);
        Cast(32737,12210,7,0);
        Cast(32731,12212,-4,0);
        _hints.AddForbiddenZone(new SDCircle(default,7),_now.AddSeconds(.5));
        Assert.Equal(4,Tick()!.Value.Count);
        Assert.True(_guard.Conflict);
        Assert.Single(_hints.ForbiddenZones);
        Assert.False(MechanicExecutionController.CanCounterRebound(true,true,false,1,1,-.2f,true));
    }

    [Fact]
    public void Gaze_preserves_sprint_and_healing_items_not_attacks_or_other_restrictions()
    {
        const FFXIVClientStructs.FFXIV.Client.Game.ActionType action = FFXIVClientStructs.FFXIV.Client.Game.ActionType.Action;
        Assert.False(MechanicActionGate.Blocked(false,true,action,3));
        Assert.False(MechanicActionGate.Blocked(false,true,FFXIVClientStructs.FFXIV.Client.Game.ActionType.Item,20309));
        Assert.True(MechanicActionGate.Blocked(false,true,action,153));
        Assert.True(MechanicActionGate.Blocked(false,true,action,3,itemPause:true));
        Assert.True(MechanicActionGate.Blocked(true,true,action,3));
        Assert.True(MechanicActionGate.Blocked(true,false,action,3));
    }

    [Fact]
    public void No_motion_target_writes_while_moving_manual_unknown_or_not_overwritten()
    {
        Assert.False(MechanicExecutionController.CanCounterRebound(true,false,false,1,1,-.2f,false));
        Assert.False(MechanicExecutionController.CanCounterRebound(true,true,true,1,1,-.2f,false));
        Assert.False(MechanicExecutionController.CanCounterRebound(false,true,false,1,1,-.2f,false));
        Assert.False(MechanicExecutionController.CanCounterRebound(true,true,false,1,null,-.2f,false));
        Assert.False(MechanicExecutionController.CanCounterRebound(true,true,false,1,float.NaN,-.2f,false));
        Assert.False(MechanicExecutionController.CanCounterRebound(true,true,false,1,2,-.2f,false));
        Assert.False(MechanicExecutionController.CanCounterRebound(true,true,false,1,1,.5f,false));
        Assert.False(GazeMotionCompat.Correct(0,1,2));
        Assert.Null(GazeMotionCompat.Read(0));
    }

    [Fact]
    public void Persistent_overwrite_is_reported_not_assumed_correct_and_native_requests_are_throttled()
    {
        var fb=new GazeFacingPolicy();
        Cast(32762,12218);
        var turn=Tick()!.Value;
        int native=0;
        for (int ms=0;ms<900;ms+=4)
        {
            var at=_now.AddMilliseconds(ms);
            var step=fb.Observe(1,turn,at,0,_guard.Margin(0),false,false);
            if (!step.Correct) continue;
            if (step.Native) ++native;
            fb.Sent(at,step,step.Native,turn.Heading,_guard.Margin(turn.Heading));
        }
        Assert.InRange(native,5,14);
        Assert.True(fb.Rebounds>5 && fb.FollowingMargin < 0 && fb.CheckedFrames==fb.UnsafeFrames);
    }

    [Fact]
    public void Trace_captures_actual_receipt_margin_and_late_status_without_delaying_output()
    {
        var eye=Cast(32762,12218);
        eye.CastInfo!.ElapsedTime=4.92f;
        ActorStatus baseline = new(50,0,_now.AddSeconds(5),Self);
        Tick();
        _guard.Trace(_now,[baseline],null);
        for(int i=1;i<=30;i++)
        {
            Tick(ms:i);
            _guard.Trace(_now.AddMilliseconds(i),[baseline],null);
        }
        _guard.ObserveEffect(eye.InstanceID,32762,_now.AddMilliseconds(120),0,true);
        _guard.ObserveEffect(eye.InstanceID,32762,_now.AddMilliseconds(130),MathF.PI,false);
        eye.CastInfo=null;
        Tick(ms:140);
        _guard.Trace(_now.AddMilliseconds(140),[baseline],null);
        Assert.NotNull(Tick(ms:480));
        Assert.Null(Tick(ms:1500));
        _guard.Trace(_now.AddMilliseconds(1520),[baseline,new ActorStatus(1,0,_now.AddSeconds(20),eye.InstanceID)],null);
        Assert.Null(Tick(ms:3600));
        List<JsonElement> rows=[];
        while (_guard.TryReadTrace(out var row)) rows.Add(JsonSerializer.SerializeToElement(row));
        Assert.InRange(rows.Count,4,6);
        var e=Assert.Single(rows,x=>x.GetProperty("phase").GetString()=="outcome");
        Assert.True(e.GetProperty("ReceiptMargin").GetSingle()<0);
        Assert.True(e.GetProperty("HitList").GetBoolean());
        Assert.Equal(1,e.GetProperty("newStatusIds").GetArrayLength());
        Assert.Equal(1,e.GetProperty("newStatusIds")[0].GetInt32());
    }

    [Theory]
    [InlineData(FsdRotationState.Unknown,2)]
    [InlineData(FsdRotationState.Off,0)]
    [InlineData(FsdRotationState.On,2)]
    public void Rotation_edges_pause_once_resume_only_when_owned_and_honor_other_restrictions(FsdRotationState initial, int count)
    {
        var calls=new List<bool>();
        var rotation=new FsdRotationController(_=>initial,(_,enable,_)=>{calls.Add(enable);return true;});
        var settings=new FsdRotationSettings{ Provider=FsdRotationProvider.AEAssist4 };
        var state=new DeepDungeonStateSnapshot(true,true,true,3,83,DeepDungeonFloorKind.Mob,false,1);
        void Step(bool gaze, bool other=false) => rotation.UpdateWithGaze(true,FarmingMode.DeepProgression,in state,
            true,settings,suppressOutput:other,gazePause:gaze);
        Step(false);
        calls.Clear();
        Step(true);
        Step(true);
        Step(false,true);
        Assert.DoesNotContain(true,calls);
        Step(false);
        Step(false);
        Assert.Equal(count,calls.Count);
        if (count==2) Assert.Equal(new[] {false,true},calls);
    }

    [Fact]
    public void Neutral_eyes_and_a_secondary_deepeye_do_not_steal_target_or_remove_existing_evasion()
    {
        var eye=Cast(32762,12218,7,5,0);
        var deep=Cast(32737,12210,-4,3,0);
        deep.CastInfo!.ElapsedTime=3;
        var ground=Cast(32749,12215,0,-4);
        ground.CastInfo!.Rotation=new(0);
        EoHighFloorHints.Inject(_hints,_world);
        var original=Assert.Single(_hints.ForbiddenZones).shapeDistance;
        Assert.Equal(32762u,Tick()!.Value.Action);
        Assert.Equal(deep.InstanceID,_guard.CloseDeepeye());
        Assert.False(eye.InCombat);
        deep.CastInfo.ElapsedTime=4.6f;
        Assert.Equal(2,Tick(ms:100)!.Value.Count);
        Assert.Same(original,Assert.Single(_hints.ForbiddenZones).shapeDistance);
        deep.PosRot=new(12,0,-5,0);
        Tick(ms:110);
        Assert.Equal(0UL,_guard.CloseDeepeye());
        deep.CastInfo=null;
        Tick(ms:120);
        Assert.Equal(0UL,_guard.CloseDeepeye());
    }

    [Fact]
    public void Effect_facing_uses_live_bearing_and_delayed_fear_survives_caster_death()
    {
        _world.CurrentZone=1108;
        var actor=Cast(32896,12227);
        Tick(3,98);
        _guard.Trace(_now,[],null);
        _guard.ObserveEffect(actor.InstanceID,32896,_now.AddMilliseconds(350),MathF.PI,true,MathF.PI);
        actor.IsDead=true;
        Assert.NotNull(Tick(3,98,500));
        _guard.Trace(_now.AddMilliseconds(500),[],null);
        Assert.NotNull(Tick(3,98,1610));
        Assert.Null(Tick(3,98,1710));
        List<JsonElement> data=[];
        while (_guard.TryReadTrace(out var row)) data.Add(JsonSerializer.SerializeToElement(row));
        var receipt=Assert.Single(data,q=>q.GetProperty("phase").GetString()=="receipt");
        Assert.True(receipt.GetProperty("ReceiptMargin").GetSingle()<0);
        Assert.Equal(MathF.PI,receipt.GetProperty("ReceiptBearing").GetSingle());
    }

    [Fact]
    public void A_temporary_provider_refusal_cannot_stop_floor_evasion_but_actual_failures_still_stop()
    {
        var trace=new List<FsdRotationControlEvent>();
        int calls=0;
        var rotation=new FsdRotationController(_=>FsdRotationState.On,(_,_,_)=> ++calls==1,trace.Add);
        var settings=new FsdRotationSettings{Provider=FsdRotationProvider.AEAssist4};
        var state=new DeepDungeonStateSnapshot(true,true,true,3,83,DeepDungeonFloorKind.Mob,false,1);
        rotation.UpdateWithGaze(true,FarmingMode.DeepProgression,in state,true,settings);
        rotation.UpdateWithGaze(true,FarmingMode.DeepProgression,in state,true,settings,gazePause:true);
        Assert.Equal("gaze-pause-declined",trace[^1].Reason);
        Assert.Null(rotation.FailedProvider);
        rotation.UpdateWithGaze(true,FarmingMode.DeepProgression,in state,true,settings);
        Assert.Equal(2,calls);
        rotation.UpdateWithGaze(true,FarmingMode.DeepProgression,in state,true,settings,suppressOutput:true);
        Assert.Equal(FsdRotationProvider.AEAssist4,rotation.FailedProvider);
    }

    [Fact]
    public void Same_frame_check_cannot_cancel_a_valid_safe_turn_or_steal_keyboard_or_orbit()
    {
        Assert.True(MechanicExecutionController.NeedsLateCorrection(.8f,-.2f,false,true,false,false));
        Assert.False(MechanicExecutionController.NeedsLateCorrection(.8f,.2f,false,true,false,false));
        Assert.False(MechanicExecutionController.NeedsLateCorrection(.8f,-.2f,true,true,false,false));
        Assert.False(MechanicExecutionController.NeedsLateCorrection(.8f,-.2f,false,false,false,false));
        Assert.False(MechanicExecutionController.NeedsLateCorrection(.8f,-.2f,false,true,true,false));
        Assert.False(MechanicExecutionController.NeedsLateCorrection(.8f,-.2f,false,true,false,true));
    }

    [Fact]
    public void Safe_eyes_are_directional_only_while_ordinary_blast_and_zaghnal_protection_remain()
    {
        _world.CurrentZone=1108;
        Cast(32896,12227,0,6);
        Cast(32913,12228,0,-3).CastInfo!.Rotation=new(0);
        var escape=new DeepDungeon.Fsd.Dalamud.Runtime.Floor.ZaghnalEscape();
        var player=new System.Numerics.Vector3(0,0,0);
        var blast=new DeepDungeon.Fsd.Dalamud.Runtime.Floor.ZaghnalEscape.Circle(new(37,0,0),30);
        Assert.True(escape.PrepareLocalDodge([blast],player));
        EoHighFloorHints.Inject(_hints,_world);
        Assert.NotNull(Tick(3,96));
        var snap=escape.ProtectLocalPlan(EoHighFloorHints.Capture(1108,_now,default,_hints,false,_world))!;
        Assert.Single(snap.Hazards);
        Assert.Single(snap.StaticObstacles);
        Assert.True(snap.Hazards[0].Shape.Contains(default));
        Assert.True(snap.StaticObstacles[0].Contains(new(14,0)));
        Assert.NotNull(_guard.Current);
    }

    [Theory]
    [InlineData(81,1.149f,2.021f)]
    [InlineData(81,1.143f,2.062f)]
    [InlineData(83,1.149f,2.072f)]
    [InlineData(84,1.143f,2.169f)]
    public void Unstable_demon_eye_spans_recorded_risk_without_sliding_forever(int floor,float remaining,float late)
    {
        var eye=Cast(32762,12218);
        eye.CastInfo!.ElapsedTime=5.3f-remaining;
        Assert.NotNull(Tick(floor:floor));
        eye.CastInfo.ElapsedTime=5;
        Tick(floor:floor,ms:1050,heading:0);
        _guard.ObserveEffect(eye.InstanceID,32762,_now.AddSeconds(1.12),0);
        eye.CastInfo=null;
        Assert.NotNull(Tick(floor:floor,ms:(int)(1000*late)));
        Assert.Null(Tick(floor:floor,ms:2260));
    }

    [Fact]
    public void Stable_demon_eye_does_not_pay_extra_recovery_time()
    {
        var eye=Cast(32762,12218);
        Tick(heading:MathF.PI);
        eye.CastInfo!.ElapsedTime=5;
        Tick(ms:400,heading:MathF.PI);
        _guard.ObserveEffect(eye.InstanceID,32762,_now.AddMilliseconds(530),MathF.PI);
        eye.CastInfo=null;
        Assert.NotNull(Tick(ms:820,heading:MathF.PI));
        Assert.Null(Tick(ms:890,heading:MathF.PI));
    }

    // 20261230-032619 F81. The old guard's release was 319–349 ms
    // before the corresponding stone messages. No server frame is inferred.
    [Theory]
    [InlineData(1.14650f, -1.6337452f, 1.5078477f, 1138, 1830)]
    [InlineData(1.14405f, -1.8958964f, 1.2456963f, 1151, 1845)]
    public void Orthos_F81_unstable_readback_keeps_guard_across_late_32761(
        float remaining, float requested, float rebound, int castGone, int statusSeen)
    {
        var eye=Cast(32761,12218,-5*MathF.Sin(requested),-5*MathF.Cos(requested));
        eye.CastInfo!.ElapsedTime=5.3f-remaining;
        Assert.NotNull(Tick(floor:81,heading:rebound));
        eye.CastInfo.ElapsedTime=5;
        Tick(floor:81,ms:castGone-1,heading:rebound);
        Assert.True(_guard.Margin(rebound)<0);
        eye.CastInfo=null;
        Assert.NotNull(Tick(floor:81,ms:statusSeen,heading:rebound));
        Assert.Null(Tick(floor:81,ms:2100,heading:requested));
    }

    [Fact]
    public void Orthos_F81_safe_32761_receipt_releases_on_the_regular_schedule()
    {
        var eye=Cast(32761,12218);
        Tick(floor:81,heading:MathF.PI);
        eye.CastInfo!.ElapsedTime=5;
        Tick(floor:81,ms:400,heading:MathF.PI);
        _guard.ObserveEffect(eye.InstanceID,32761,_now.AddMilliseconds(530),MathF.PI);
        eye.CastInfo=null;
        Assert.NotNull(Tick(floor:81,ms:820,heading:MathF.PI));
        Assert.Null(Tick(floor:81,ms:890,heading:MathF.PI));
    }
}
