#nullable enable
using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using BossMod;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Runtime;
using MasterPlayer.MechanicRuntime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class LocalBlastSafetyTests
{
    private static readonly DateTime Now=new(2026,12,29,17,33,46,DateTimeKind.Utc);
    private static readonly Vector2 Center=new(135.39331f,-288.44135f);
    private static readonly Vector2 Spawn=new(132.6f,-285.6f);
    private sealed class Grid(float radius=90f) : INavigationGrid
    {
        public int Width=>400;
        public int Height=>400;
        public (int x,int y) WorldToGrid(Vector3 p)=>((int)((p.X-Center.X)*2+200),(int)((p.Z-Center.Y)*2+200));
        public Vector3 GridToWorld(int x,int y)=>new(Center.X+(x-200)*0.5f+0.25f,0,Center.Y+(y-200)*0.5f+0.25f);
        public bool CanStand(Vector3 p)=>Vector2.Distance(new(p.X,p.Z),Center)<=radius;
        public bool CanTraverse(Vector3 from,Vector3 to)=>CanStand(from)&&CanStand(to);
        public bool IsFree(int x,int y)=>x>=0&&x<Width&&y>=0&&y<Height&&CanStand(GridToWorld(x,y));
    }

    private static (WorldState,Actor) Caster(ushort zone,uint action,float seconds)
    {
        var world=(WorldState)RuntimeHelpers.GetUninitializedObject(typeof(WorldState));
        typeof(WorldState).GetField("Actors")!.SetValue(world,new ActorState());
        world.CurrentZone=zone;
        var mob=(Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
        mob.Type=ActorType.Enemy;
        mob.InstanceID=1073761035;
        mob.NameID=12223;
        mob.PosRot=new(Center.X,0.37579277f,Center.Y,0);
        mob.CastInfo=new ActorCastInfo { Action=new(BossMod.ActionType.Spell,action), TotalTime=seconds,
            Location=new(Center.X,0,Center.Y) };
        world.Actors.Actors.Add(mob.InstanceID,mob);
        return (world,mob);
    }

    private static EncounterPlanningSnapshot Drone(bool overlap=false)
    {
        var (world,actor)=Caster(1108,32874,5);
        actor.IsDead=true;
        var hints=new AIHints();
        EoHighFloorHints.Inject(hints,world);
        if (overlap) hints.AddForbiddenZone(new SDCircle(default,5),Now.AddSeconds(2));
        // Synthetic world starts at the default epoch. Align the event with this replay.
        var s=EoHighFloorHints.Capture(1108,Now,new(Spawn.X,Spawn.Y),hints,false,world)!;
        s.Hazards[0]=s.Hazards[0] with {Activation=Now.AddSeconds(5)};
        return s;
    }

    [Fact]
    public void Dead_drone_keeps_the_blast_and_the_real_planner_moves_beyond_twelve_metres()
    {
        var s=Drone();
        Assert.True(LocalDodgeSafety.IsDrone(s));
        var map=new Grid();
        var buffered=LocalDodgeSafety.PreferDroneMargin(s,new(Spawn.X,0,Spawn.Y),6,Now,map);
        Assert.InRange(s.Hazards[0].Shape.Distance(new(Center.X,Center.Y)),-10.01f,-9.99f);
        Assert.InRange(buffered.Hazards[0].Shape.Distance(new(Center.X,Center.Y)),-12.01f,-11.99f);
        var planner=new NavigationPlanner();
        var q=new NavigationRequest(Now,Spawn,Spawn,0.1f,6f,map,buffered);
        var pos=Spawn;
        for(int i=0;i<36 && Vector2.Distance(pos,Center)<12;i++)
        {
            var route=planner.Plan(q,default);
            Assert.Equal(EncounterRouteKind.Ready,route.Kind);
            foreach(var p in route.Points)
            {
                q=q with {Now=q.Now.AddSeconds(Vector2.Distance(pos,p.Position)/6)};
                pos=p.Position;
            }
            q=q with {Position=pos};
        }
        Assert.True(Vector2.Distance(pos,Center)>=12);
        Assert.True(q.Now<Now.AddSeconds(5));
    }

    [Fact]
    public void Narrow_space_short_time_and_competing_hazards_keep_original_geometry()
    {
        var s=Drone();
        Vector3 pos=new(Spawn.X,0,Spawn.Y);
        Assert.Same(s,LocalDodgeSafety.PreferDroneMargin(s,pos,6,Now,new Grid(11.5f)));
        Assert.Same(s,LocalDodgeSafety.PreferDroneMargin(s,pos,6,Now.AddSeconds(4),new Grid()));
        Assert.Same(s,LocalDodgeSafety.PreferDroneMargin(s,pos,6,Now,null));
        var both=Drone(true);
        Assert.Same(both,LocalDodgeSafety.PreferDroneMargin(both,pos,6,Now,new Grid()));
        Assert.False(LocalDodgeSafety.IsDrone(s with { EncounterId=1 }));
        Assert.False(LocalDodgeSafety.IsDrone(s with { Territory=1107 }));
    }

    [Theory]
    [InlineData(32931,30)]
    [InlineData(32937,30)]
    [InlineData(33080,60)]
    public void Second_cone_dodges_during_blast_wait_without_returning_to_blast(uint action, float radius)
    {
        // F98 overlap: translate the fighter to the synthetic grid, retain the
        // observed relative positions. Start before the player's manual step.
        var player = Center;
        var armor = new WPos(player.X + 4.8f, player.Y);
        var blast = new Vector3(player.X + radius + 5.1f, 0, player.Y + 2.24f);
        ZaghnalEscape.Circle[] circles = [new(blast, ZaghnalEscape.Radius(action))];
        var hints = new AIHints();
        EoHighFloorHints.Add(hints, 1073762112, 32893, armor, armor, (-90f).Degrees(), Now.AddSeconds(3));
        var raw = EoHighFloorHints.Capture(1108, Now, new(player.X, player.Y), hints, false)!;
        var escape = new ZaghnalEscape();
        Assert.Same(raw, escape.ProtectLocalPlan(raw));
        Assert.True(escape.PrepareLocalDodge(circles, new(player.X, 0, player.Y)));
        Assert.False(escape.PrepareLocalDodge(circles, new(player.X-1, 0, player.Y)));
        var snapshot = escape.ProtectLocalPlan(raw)!;
        Assert.Empty(raw.StaticObstacles);
        Assert.Single(snapshot.StaticObstacles);
        Assert.Same(raw.Hazards, snapshot.Hazards);
        var cone = Assert.Single(snapshot.Hazards).Shape;
        Assert.IsType<SDCone>(cone);
        Assert.True(cone.Distance(new(player.X,player.Y)) < -3);
        Assert.False(EncounterGeometry.GeometryLegal(snapshot, player, player + new Vector2(3,0)));
        var planner = new NavigationPlanner();
        var request = new NavigationRequest(Now, player, player, 30f, 6f, new Grid(), snapshot);
        for (int i = 0; i < 12 && cone.Distance(new(player.X,player.Y)) < 0.55f; ++i)
        {
            var route = planner.Plan(request, default);
            Assert.Equal(EncounterRouteKind.Ready, route.Kind);
            foreach (var point in route.Points)
            {
                Assert.True(ZaghnalEscape.AllowsCommand(circles, player, new(NavigationCommandKind.Move,point.Position)));
                request = request with { Now = request.Now.AddSeconds(Vector2.Distance(player,point.Position)/6) };
                player = point.Position;
            }
            request = request with { Position = player };
        }
        Assert.True(cone.Distance(new(player.X,player.Y)) >= 0.55f);
        Assert.True(request.Now < Now.AddSeconds(3));
        var boss = raw with { EncounterId = 99 };
        Assert.Same(boss, escape.ProtectLocalPlan(boss));
    }

    [Fact]
    public void Stepping_out_for_a_cone_does_not_restart_chase_into_a_pending_blast()
    {
        Assert.False(ZaghnalEscape.ShouldEvade(10f, false, false));
        Assert.True(ZaghnalEscape.ShouldEvade(-27f, false, false));
        Assert.True(ZaghnalEscape.ShouldEvade(5.1f, true, false));
        Assert.True(ZaghnalEscape.ShouldEvade(9.1f, true, true));
        Assert.False(ZaghnalEscape.ShouldEvade(9.1f, true, false));
        Assert.False(ZaghnalEscape.ShouldEvade(float.MaxValue, true, false));
    }

    [Fact]
    public void Overlap_guard_checks_segments_and_corrections_against_all_live_blasts()
    {
        ZaghnalEscape.Circle[] circles = [new(Vector3.Zero,30), new(new Vector3(0,0,80),30)];
        Vector2 player = new(-36,0);
        Assert.False(ZaghnalEscape.AllowsCommand(circles,player,new(NavigationCommandKind.Move,new(36,0))));
        Assert.False(ZaghnalEscape.AllowsCommand(circles,player,new(NavigationCommandKind.Wait,player,new(-32,0))));
        Assert.False(ZaghnalEscape.AllowsCommand(circles,player,new(NavigationCommandKind.Move,new(0,80))));
        Assert.True(ZaghnalEscape.AllowsCommand(circles,player,new(NavigationCommandKind.Move,new(-40,2))));
    }

    [Fact]
    public void Manual_outward_step_is_not_undone_before_explosion()
    {
        var s=Drone();
        var player=new Vector2(143.2f,-280.3f);
        var back=new NavigationCommand(NavigationCommandKind.Move,new(142.125f,-279.875f));
        Assert.True(LocalDodgeSafety.PullsBackToBlast(s,player,back,Now));
        Assert.True(LocalDodgeSafety.PullsBackToBlast(s,player,new(NavigationCommandKind.Wait,player,back.Target),Now));
        Assert.False(LocalDodgeSafety.PullsBackToBlast(s,player,new(NavigationCommandKind.Move,player+Vector2.One),Now));
        Assert.False(LocalDodgeSafety.PullsBackToBlast(s,player,back,Now.AddSeconds(5)));
        Assert.False(LocalDodgeSafety.PullsBackToBlast(Drone(true),player,back,Now));
        Assert.False(LocalDodgeSafety.PullsBackToBlast(s,Spawn,back,Now));
    }

    [Theory]
    [InlineData(2,12415,9.5f,41)]
    [InlineData(2,12432,8,30)]
    [InlineData(3,32444,8,30)]
    [InlineData(3,32979,8,44)]
    [InlineData(3,33186,8,60)]
    [InlineData(4,42748,10,40)]
    [InlineData(4,44732,5,30)]
    [InlineData(4,44758,5,60)]
    public void Known_donuts_preserve_inner_safe_space_and_drop_the_generic_three_metre_hole(uint dungeon,uint id,float inner,float outer)
    {
        var (world,actor)=Caster(0,id,5);
        var h=new AIHints();
        h.AddForbiddenZone(new SDDonut(actor.Position,3,outer),world.FutureTime(actor.CastInfo!.NPCRemainingTime));
        EoHighFloorHints.InjectFloor(h,world,dungeon,false);
        var shape=Assert.Single(h.ForbiddenZones).shapeDistance;
        Assert.False(shape.Contains(new(Center.X+inner-0.1f,Center.Y)));
        Assert.True(shape.Contains(new(Center.X+inner+0.1f,Center.Y)));
        Assert.False(shape.Contains(new(Center.X+outer+0.1f,Center.Y)));
        Assert.False(EoHighFloorHints.AdditionalCast(1,id));
    }

    [Theory]
    [InlineData(3,32410,40)]
    [InlineData(3,32452,60)]
    [InlineData(3,32467,30)]
    [InlineData(3,32470,30)]
    [InlineData(3,33043,50)]
    [InlineData(4,42523,45)]
    [InlineData(4,43133,46)]
    public void Large_cast_can_find_ground_outside_the_original_30m_window(uint dungeon,uint id,float radius)
    {
        var (world,actor)=Caster(0,id,12);
        var h=new AIHints();
        EoHighFloorHints.InjectFloor(h,world,dungeon,false);
        var s=EoHighFloorHints.Capture(0,Now,actor.Position,h,false)!;
        Assert.True(s.Arena.Radius>=radius+5);
        var shape=Assert.Single(s.Hazards).Shape;
        Assert.True(shape.Contains(new(Center.X+radius-0.1f,Center.Y)));
        Assert.False(shape.Contains(new(Center.X+radius+0.1f,Center.Y)));
        actor.CastInfo=null;
        h.Clear();
        EoHighFloorHints.InjectFloor(h,world,dungeon,false);
        Assert.Empty(h.ForbiddenZones);
    }

    [Fact]
    public void Takeover_selects_applied_progression_rules_only()
    {
        var settings=new FsdSettings();
        var b=settings.Strategies;
        b.Smart=false;
        var item=new ItemRule(3,4,91,98,10,0,ItemTrigger.ItemPenalty,9){Threat=new(ThreatKind.Nearby,false)};
        var p=new StrategyPreset(4,"test",75,50,false,[item,item with {Mode=6},item with {Mode=8}]);
        Assert.True(b.Import(StrategyBook.Export(p)));
        Assert.True(EmergencyTakeoverPolicy.TryCreatePlan(3,92,true,false,false,out var plan,out _));
        Assert.True(plan!.EmergencyTakeover);
        int mode=StrategyBook.ModeKey(plan.Mode,plan.FixedParty.Enabled,plan.SummitRush);
        Assert.Equal(4,mode);
        Assert.False(b.MatchesCurrent(settings,p));
        Assert.Equal(0,b.ScopedRuleCount(3,mode,92));
        Assert.True(StrategyBook.Apply(settings,p));
        Assert.True(b.MatchesCurrent(settings,p));
        Assert.Equal(1,b.ScopedRuleCount(3,mode,92));
        Assert.Equal(0,b.ScopedRuleCount(3,mode,99));
        Assert.Equal(0,b.ScopedRuleCount(4,mode,92));
        b.Rules.Clear();
        Assert.False(b.MatchesCurrent(settings,p));
        Assert.Equal(3,b.Saved[0].Rules.Length);
    }
}
