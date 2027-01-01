#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal sealed partial class HohLanternSurvey
{
    // Floor-scoped. A lamp leaving the object table does not make its trigger safe.
    private readonly Dictionary<ulong, Vector2> _risks = new();
    private readonly HashSet<ulong> _confirmed = new();
    private readonly HashSet<string> _failedProbes = new(StringComparer.Ordinal);
    private Vector2[] _obstacles = [];
    private HohLanternGrid? _safeTerrain;
    private long? _emptySince;
    private long _emptyFrame;
    private (string Reason, string? Key, int Count)? _lastSearch;
    internal bool Avoiding => !_disposed && _obstacles.Length != 0;
    internal bool Avoids(ulong actor) => Avoiding && _risks.ContainsKey(actor);
    internal void FailedProbe(string key) => _failedProbes.Add(key);

    private void RefreshObstacles()
    {
        _obstacles = _risks.Values.ToArray();
        _safeTerrain = null;
        _emptySince = null;
        _dirty = true;
    }

    private bool ObserveLocations(FloorObjectEvidenceSnapshot frame)
    {
        bool changed = false;
        bool trusted = !session.Counterexample && (trustedClient || session.ExitConfirmed);
        foreach (var lamp in frame.PassageActors)
        {
            ulong id = lamp.GameObjectId;
            if (id==0 || lamp.BaseId!=HohLanternPolicy.Lamp) continue;
            if (NativePassageAvailability.IsRemoved(lamp.BaseId,lamp.SharedTimelineState))
            {
                changed |= _risks.Remove(id);
                continue;
            }
            // Block the very first approach provisionally. Never promote an exit
            // from a single reading. Preserve the API 13 local validation gate.
            if (_confirmed.Contains(id) || trusted && HohLanternPolicy.Risk(lamp.LanternArg))
            {
                Vector2 position = Xz(lamp.Position);
                if (!float.IsFinite(position.LengthSquared())) continue;
                if (!_risks.TryGetValue(id,out var previous) || previous!=position)
                {
                    _risks[id]=position;
                    changed=true;
                }
            }
            else if (Stable(id) && HohLanternPolicy.Preferred(lamp.LanternArg))
                changed |= _risks.Remove(id);
        }
        if (changed) RefreshObstacles();
        return changed;
    }

    internal INavigationGrid SafeTerrain(INavigationGrid grid)
    {
        if (!Avoiding) return grid;
        if (_safeTerrain==null || !ReferenceEquals(_safeTerrain.Inner,grid))
            _safeTerrain=new HohLanternGrid(grid,_obstacles);
        return _safeTerrain;
    }

    internal bool ClearStep(Vector2 start, NavigationCommand command)
    {
        if (!Avoiding) return true;
        var p = command.Correction ?? start;
        return (!command.Correction.HasValue ||
                HohLanternGrid.Clear(start,p,_obstacles,HohLanternGrid.Margin,true)) &&
            (command.Kind!=NavigationCommandKind.Move ||
                HohLanternGrid.Clear(p,command.Target,_obstacles,HohLanternGrid.Margin,true));
    }

    // Select a real passage actor, or a search task with NO actor or transfer
    // authority. Both are executed by the usual floor planner and watchdog.
    internal PassageGoal? FindExit(IReadOnlyList<PassageBeacon> live,
        IReadOnlyList<PassageSearchPoint> marked, IReadOnlyList<(int Room,Vector3 Pos)> rooms,
        IReadOnlyList<PassageSearchPoint>? doors, Func<Vector3,float> distance,
        Func<PassageGoal,bool> eligible, PassageGoal? previous, bool party, long now, out bool exhausted)
    {
        exhausted=false;
        if ((!Avoiding && !WideHall) || _last is not {Available:true,ScannedObjectCount:>0} frame)
        {
            _emptySince=null;
            return null;
        }

        // On a sampling client or after a contradictory result, only the native
        // readiness rules and confirmed exclusions are authoritative.
        if (session.Counterexample || !(trustedClient || session.ExitConfirmed))
        {
            var candidate=PassageGoalPolicy.Select(live,Array.Empty<PassageSearchPoint>(),distance,
                g=>!Avoids(g.ActorId) && SafePoint(g.Position) && eligible(g),previous?.ActorId ?? 0);
            if (candidate.HasValue)
            {
                _emptySince=null;
                return Report(candidate,"native-candidate");
            }
        }
        bool sampling=false;
        PassageGoal? exit=null, pending=null;
        float best=float.PositiveInfinity;
        foreach (var b in live)
        {
            if (b.BaseId!=HohLanternPolicy.Lamp || b.ActorId==0 || b.Room<0 || Avoids(b.ActorId) ||
                !float.IsFinite(b.Position.LengthSquared()) || NativePassageAvailability.IsRemoved(b.BaseId,b.State)) continue;
            var goal=new PassageGoal(b.Room,b.Position,b.ActorId);
            if (!eligible(goal)) continue;
            if (party && previous?.ActorId==b.ActorId && NativePassageAvailability.IsPendingLamp(b.BaseId,b.State))
                pending=goal;
            if (session.Counterexample || !(trustedClient || session.ExitConfirmed) ||
                !NativePassageAvailability.IsAvailable(b.BaseId,b.State)) continue;
            foreach (var a in frame.PassageActors)
            {
                if (a.GameObjectId!=b.ActorId || a.BaseId!=b.BaseId || a.Position!=b.Position ||
                    a.SharedTimelineState!=b.State || !HohLanternPolicy.Preferred(a.LanternArg)) continue;
                if (!Stable(b.ActorId)) { sampling=true; continue; }
                if (!SafePoint(b.Position)) continue;
                float cost=distance(b.Position);
                if (!float.IsFinite(cost)) continue;
                if (previous?.ActorId==b.ActorId) cost=float.NegativeInfinity;
                if (cost<best) { exit=goal; best=cost; }
            }
        }
        if (exit.HasValue || pending.HasValue)
        {
            _emptySince=null;
            return Report(exit ?? pending, exit.HasValue ? "verified-candidate" : "party-pending");
        }

        if (!sampling && InspectRemembered(live,rooms,distance,eligible) is { } inspect)
        {
            _emptySince=null;
            return Report(inspect,"reacquire");
        }
        // Prefer unexplored marked rooms, then sweep the reachable graph.
        // Door observations cover rooms whose center is blocked or has no line of sight.
        PassageGoal? next=null;
        int rank=int.MaxValue;
        best=float.PositiveInfinity;
        void Probe(PassageSearchPoint point,int tier)
        {
            if (point.Room<0 || !SafePoint(point.Position)) return;
            var goal=new PassageGoal(point.Room,point.Position,0,point.Door);
            if (_failedProbes.Contains(goal.Key) || !eligible(goal)) return;
            float cost=distance(point.Position);
            if (!float.IsFinite(cost)) return;
            if (previous is { IsSearch:true } prior && prior.Key==goal.Key) tier=-1;
            if (tier<rank || tier==rank && cost<best) { next=goal; best=cost; rank=tier; }
        }
        foreach (var point in marked)
        {
            bool seenRisk=false;
            foreach (var b in live) if (b.Room==point.Room &&
                (Avoids(b.ActorId) || NativePassageAvailability.IsRemoved(b.BaseId,b.State))) { seenRisk=true; break; }
            if (!seenRisk) Probe(point,point.Door==0?0:1);
        }
        foreach (var room in rooms) Probe(new(room.Room,room.Pos),2);
        if (doors!=null) foreach (var door in doors) Probe(door,3);
        if (next.HasValue)
        {
            _emptySince=null;
            return Report(next,"search");
        }

        if (InspectEdges(rooms,marked,distance,eligible,previous) is { } edge)
        {
            _emptySince=null;
            return Report(edge,"wide-edge");
        }

        // Never fall back to a risky lamp just because path planning or polling failed.
        if (!_emptySince.HasValue) { _emptySince=now; _emptyFrame=frame.RefreshSequence; }
        exhausted=now-_emptySince.Value>=3000 && frame.RefreshSequence>_emptyFrame;
        return Report(null,exhausted?"exhausted":sampling?"sampling":"recheck");
    }

    private bool SafePoint(Vector3 p) => float.IsFinite(p.LengthSquared()) &&
        HohLanternGrid.Clear(Xz(p),Xz(p),_obstacles,HohLanternGrid.PlanRadius);

    private PassageGoal? Report(PassageGoal? goal, string reason)
    {
        var key=(reason,goal?.Key,_risks.Count);
        if (_lastSearch!=key)
        {
            _lastSearch=key;
            record("hoh-lantern-search",new {floor,reason,selected=goal?.ActorId,room=goal?.Room,
                key=goal?.Key,avoid=_risks.Keys.ToArray(),failed=_failedProbes.Count,
                wide=WideHall,remembered=_remembered.Count,edges=_edges.Count,covered=_covered.Count,
                x=goal?.Position.X,z=goal?.Position.Z});
        }
        return goal;
    }
}
