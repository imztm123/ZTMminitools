using System;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

// A search can outlive a frame. Never mutate the obstacle array used by a worker.
internal sealed class HohLanternGrid(INavigationGrid terrain, Vector2[] lamps) : INavigationGrid
{
    internal INavigationGrid Inner => terrain;
    public INavigationGrid Topology => this;
    public int Width => terrain.Width;
    public int Height => terrain.Height;
    public (int x, int y) WorldToGrid(Vector3 point) => terrain.WorldToGrid(point);
    public Vector3 GridToWorld(int x, int y) => terrain.GridToWorld(x,y);
    private static Vector2 Xz(Vector3 point) => new(point.X,point.Z);

    // Keep a little extra room in the plan so follower corrections remain legal.
    internal static readonly float Margin = HohLanternPolicy.Trigger.Radius + NavigationRange.MovementTolerance;
    internal static readonly float PlanRadius = Margin + 0.4f;

    internal static bool Clear(Vector2 from, Vector2 to, Vector2[] obstacles, float radius, bool allowExit = false)
    {
        if (!float.IsFinite(from.LengthSquared()) || !float.IsFinite(to.LengthSquared())) return false;
        Vector2 delta = to-from;
        float length = delta.LengthSquared();
        foreach (var lamp in obstacles)
        {
            Vector2 relative = lamp-from;
            float dot = Vector2.Dot(relative,delta);
            if (allowExit && length>0 && relative.LengthSquared()<=radius*radius && dot<=0) continue;
            float u = length > 0 ? Math.Clamp(dot/length,0,1) : 0;
            if ((relative-delta*u).LengthSquared()<=radius*radius) return false;
        }
        return true;
    }

    private bool Outside(Vector3 point)
    {
        Vector2 p = Xz(point);
        foreach (var lamp in lamps)
            if (Vector2.DistanceSquared(p,lamp)<=PlanRadius*PlanRadius) return false;
        return true;
    }

    public bool IsFree(int x, int y) => terrain.IsFree(x,y) && Outside(terrain.GridToWorld(x,y));
    public bool CanStand(Vector3 point) => terrain.CanStand(point) && Outside(point);
    public bool CanTraverse(Vector3 from, Vector3 to) => terrain.CanTraverse(from,to) &&
        Clear(Xz(from),Xz(to),lamps,PlanRadius,true);
}
