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
        var s = EoHighFloorHints.Capture(1108,now,new(x,0),hints,id==32878)!;
        var shape = Assert.Single(s.Hazards).Shape;
        Assert.True(shape.Contains(new(x,0)));
        if (ring) Assert.False(shape.Contains(new(7,0)));
        var q = new NavigationRequest(now,new(x,0),new(x,0),25f,6f,new Grid(),s);
        if (ring)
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
        if (ring) Assert.True(end.Length()<8);
        hints.Clear();
        Assert.Null(EoHighFloorHints.Capture(1108,now,default,hints,false));
    }

    [Fact]
    public void Scope_and_targeted_meteor()
    {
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
