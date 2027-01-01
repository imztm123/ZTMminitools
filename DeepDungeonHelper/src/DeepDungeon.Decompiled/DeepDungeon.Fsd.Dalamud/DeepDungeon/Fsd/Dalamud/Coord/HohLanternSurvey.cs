#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using MasterPlayer.MechanicRuntime;
using Option = DeepDungeon.Fsd.Core.HohLanternPolicy.Option;

namespace DeepDungeon.Fsd.Dalamud.Coord;

// Shared only across floors of this run. Negative evidence disables ranking, never an exit.
internal sealed class HohLanternSession
{
    private (byte Floor, ulong Actor, uint? Arg, bool Stable, long At)? _touch;
    internal bool Counterexample { get; private set; }
    // API 13 initially samples only. A stable local lamp and the immediately
    // following floor in this run corroborate the hint without trusting a raw offset alone.
    internal bool ExitConfirmed { get; private set; }

    internal void Stepped(byte floor, ulong actor, uint? arg, bool stable, long now,
        Action<string,object> record)
    {
        if (_touch is { } last && last.Floor == floor && last.Actor == actor) return;
        _touch = (floor,actor,arg,stable,now);
        record("hoh-lantern-step",new { floor,actor,arg,stable });
    }

    internal void False(byte floor, ulong actor, uint? arg, Action<string,object> record)
    {
        var hit = _touch;
        bool matches = hit is { } t && t.Floor == floor && t.Actor == actor && actor != 0;
        if (matches && hit!.Value.Stable && HohLanternPolicy.Preferred(hit.Value.Arg)) Counterexample = true;
        _touch = null;
        record("hoh-lantern-outcome",new {floor,actor,result="false",logMessageId=9217,
            before=matches?hit?.Arg:null, observed=arg, matched=matches, disabled=Counterexample});
    }

    internal void Loaded(uint area, byte floor, long now, Action<string,object> record)
    {
        if (_touch is not { } t || area==2 && (floor==0 || floor==t.Floor)) return;
        _touch = null;
        bool verified = area==2 && floor==t.Floor+1 && now>=t.At && now-t.At<30000;
        if (verified && t.Stable && HohLanternPolicy.Risk(t.Arg)) Counterexample=true;
        if (verified && t.Actor != 0 && t.Stable && HohLanternPolicy.Applies(area,t.Floor) &&
            HohLanternPolicy.Preferred(t.Arg) && !Counterexample) ExitConfirmed=true;
        record("hoh-lantern-outcome",new { floor=t.Floor,t.Actor,t.Arg,next=floor,
            result=verified?"transfer":"unknown",disabled=Counterexample,exitConfirmed=ExitConfirmed });
    }

    internal void Forget()
    {
        _touch = null;
        ExitConfirmed = false;
    }
}

internal sealed partial class HohLanternSurvey(byte floor, HohLanternSession session, bool trustedClient,
    Action<string,object> record) : IDisposable
{
    internal sealed record Route(Vector3[] Points, float Length);
    private sealed record Routes(Dictionary<ulong,Route> Paths, string? Failure);
    private readonly GridAStar.Search _search = new();
    private CancellationTokenSource? _cancel;
    private Task<Routes>? _work;
    private Dictionary<ulong,Route>? _paths;
    private INavigationGrid? _map;
    private FloorObjectEvidenceSnapshot? _last;
    private readonly HashSet<ulong> _stable = new();
    private Option[] _options = [];
    private ulong _preferred, _original;
    private bool _fallback, _reported, _disposed, _dirty;
    internal bool IsPreferred(ulong id) => id!=0 && id==_preferred && !_fallback && !session.Counterexample;
    internal void NavigationStalled(ulong id)
    {
        if (IsPreferred(id)) Fallback("no-progress");
    }
    private long _started;
    private int _fingerprint;
    private static Vector2 Xz(Vector3 v) => new(v.X,v.Z);

    private void ResetPaths()
    {
        _cancel?.Cancel();
        _cancel?.Dispose();
        _cancel = null;
        _paths = null;
        _preferred = 0;
        _options = [];
        _reported = false;
    }

    public void Dispose() { _disposed = true; ResetPaths(); }

    private static bool Same(FloorObjectEvidence a, FloorObjectEvidence b) =>
        a.GameObjectId==b.GameObjectId && a.BaseId==b.BaseId && a.Position==b.Position &&
        a.SharedTimelineState==b.SharedTimelineState && a.LanternArg==b.LanternArg;

    // No new object table scan. Require consecutive, independent samples of the same live lamp.
    internal bool Observe(FloorObjectEvidenceSnapshot frame, INavigationGrid? map, long now)
    {
        if (_disposed) return false;
        bool dirty = _dirty;
        _dirty = false;
        if (!ReferenceEquals(_map,map))
        {
            ResetPaths();
            _map=map;
            SetCoverageMap(map as NavBitmap);
            dirty=true;
        }
        if (!frame.Available || frame.ScannedObjectCount<=0)
        {
            if (_last!=null) ResetPaths();
            _last=null;
            _stable.Clear();
            return dirty;
        }
        if (_last?.RefreshSequence != frame.RefreshSequence)
        {
            var prior=_last;
            int previousCount = _stable.Count;
            _stable.Clear();
            bool changed = prior==null || prior.PassageActors.Count!=frame.PassageActors.Count;
            bool consecutive = prior!=null && frame.RefreshSequence==prior.RefreshSequence+1 &&
                frame.CapturedAtUtc>prior.CapturedAtUtc && frame.CapturedAtUtc-prior.CapturedAtUtc<TimeSpan.FromSeconds(1);
            foreach (var a in frame.PassageActors)
            {
                bool seen=false;
                if (prior!=null)
                    foreach (var b in prior.PassageActors)
                        if (Same(a,b)) { seen=true; break; }
                if (seen && consecutive && a.GameObjectId!=0) _stable.Add(a.GameObjectId);
                if (!seen) changed=true;
            }
            if (changed) ResetPaths();
            dirty |= ObserveLocations(frame);
            TrackHall(frame);
            dirty |= changed || previousCount!=_stable.Count;
            _last=frame;
        }
        if (_work is { IsCompleted:true } done)
        {
            _work=null;
            if (_cancel!=null)
            {
                var result=done.IsCompletedSuccessfully?done.Result:null;
                _cancel.Dispose();
                _cancel=null;
                if (result==null || result.Failure!=null || now-_started>2000)
                    Fallback(result?.Failure??"path-timeout");
                else _paths=result.Paths;
            }
            dirty=true;
        }
        return dirty;
    }

    internal bool Stable(ulong id) => _stable.Contains(id);

    internal static Route? Plan(INavigationGrid map, Vector3 player, Vector3 target, GridAStar.Search search, CancellationToken token)
    {
        if (!map.CanStand(player) || !float.IsFinite(target.LengthSquared())) return null;
        var path = new List<Vector3>();
        if (!GridAStar.TryFindPath(map,player,target,path,null,search,token) || path.Count==0 ||
            !HohLanternPolicy.Trigger.HasArrived(path[^1],target)) return null;
        float length=0;
        for (int i=1;i<path.Count;i++)
        {
            if (!map.CanTraverse(path[i-1],path[i])) return null;
            length+=Vector2.Distance(Xz(path[i-1]),Xz(path[i]));
        }
        return float.IsFinite(length)?new(path.ToArray(),length):null;
    }

    private void Request(Vector3 player, Option[] choices, long now)
    {
        if (_work!=null || _paths!=null || _map is not { } map || _fallback || choices.Length==0) return;
        _started=now;
        _cancel = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var token=_cancel.Token;
        // One job at a time per immutable bitmap. Never access the game API off the framework thread.
        var grid = SafeTerrain(map);
        _work=Task.Run(() =>
        {
            var result = new Dictionary<ulong,Route>();
            try
            {
                foreach (var c in choices)
                {
                    token.ThrowIfCancellationRequested();
                    if (!c.Eligible || c.Beacon.State!=4 || c.Beacon.ActorId==0) continue;
                    var path=Plan(grid,player,c.Beacon.Position,_search,token);
                    if (path!=null) result[c.Beacon.ActorId]=path;
                }
                return new Routes(result,null);
            }
            catch (OperationCanceledException) { return new Routes(result,"path-timeout"); }
            catch (Exception ex) { return new Routes(result,ex.GetType().Name); }
        });
    }

    internal static bool SafePath(INavigationGrid map, Route path, Vector3 player, Option[] options, ulong destination)
    {
        var points=path.Points;
        if (points.Length == 0) return false;
        for(int i=1;i<points.Length;i++)
            if (!HohLanternPolicy.Clear(Xz(points[i-1]),Xz(points[i]),options,destination)) return false;
        int join=points.Length-1;
        while (join>=0 && !map.CanTraverse(player,points[join])) join--;
        if (join<0) return false;
        Vector2 last=Xz(player);
        for (int j=join;j<points.Length;++j)
        {
            Vector2 end=Xz(points[j]);
            if (!HohLanternPolicy.Clear(last,end,options,destination)) return false;
            last=end;
        }
        return true;
    }

    internal PassageGoal Choose(PassageGoal baseline, Option[] choices, Vector3 player, bool committed,
        bool combat, bool partyWaiting, long now)
    {
        if (_disposed || baseline.IsSearch || _last?.Available != true) return baseline;
        ulong original = baseline.ActorId;
        _options=choices;
        _original=original;
        var prediction=HohLanternPolicy.Predict(choices,original);
        if (!combat && !committed && !partyWaiting) Request(player, choices, now);
        var chosen=baseline;
        string reason="unchanged";
        bool enabled = trustedClient || session.ExitConfirmed;
        if (!enabled) reason="sample-only";
        else if (_fallback || session.Counterexample) reason="disabled";
        else if (committed || partyWaiting) reason="committed";
        else if (combat) reason="combat";
        else if (prediction==0) reason="inconclusive";
        else if (_paths==null || _map==null) reason="path-pending";
        else if (prediction!=original)
        {
            var b = Array.Find(choices,c => c.Beacon.ActorId==prediction).Beacon;
            if (!_paths.TryGetValue(prediction,out var path)) reason="unreachable";
            else if (!SafePath(_map,path,player,choices,prediction)) reason="unsafe-path";
            else
            {
                reason="prefer";
                chosen=new(b.Room,b.Position,b.ActorId);
            }
        }
        _preferred = reason=="prefer" ? prediction : 0;
        // Moving closer must not log every change of distance.
        var hash=new HashCode();
        hash.Add(original); hash.Add(prediction); hash.Add(chosen.ActorId); hash.Add(reason);
        hash.Add(_paths!=null);
        foreach (var x in choices) { hash.Add(x.Beacon);hash.Add(x.Arg);hash.Add(x.Eligible);hash.Add(x.Stable); }
        int fingerprint=hash.ToHashCode();
        if (!_reported || _fingerprint!=fingerprint)
        {
            _reported=true;
            _fingerprint=fingerprint;
            var ordered=choices.OrderBy(x=>x.OriginalCost).ThenBy(x=>x.Beacon.ActorId).ToArray();
            var ranking=ordered.Where(x=>x.Eligible && x.Beacon.State==4).Select(x=>x.Beacon.ActorId).ToArray();
            record("hoh-lantern-choice",new {
                floor, original, prediction, selected=chosen.ActorId, reason, enabled, committed, partyWaiting,
                order=ranking, predictedOrder=ranking.OrderBy(id=>id==prediction?0:1).ToArray(),
                lamps=ordered.Select(c=>new {
                    actor=c.Beacon.ActorId, room=c.Beacon.Room, state=c.Beacon.State, arg=c.Arg, stable=c.Stable,
                    eligible=c.Eligible, originalMeters=float.IsFinite(c.OriginalCost)?c.OriginalCost:(float?)null,
                    reachable=_paths==null || c.Beacon.State!=4 || !c.Eligible ? (bool?)null:_paths.ContainsKey(c.Beacon.ActorId),
                    pathMeters=_paths?.GetValueOrDefault(c.Beacon.ActorId)?.Length
                }).ToArray()
            });
        }
        return chosen;
    }

    internal void Step(Vector3 player, long now)
    {
        if (_last is not {Available:true} frame || _disposed) return;
        FloorObjectEvidence? found=null;
        foreach(var a in frame.PassageActors)
        {
            if (a.BaseId!=HohLanternPolicy.Lamp || a.SharedTimelineState!=4 || a.GameObjectId==0 ||
                !HohLanternPolicy.Trigger.Contains(player,a.Position)) continue;
            if (found.HasValue) return;
            found=a;
        }
        if (found is { } current)
            session.Stepped(floor,current.GameObjectId,current.LanternArg,Stable(current.GameObjectId),now,record);
    }

    internal void False(ulong id, uint? arg)
    {
        session.False(floor,id,arg,record);
        if (id!=0 && _last != null)
            foreach (var a in _last.PassageActors)
                if (a.GameObjectId==id && a.BaseId==HohLanternPolicy.Lamp &&
                    !NativePassageAvailability.IsRemoved(a.BaseId,a.SharedTimelineState) && float.IsFinite(a.Position.LengthSquared()))
                {
                    _confirmed.Add(id);
                    _risks[id]=Xz(a.Position);
                    RefreshObstacles();
                    break;
                }
        if (id!=0 && id==_preferred) Fallback("preferred-false");
        ResetPaths();
    }

    internal void Failed(ulong id, string reason)
    {
        if (id==0) return;
        record("hoh-lantern-failure",new {floor,actor=id,reason});
        if (id==_preferred) Fallback("navigation-failed");
    }

    private void Fallback(string reason)
    {
        if (!_fallback)record("hoh-lantern-fallback",new {floor,reason,original=_original,preferred=_preferred});
        _dirty=true;
        _fallback=true;
        _preferred=0;
    }

    internal bool AllowsStep(Vector2 start, NavigationCommand command, ulong actor)
    {
        if (_preferred==0 || actor!=_preferred) return true;
        var p=command.Correction ?? start;
        if (HohLanternPolicy.Clear(start,p,_options,actor) &&
            (command.Kind!=NavigationCommandKind.Move || HohLanternPolicy.Clear(p,command.Target,_options,actor))) return true;
        Fallback("route-crosses-lamp");
        return false;
    }
}
