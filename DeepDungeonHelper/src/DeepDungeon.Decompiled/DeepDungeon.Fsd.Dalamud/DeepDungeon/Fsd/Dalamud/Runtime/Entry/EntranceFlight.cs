#nullable enable
using System;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using DeepDungeon.Fsd.Dalamud.moveHelper;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

internal enum FlightStart { Wait,Mount,Fly,Walk }

internal sealed partial class EntranceFlight
{
    private long? _waiting,_summoned;
    internal string Reason {get;private set;}="";
    internal static bool WantsFlight(float distance)=>float.IsFinite(distance) &&
        distance>EntranceTravel.SmartDiveFlightThreshold;

    internal FlightStart Evaluate(long now, FlightMesh readiness,bool allowed,bool mounted)
    {
        _waiting??=now;
        if(!allowed)return Ground("zone-or-character");
        if(readiness==FlightMesh.Unavailable)return Ground("flight-unsupported");
        if(readiness==FlightMesh.Loading)
        {
            if(now-_waiting>=15000)return Ground("flight-mesh-timeout");
            Reason="flight-loading";
            return FlightStart.Wait;
        }
        if(mounted)
        {
            Reason="flight-ready";
            return FlightStart.Fly;
        }
        if(_summoned.HasValue)
        {
            if(now-_summoned>=10000)return Ground("mount-timeout");
            return FlightStart.Wait;
        }
        _summoned=now;
        Reason="mount";
        return FlightStart.Mount;
    }

    private FlightStart Ground(string reason){Reason=reason;return FlightStart.Walk;}

    internal static unsafe bool Allowed(bool mounted)
    {
        try
        {
            var status=Control.GetFlightAllowedStatus();
            if(status==Control.FlightAllowedStatus.CanFly)return true;
            if(mounted || status!=Control.FlightAllowedStatus.NotMounted)return false;
            var ui=UIState.Instance();
            bool allowed=ui!=null && ui->PlayerState.IsLoaded && ui->PlayerState.CanFly;
            CheckTerritory(ref allowed);
            return allowed;
        }
        catch(Exception){return false;}
    }

    static unsafe partial void CheckTerritory(ref bool allowed);

    internal static unsafe bool Summon()
    {
        var am=ActionManager.Instance();
        return am!=null && am->GetActionStatus(ActionType.GeneralAction,9)==0 &&
            am->UseAction(ActionType.GeneralAction,9);
    }
}
