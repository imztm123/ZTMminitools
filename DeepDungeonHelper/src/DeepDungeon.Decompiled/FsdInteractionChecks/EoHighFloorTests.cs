using System;
using System.Numerics;
using BossMod;
using DeepDungeon.Fsd.Dalamud.Coord;
using MasterPlayer.MechanicRuntime;
using Xunit;

namespace FsdInteractionChecks;
public class EoHighFloorTests
{
    private sealed class Grid : INavigationGrid
    {
        public int Width => 256;
        public int Height => 256;
        public (int x,int y) WorldToGrid(Vector3 p) => ((int)(p.X*2+128),(int)(p.Z*2+128));
        public Vector3 GridToWorld(int x,int y) => new((x-128)*0.5f+0.25f,0,(y-128)*0.5f+0.25f);
        public bool IsFree(int x,int y) => x>=0 && x<Width && y>=0 && y<Height;
        public bool CanStand(Vector3 p) => Math.Abs(p.X)<64 && Math.Abs(p.Z)<64;
        public bool CanTraverse(Vector3 from,Vector3 to) => CanStand(from)&&CanStand(to);
    }

    [Theory]
    [InlineData(32758,0,3)]
    [InlineData(32775,16,4)]
    [InlineData(32774,4,4)]
    [InlineData(32732,12,10)]
    [InlineData(32874,4,5)]
    [InlineData(32772,2,5)]
    [InlineData(32772,14,5)]
    [InlineData(32878,2,7.5)]
    [InlineData(32877,2,4)]
    [InlineData(32876,16,4)]
    [InlineData(32910,16,3.5)]
    public void Live_planner_exits_blast_or_enters_inner_ring(int id,int x,double seconds)
    {
        var now = DateTime.UtcNow;
        var hints = new AIHints();
        bool ring = x==16;
        if (ring) hints.AddForbiddenZone(new SDDonut(default,3,id==32876?40:30),now.AddSeconds(seconds));
        for(int i=0;i<2;i++) EoHighFloorHints.Add(hints,1,(uint)id,default,default,default,now.AddSeconds(seconds));
        var s = EoHighFloorHints.Capture((ushort)(id<32800?1107:1108),now,new(x,0),hints,id is 32732 or 32772 or 32878)!;
        var shape = Assert.Single(s.Hazards).Shape;
        Assert.True(shape.Contains(new(x,0)));
        if (ring) Assert.False(shape.Contains(new(id==32775 ? 6 : 7,0)));
        var q = new NavigationRequest(now,new(x,0),new(x,0),25f,6f,new Grid(),s);
        if (ring || id is 32772 or 32878)
        {
            var attack = AttackRegionGoal.Create((_,p)=>p,(p,target,r,_)=>Vector3.Distance(p,target)<=r);
            attack.Observe(42,Vector3.Zero,23,25);
            q = q with { Region = attack, Goal = Vector2.Zero };
        }
        var planner = new NavigationPlanner();
        var end = q.Position;
        // SIPP may issue short escape steps. Charge their full travel time against the cast.
        for (int i=0; i<48 && shape.Contains(new(end.X,end.Y)); i++)
        {
            var route = planner.Plan(q,default);
            Assert.True(route.Points.Length>0,route.Reason);
            foreach (var point in route.Points)
            {
                q = q with { Now = q.Now.AddSeconds(Vector2.Distance(end,point.Position)/q.Speed) };
                end = point.Position;
            }
            q = q with { Position=end };
        }
        Assert.True(q.Now <= now.AddSeconds(seconds),q.Now.Subtract(now).ToString());
        Assert.False(shape.Contains(new(end.X,end.Y)),end.ToString());
        if (id==32772) Assert.True(end.Length()>22);
        if (ring) Assert.True(end.Length() < (id==32775 ? 7 : 8));
        hints.Clear();
        Assert.Null(EoHighFloorHints.Capture(1108,now,default,hints,false));
    }

    [Fact]
    public void Wraith_cast_without_ground_marker_is_centred_on_caster_and_removed_on_cancel()
    {
        var world = (WorldState)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(WorldState));
        typeof(WorldState).GetField("Actors")!.SetValue(world,new ActorState());
        world.CurrentZone = 1107;
        var mob = (Actor)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Actor));
        mob.InstanceID = 42;
        mob.NameID = 12220;
        mob.Type = ActorType.Enemy;
        mob.PosRot = new(100,0,100,0);
        mob.CastInfo = new ActorCastInfo { Action = new(BossMod.ActionType.Spell,32772),TotalTime = 5 };
        world.Actors.Actors.Add(mob.InstanceID,mob);
        var hints = new AIHints();
        Assert.True(EoHighFloorHints.Inject(hints,world));
        var zone = Assert.Single(hints.ForbiddenZones);
        Assert.True(zone.SingleImpact);
        Assert.Equal(world.FutureTime(mob.CastInfo.NPCRemainingTime),zone.activation);
        Assert.True(zone.shapeDistance.Contains(new(121,100)));
        Assert.False(zone.shapeDistance.Contains(new(123,100)));
        mob.CastInfo = null;
        hints.Clear();
        Assert.False(EoHighFloorHints.Inject(hints,world));
        Assert.Empty(hints.ForbiddenZones);
    }

    [Fact]
    public void Scope_and_targeted_meteor()
    {
        Assert.True(EoHighFloorHints.Applies(1107,3,86,false));
        Assert.True(EoHighFloorHints.Applies(1107,3,89,false));
        Assert.False(EoHighFloorHints.Applies(1107,3,90,true));
        Assert.True(EoHighFloorHints.AllowCast(1107,12220,32772));
        Assert.False(EoHighFloorHints.AllowCast(1107,12218,32772));
        Assert.False(EoHighFloorHints.AllowCast(1108,12220,32772));
        Assert.False(EoHighFloorHints.AllowCast(1107,12220,32878));
        Assert.True(EoHighFloorHints.Applies(1108,3,98,false));
        Assert.False(EoHighFloorHints.Applies(1108,3,99,false));
        Assert.False(EoHighFloorHints.Applies(1108,3,91,true));
        Assert.False(EoHighFloorHints.Applies(1107,3,91,false));
        foreach(uint action in new uint[]{32937,33080,32888,32915,32896})
            Assert.Null(EoHighFloorHints.Shape(action,default,default));
        var h=new AIHints();
        EoHighFloorHints.Add(h,1,32895,default,new(35,0),default,DateTime.UtcNow);
        var shape=Assert.Single(h.ForbiddenZones).shapeDistance;
        Assert.True(shape.Contains(new(35,0)));
        Assert.False(shape.Contains(default));
    }

    [Fact]
    public void Same_tick_does_not_erase_an_unrelated_native_ring()
    {
        var h = new AIHints();
        var now = DateTime.UtcNow;
        h.AddForbiddenZone(new SDDonut(default,3,40),now);
        h.AddForbiddenZone(new SDDonut(default,3,30),now);
        EoHighFloorHints.Add(h,1,32876,default,default,default,now);
        Assert.Equal(2,h.ForbiddenZones.Count);
        Assert.Contains(h.ForbiddenZones,z=>z.Source==0 && !z.shapeDistance.Contains(new(35,0)));
    }
}
