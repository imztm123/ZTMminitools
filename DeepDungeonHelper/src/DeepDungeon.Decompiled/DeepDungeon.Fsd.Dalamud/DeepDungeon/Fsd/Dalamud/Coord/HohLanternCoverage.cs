#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal sealed partial class HohLanternSurvey
{
    // The open hall has rectangular rooms whose corners extend beyond the
    // ordinary 30 m room lookup. Only valid anchors on the current map count.
    private Vector2 _halfCell;
    private readonly Dictionary<ulong,Vector3> _remembered = new();
    private readonly List<PassageSearchPoint> _edges = new();
    private readonly HashSet<int> _covered = new();
    private bool _built;
    internal bool WideHall => _map is NavBitmap && _halfCell.LengthSquared()>30*30;

    private void SetCoverageMap(NavBitmap? map)
    {
        _remembered.Clear();
        _covered.Clear();
        _edges.Clear();
        _built=false;
        _halfCell=default;
        if (map==null || map.Key.Dungeon!=2 || map.Key.Layout!=FloorTerrainProfile.LayoutIndex(5) ||
            !HohLanternPolicy.Applies(2,floor) || map.Key.Set!=(floor-1)/10+1) return;
        float dx=float.PositiveInfinity,dz=float.PositiveInfinity;
        foreach (var a in map.RoomAnchors)
        foreach (var b in map.RoomAnchors)
        {
            if (a.Room/5==b.Room/5 && a.Room+1==b.Room) dx=Math.Min(dx,Math.Abs(a.Pos.X-b.Pos.X));
            if (a.Room+5==b.Room) dz=Math.Min(dz,Math.Abs(a.Pos.Z-b.Pos.Z));
        }
        if (!float.IsFinite(dx+dz) || dx<=0 || dz<=0) return;
        _halfCell=new Vector2(dx,dz)*.5f;
    }

    internal int Locate(uint baseId,Vector3 at,int room,IReadOnlyList<(int Room,Vector3 Pos)> reachable)
    {
        if (room>=0 || baseId!=HohLanternPolicy.Lamp || _disposed || !WideHall ||
            _map is not NavBitmap map || !float.IsFinite(at.LengthSquared()) ||
            !map.ContainsWorld(at) || !map.CanStand(at)) return room;
        float best=float.PositiveInfinity;
        foreach(var anchor in reachable)
        {
            if ((uint)anchor.Room>=map.RoomFlags.Length || map.RoomFlags[anchor.Room]==0) continue;
            var offset=Vector2.Abs(Xz(at)-Xz(anchor.Pos));
            if (offset.X>_halfCell.X || offset.Y>_halfCell.Y || offset.LengthSquared()>=best) continue;
            room=anchor.Room;
            best=offset.LengthSquared();
        }
        return room;
    }

    private void TrackHall(FloorObjectEvidenceSnapshot frame)
    {
        if(!WideHall || _map is not NavBitmap map) return;
        foreach(var b in frame.PassageActors)
        {
            if(b.BaseId!=HohLanternPolicy.Lamp || b.GameObjectId==0) continue;
            if(Avoids(b.GameObjectId) || NativePassageAvailability.IsRemoved(b.BaseId,b.SharedTimelineState) ||
                !HohLanternPolicy.Preferred(b.LanternArg))
                _remembered.Remove(b.GameObjectId);
            else if((trustedClient || session.ExitConfirmed) && !session.Counterexample &&
                Stable(b.GameObjectId) && NativePassageAvailability.IsAvailable(b.BaseId,b.SharedTimelineState) &&
                map.ContainsWorld(b.Position) && map.CanStand(b.Position))
                _remembered[b.GameObjectId]=b.Position;
        }
        if (!_built)
        {
            // Generate at most four secondary observations per open room, once
            // per bitmap. An offset is never a passage or a transfer target.
            _built=true;
            foreach(var room in map.RoomAnchors)
            for(int i=0;i<4;i++)
            {
                Vector3 point=room.Pos+new Vector3(_halfCell.X*((i&1)==0?-.73f:.73f),0,
                    _halfCell.Y*((i&2)==0?-.73f:.73f));
                if (map.ContainsWorld(point) && map.CanStand(point))
                    _edges.Add(new(room.Room,point,-(room.Room*4+i+1)));
            }
        }
        if(frame.PlayerPosition is not { } player) return;
        float swept=Math.Min(_halfCell.X,_halfCell.Y)*.68f;
        foreach(var point in _edges)
            if (Vector2.DistanceSquared(Xz(point.Position),Xz(player))<=swept*swept) _covered.Add(point.Door);
    }

    private PassageGoal? InspectRemembered(IReadOnlyList<PassageBeacon> live,
        IReadOnlyList<(int Room,Vector3 Pos)> rooms,Func<Vector3,float> distance,Func<PassageGoal,bool> eligible)
    {
        if (!WideHall || session.Counterexample || _map==null) return null;
        foreach(var entry in _remembered)
        {
            bool loaded=false;
            foreach(var b in live) if (b.ActorId==entry.Key) {loaded=true;break;}
            if (loaded || Avoids(entry.Key)) continue;
            var room=Locate(HohLanternPolicy.Lamp,entry.Value,-1,rooms);
            if (room<0) continue;
            // Stop well outside the trigger. Reacquisition requires live, stable
            // evidence before FindExit can issue any real actor destination.
            foreach(var anchor in rooms)
            {
                if (anchor.Room!=room) continue;
                var to=Xz(anchor.Pos)-Xz(entry.Value);
                if(to.LengthSquared()<1) to=Vector2.UnitX;
                var at=Xz(entry.Value)+Vector2.Normalize(to)*Math.Min(_halfCell.X,_halfCell.Y)*.32f;
                var point=new Vector3(at.X,anchor.Pos.Y,at.Y);
                var goal=new PassageGoal(room,point,0,-1000-room);
                if (!_failedProbes.Contains(goal.Key) && eligible(goal) && SafePoint(point) &&
                    _map.CanStand(point) && float.IsFinite(distance(point))) return goal;
            }
        }
        return null;
    }

    private PassageGoal? InspectEdges(IReadOnlyList<(int Room,Vector3 Pos)> rooms,
        IReadOnlyList<PassageSearchPoint> marked,Func<Vector3,float> distance,
        Func<PassageGoal,bool> eligible,PassageGoal? previous)
    {
        if (!WideHall) return null;
        PassageGoal? best=null;
        float score=float.PositiveInfinity;
        foreach(var p in _edges)
        {
            var goal=new PassageGoal(p.Room,p.Position,0,p.Door);
            bool committed=previous is { IsSearch:true } old && old.Key==goal.Key;
            if (!committed && _covered.Contains(p.Door) || _failedProbes.Contains(goal.Key) ||
                !SafePoint(p.Position) || !eligible(goal)) continue;
            bool reachable=false,marker=false;
            foreach(var r in rooms) if (r.Room==p.Room) {reachable=true;break;}
            if (!reachable)continue;
            foreach(var m in marked) if(m.Room==p.Room){marker=true;break;}
            float cost=distance(p.Position);
            if (!float.IsFinite(cost)) continue;
            if (committed) return goal;
            if (!marker) cost+=_halfCell.Length()*2;
            if (cost<score){best=goal;score=cost;}
        }
        return best;
    }
}