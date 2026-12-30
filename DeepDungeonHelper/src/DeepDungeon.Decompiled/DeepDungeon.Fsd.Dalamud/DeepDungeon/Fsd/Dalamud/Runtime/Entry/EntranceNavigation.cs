#nullable enable
using System;
using System.Numerics;
using DeepDungeon.Fsd.Dalamud.moveHelper;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

internal enum EntrancePath { Loading, Busy, Walking, Retrying, Failed }

// Mesh requests only. Never follow a failed request with a direct
// movement command. Only the caller can confirm arrival at the real NPC.
internal sealed class EntranceNavigation(NavigationRouter router)
{
    private const long NoProgressMs = 60_000;
    private const long StalledMs = 6_000;
    private const int MaxAttempts = 6;
    private IRouteDriver? _owner, _previous;
    private long _request, _nextTry, _lastMoved, _sentAt;
    private long? _progressSince;
    private Vector3 _lastPosition, _requestPosition;
    internal float Travelled {get;private set;}
    private int _attempts;

    internal string? Provider => _owner?.Name;
    internal string Reason { get; private set; } = "";
    internal long Request => _request;
    internal int Attempts => _attempts;
    internal string? LastProvider => (_owner??_previous)?.Name;
    internal object? LastNavexProbe => ((_owner??_previous) as NavexDriver)?.LastProbe;
    internal Vector3? Target {get; private set;}
    private bool _flight;
    private static FlightMesh Availability(IRouteDriver? driver) => driver switch
    {
        null => FlightMesh.Unavailable,
        IFlightRouteDriver flight => flight.FlightAvailability,
        _ => FlightMesh.Ready // vnavmesh exposes a single ready flag and a fly argument
    };

    internal FlightMesh CheckFlight()
    {
        if(router.Active || router.ForeignBusy())return FlightMesh.Loading;
        var (a,b)=router.MeshDrivers();
        if(a==null && b==null)return FlightMesh.Loading;
        var first=Availability(a);
        var second=Availability(b);
        return first==FlightMesh.Ready || second==FlightMesh.Ready ? FlightMesh.Ready :
            first==FlightMesh.Loading || second==FlightMesh.Loading ? FlightMesh.Loading : FlightMesh.Unavailable;
    }

    internal EntrancePath Tick(long now, in EntranceRoute route, Vector3 player, Vector3? npc, float? yaw, bool fly = false)
    {
        if (_flight!=fly){Cancel();_flight=fly;}
        if (!float.IsFinite(player.LengthSquared()) ||
            npc.HasValue && !route.MatchesNpc(route.Npc,npc.Value))
            return Fail("invalid-position");

        if (!_progressSince.HasValue || Vector3.DistanceSquared(_lastPosition,player)>=1f)
        {
            _lastPosition=player;
            _progressSince=_lastMoved=now;
            _attempts=0;
        }
        if (now-_progressSince.Value>=NoProgressMs)return Fail("no-progress");

        if (_request!=0)
        {
            Travelled=Vector3.Distance(player,_requestPosition);
            bool ours=router.RequestId==_request && router.Active;
            if (ours && router.State==RouteState.Planning && now-_sentAt<12_000)
                return EntrancePath.Walking;
            if (ours && router.State==RouteState.Moving && now-_lastMoved<StalledMs)
                return EntrancePath.Walking;
            _previous=_owner;
            Release();
            return Retry(now,ours?"stalled":"ended-away-from-npc");
        }

        if (now<_nextTry)return _waiting;
        if (router.Active || router.ForeignBusy())
            return Delay(now,EntrancePath.Busy,"another-route",500);

        var (first,second)=router.MeshDrivers();
        if(fly && (first!=null || second!=null))
        {
            var f=Availability(first);
            var s=Availability(second);
            if(f!=FlightMesh.Ready)first=null;
            if(s!=FlightMesh.Ready)second=null;
            if(first==null && second==null)
            {
                if((f==FlightMesh.Loading || s==FlightMesh.Loading) && now-_progressSince.Value<12000)
                    return Delay(now,EntrancePath.Loading,"flight-loading",500);
                return Fail("flight-unavailable");
            }
        }
        if (first==null || first==_previous && second!=null)(first,second)=(second,first);
        if (first==null)return Delay(now,EntrancePath.Loading,"mesh-loading",750);

        // NPCs can be outside object range at the crystal. Project their
        // known approach point with the same driver that will walk the path.
        var center=npc??route.Origin;
        var point=route.ApproachPoint(npc,yaw);
        // Try the front on each available mesh before probing the NPC's
        // own location. Some entrance props occupy the first approach point.
        int anchor=(_attempts++ / (second==null ? 1 : 2))%2;
        var target=anchor==0 ? point : center;
        // Flight controllers plan takeoff and landing from the original ground goal.
        // Projecting it through the walk mesh can snap onto another level.
        if (!fly && first is ITerminalGround ground)
        {
            try
            {
                var projected=ground.Nearest(target,2f,2f);
                if (projected is Vector3 p)
                {
                    if (!EntranceRoute.Near(p,center) || Vector3.DistanceSquared(p,target)>4f ||
                        Math.Abs(p.Y-center.Y)>1.5f)
                    {
                        _previous=first;
                        return Retry(now,"bad-projection");
                    }
                    target=p;
                }
            }
            catch(Exception) { /* Older mesh IPCs may not expose nearest-point queries. */ }
        }
        Target=target;
        if (!router.StartProjected(target,first,fly))
        {
            _previous=first;
            return Retry(now,"request-declined");
        }
        _requestPosition=player;
        Travelled=0;
        _owner=first;
        _request=router.RequestId;
        _lastMoved=_sentAt=now;
        Reason="submitted";
        return EntrancePath.Walking;
    }

    private EntrancePath _waiting;
    private EntrancePath Delay(long now, EntrancePath state, string why, long delay)
    {
        Reason=why;
        _nextTry=now+delay;
        return _waiting=state;
    }

    private EntrancePath Retry(long now,string why) => _attempts>=(_flight?2:MaxAttempts)
        ? Fail(why) : Delay(now,EntrancePath.Retrying,why,1000);

    private EntrancePath Fail(string why)
    {
        Reason=why;
        Release();
        return EntrancePath.Failed;
    }

    private void Release()
    {
        if (_request!=0)
        {
            router.ReleaseIdlePlan(_request,_owner);
            router.Cancel(_request);
        }
        _request=0;
        _owner=null;
    }

    internal void Cancel()
    {
        Release();
        Target=null;
        _previous=null;
        _progressSince=null;
        _attempts=0;
        _nextTry=0;
    }
}
