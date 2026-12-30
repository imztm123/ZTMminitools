using BossMod;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Encounter;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using System.Runtime.CompilerServices;
using NativeAction = FFXIVClientStructs.FFXIV.Client.Game.ActionType;
using Xunit;

namespace FsdInteractionChecks;

public class EoGazeTests
{
    private readonly WorldState world = (WorldState)RuntimeHelpers.GetUninitializedObject(typeof(WorldState));
    private readonly DeepDungeonGaze guard = new();
    private readonly AIHints hints = new();
    private readonly DateTime now = DateTime.UtcNow;

    public EoGazeTests()
    {
        typeof(WorldState).GetField("Actors")!.SetValue(world,new ActorState());
        world.CurrentZone = 1107;
    }

    private Actor Cast(uint action, float x, float z, float elapsed=4.3f)
    {
        var a = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
        a.InstanceID = (ulong)world.Actors.Actors.Count+1;
        a.Type=ActorType.Enemy;
        if (action is 32721 or 32722 or 32723) a.NameID=12322;
        a.PosRot=new(x,0,z,0);
        a.CastInfo = new ActorCastInfo { Action = new(BossMod.ActionType.Spell,action), Rotation = Angle.FromDirection(new WDir(-x,-z)), TotalTime=5, ElapsedTime=elapsed };
        world.Actors.Actors.Add(a.InstanceID,a);
        return a;
    }

    private DeepDungeonGaze.Turn? Tick(int floor=84, int ms=0, uint dungeon=3, bool boss=false) =>
        guard.Update(world,dungeon,floor,boss,default,0,now.AddMilliseconds(ms),hints,now);

    [Theory]
    [InlineData(1111)]
    [InlineData(1100)]
    public void Fitter_holds_through_observed_delayed_effect_and_rearms_for_the_same_caster(int delayMs)
    {
        world.CurrentZone=1108;
        const float away=-0.20997477f;
        var mob=Cast(32896,-5.52f*MathF.Sin(away),-5.52f*MathF.Cos(away),0.5f);
        mob.CastInfo!.TotalTime=3.5f;
        Assert.Null(Tick(96));
        mob.CastInfo.ElapsedTime=1.1f;
        var turn=Tick(96,1100)!.Value;
        Assert.InRange(MathF.Abs(turn.Heading-away),0,0.0001f);
        Assert.Equal(mob.InstanceID,guard.Source);
        mob.CastInfo.ElapsedTime=3.4f;
        Assert.NotNull(Tick(96,3400));
        guard.ObserveEffect(99,32896,now.AddMilliseconds(3474),away);
        Assert.Null(guard.FearReceiptUtc);
        guard.ObserveEffect(mob.InstanceID,32896,now.AddMilliseconds(3474),away);
        Assert.Equal(away,guard.FacingAtReceipt);
        mob.CastInfo.EventHappened=true;
        hints.ForbiddenDirections.Add((new Angle(away+MathF.PI),new Angle(MathF.PI/4),now.AddMilliseconds(3520)));
        guard.Update(world,3,96,false,default,away,now.AddMilliseconds(3500),hints,now.AddMilliseconds(3500));
        hints.Clear();
        mob.CastInfo=null;
        Assert.Equal(32896u,Tick(96,3834)!.Value.Action);
        Assert.Equal(32896u,Tick(96,3474+delayMs)!.Value.Action);
        guard.ObserveEffect(mob.InstanceID,32896,now.AddMilliseconds(4600),away);
        Assert.Null(Tick(96,4900)); // duplicate receipt must not extend the pause
        mob.CastInfo=new ActorCastInfo { Action=new(BossMod.ActionType.Spell,32896),TotalTime=3.5f,ElapsedTime=1.1f };
        Assert.NotNull(Tick(96,27100));
        Assert.Null(guard.FearReceiptUtc);
        mob.CastInfo=null;
        Assert.Null(Tick(96,27500)); // early interruption
    }

    [Fact]
    public void Late_cast_gap_is_bounded_and_never_leaks_to_next_floor()
    {
        world.CurrentZone=1108;
        var mob=Cast(32896,5,0,4.95f);
        Assert.NotNull(Tick(96));
        mob.CastInfo=null;
        Assert.NotNull(Tick(96,1100));
        Assert.Null(Tick(96,1400));
        mob=Cast(32896,5,0,4.95f);
        Assert.NotNull(Tick(96,1500));
        mob.CastInfo=null;
        Assert.Null(Tick(97,1510));
        Assert.Null(Tick(99,1520,boss:true));
    }

    [Fact]
    public void Native_fear_refresh_is_one_shot_and_yields_to_manual_movement()
    {
        Assert.True(MechanicExecutionController.RefreshFearFacing(32896,0.78f,false,false));
        Assert.False(MechanicExecutionController.RefreshFearFacing(32896,0.78f,false,true));
        Assert.False(MechanicExecutionController.RefreshFearFacing(32896,0.78f,true,false));
        Assert.False(MechanicExecutionController.RefreshFearFacing(32896,2,false,false));
        Assert.False(MechanicExecutionController.RefreshFearFacing(32915,0.78f,false,false));
    }

    [Fact]
    public void Naked_soul_turns_toward_the_opposite_point_early_on_the_recorded_floor()
    {
        world.CurrentZone=1108;
        var player=new System.Numerics.Vector3(-381.58603f,0.27326465f,233.538f);
        var mob=new System.Numerics.Vector3(-385.18353f,2.1f,228.99207f);
        var actor=Cast(32915,mob.X,mob.Z,0.2f);
        actor.CastInfo!.Rotation=Angle.FromDirection(new WDir(player.X-mob.X,player.Z-mob.Z));
        actor.CastInfo.TotalTime=3;
        DeepDungeonGaze.Turn? Look() => guard.Update(world,3,94,false,new(player.X,player.Z),0,now,hints,now);
        Assert.Null(Look());
        actor.CastInfo.ElapsedTime=1;
        var turn=Look()!.Value;
        Assert.InRange(turn.Heading,0.6694f,0.6696f);
        var point=MechanicExecutionController.FacingPoint(player,turn.Heading);
        Assert.Equal(player.Y,point.Y);
        Assert.True(System.Numerics.Vector3.Dot(point-player,mob-player)<-28);
        Assert.True(MechanicExecutionController.NeedsFacing(turn.Heading+MathF.PI,turn.Heading));
        Assert.False(MechanicExecutionController.NeedsFacing(0.6694555f,turn.Heading));
        Assert.False(MechanicExecutionController.NeedsFacing(turn.Heading-MathF.Tau,turn.Heading));
        Assert.False(MechanicExecutionController.NeedsFacing(float.NaN,turn.Heading));
        guard.Reset();
        actor.CastInfo.Action = new(BossMod.ActionType.Spell,32913);
        Assert.Null(Look());
    }

    [Theory]
    [InlineData(32761,84,33)]
    [InlineData(32762,81,33)]
    [InlineData(32731,82,5)]
    [InlineData(32737,85,20)]
    [InlineData(32915,95,20)]
    [InlineData(32896,97,30)]
    [InlineData(32721,98,60)]
    [InlineData(32722,88,60)]
    [InlineData(32723,94,60)]
    public void Neutral_cast_without_forbidden_zones_faces_away_only_near_snapshot(int action,int floor,int range)
    {
        world.CurrentZone = (ushort)(floor<90 ? 1107 : 1108);
        var a = Cast((uint)action,0,range,1);
        Assert.Null(Tick(floor));
        a.CastInfo!.ElapsedTime=4.3f;
        a.PosRot=new(0,0,range+2,0);
        Assert.Null(Tick(floor));
        a.PosRot=new(0,0,range,0);
        var turn = Tick(floor)!.Value;
        Assert.Equal((uint)action,turn.Action);
        Assert.True(MathF.Cos(turn.Heading)<-0.99f);
        Assert.True(turn.Margin>MathF.PI/2);
        a.CastInfo=null;
        Assert.NotNull(Tick(floor,150));
        Assert.Null(Tick(floor,400));
    }

    [Fact]
    public void Two_opposing_eyes_leave_a_side_facing_and_do_not_remove_the_ground_aoe()
    {
        Cast(32761,0,20);
        Cast(32762,0,-22);
        hints.ForbiddenDirections.Add((new Angle(0),new Angle(MathF.PI/4),now.AddMilliseconds(600)));
        hints.AddForbiddenZone(new SDCircle(default,6),now.AddSeconds(1));
        var turn=Tick()!.Value;
        Assert.Equal(2,turn.Count);
        Assert.InRange(MathF.Abs(MathF.Cos(turn.Heading)),0,0.0001f);
        Assert.True(turn.Margin>0.7f);
        Assert.Single(hints.ForbiddenZones);
        Assert.Equal(turn.Heading,Tick(ms:100)!.Value.Heading);
    }

    [Fact]
    public void Fresh_direction_only_hints_work_without_AOE_or_selected_enemy_and_expire()
    {
        hints.ForbiddenDirections.Add((new Angle(MathF.PI/2),new Angle(MathF.PI/4),now.AddSeconds(1)));
        Assert.Empty(hints.ForbiddenZones);
        Assert.True(MathF.Sin(Tick()!.Value.Heading)<-0.99f);
        Assert.Null(Tick(ms:500));
    }

    [Fact]
    public void No_sticky_gaze_after_zone_floor_boss_or_cancel()
    {
        var eye=Cast(32761,4,0);
        Assert.NotNull(Tick());
        Assert.Null(Tick(boss:true));
        Assert.Null(Tick(dungeon:1));
        Assert.Null(Tick(90));
        Assert.Null(Tick(99));
        Assert.NotNull(Tick());
        eye.CastInfo=null;
        Assert.Null(Tick(85,20));
        eye=Cast(32761,4,0);
        eye.IsDead=true;
        Assert.Null(Tick());
        world.CurrentZone=1108;
        Cast(32762,4,0);
        Assert.Null(Tick(94));
    }

    [Fact]
    public void Gaze_blocks_rotation_actions_but_not_potions_or_normal_floor_controls()
    {
        Assert.True(MechanicActionGate.Blocked(false,true,NativeAction.Action));
        Assert.False(MechanicActionGate.Blocked(false,true,NativeAction.Item));
        Assert.False(MechanicActionGate.Blocked(false,false,NativeAction.Action));
        Assert.True(MechanicActionGate.Blocked(true,true,NativeAction.Item));
    }

    [Fact]
    public void Only_item_sealed_high_floors_avoid_new_drone_pulls_and_aggro_stays_lethal()
    {
        for(int floor=81;floor<=100;floor++)
            Assert.Equal(floor is >=91 and <=98,MobPullPolicy.AvoidUnhealableDrone(3,floor,12223,true));
        Assert.False(MobPullPolicy.AvoidUnhealableDrone(3,97,12223,false));
        Assert.False(MobPullPolicy.AvoidUnhealableDrone(3,97,12231,true));
        Assert.False(MobPullPolicy.AvoidUnhealableDrone(4,97,12223,true));
        Assert.Equal(AggroThreat.Lethal,PriorityAggroTargeting.Classify(3,97,12223));
        Assert.Equal(AggroThreat.Ranged,PriorityAggroTargeting.Classify(3,84,12217));
    }

    [Fact]
    public void Dead_drone_still_emits_its_detonation_and_cancelled_cast_is_forgotten()
    {
        world.CurrentZone=1108;
        var drone=Cast(32874,5,0);
        drone.IsDead=true;
        EoHighFloorHints.Inject(hints,world);
        var zone=Assert.Single(hints.ForbiddenZones);
        Assert.True(zone.shapeDistance.Contains(new(14,0)));
        Assert.False(zone.shapeDistance.Contains(new(16,0)));
        hints.Clear();
        drone.CastInfo!.EventHappened=true;
        EoHighFloorHints.Inject(hints,world);
        Assert.Empty(hints.ForbiddenZones);
    }

    [Fact]
    public void Coexisting_rings_do_not_delete_each_other_when_their_outer_edges_match()
    {
        hints.AddForbiddenZone(new SDDonut(default,8,30),now);
        hints.AddForbiddenZone(new SDDonut(default,3,30),now);
        EoHighFloorHints.Add(hints,42,32775,default,default,default,now);
        Assert.Equal(2,hints.ForbiddenZones.Count);
        Assert.Single(hints.ForbiddenZones.Where(z=>z.shapeDistance.Contains(new(7.5f,0))));
    }

    [Theory]
    [InlineData(32735)]
    [InlineData(32739)]
    [InlineData(32750)]
    [InlineData(32758)]
    [InlineData(32773)]
    [InlineData(32780)]
    public void Ground_aoes_use_the_mark_not_the_casting_enemy(int action)
    {
        Assert.True(EoHighFloorHints.AllowCast(1107,12217,(uint)action));
        Assert.False(EoHighFloorHints.AllowCast(1108,12217,(uint)action));
        EoHighFloorHints.Add(hints,42,(uint)action,new(25,0),default,default,now.AddSeconds(3));
        var zone=Assert.Single(hints.ForbiddenZones);
        Assert.True(zone.shapeDistance.Contains(default));
        Assert.False(zone.shapeDistance.Contains(new(25,0)));
    }
}
