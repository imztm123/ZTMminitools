#nullable enable
using System;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

// planevent.lgb gives the NPC origin and facing. planmap.lgb identifies the
// closest public crystal. Never accept a position or a crystal from a preset.
internal readonly record struct EntranceRoute(uint Area, uint Zone, uint Crystal, uint Npc, Vector3 Origin, float Facing)
{
    internal static bool TryGet(uint dungeon, out EntranceRoute route)
    {
        route=default;
        if (!DungeonCatalog.TryGetByDungeonId(dungeon,out var d) || d.DutyDungeonId!=dungeon ||
            d.TerritoryIdOutside==0 || d.AetheryteId==0 || d.NpcDataId==0 || d.EntrancePosition==default) return false;
        route=new(dungeon,d.TerritoryIdOutside,d.AetheryteId,d.NpcDataId,d.EntrancePosition,d.EntranceFacing);
        return true;
    }

    internal string CrystalName => Area switch
    {
        1 => L10n.Text("石场水车","Quarrymill"),
        2 => L10n.Text("自凝岛","Onokoro"),
        3 => L10n.Text("丧灵钟","Revenant's Toll"),
        _ => L10n.Text("云村","Wolekdorf")
    };

    internal bool MatchesNpc(uint id,Vector3 position) =>
        id==Npc && Vector3.DistanceSquared(Origin,position)<=16f;

    internal Vector3 ApproachPoint(Vector3? npc, float? yaw)
    {
        var center=npc ?? Origin;
        float heading=yaw is { } a && float.IsFinite(a) ? a : Facing;
        return center+new Vector3(MathF.Sin(heading),0,MathF.Cos(heading))*1.9f;
    }

    internal static bool Near(Vector3 player,Vector3 npc) =>
        MathF.Abs(player.Y-npc.Y)<=2.5f &&
        Vector3.DistanceSquared(player,npc)<=NpcInteractionGuard.MaxInteractDistance*NpcInteractionGuard.MaxInteractDistance;

    // Only the local interactor needs the stopping margin. Peers, existing
    // menus and entrance-specific transfers keep the original presence range.
    internal static bool AtInteractionDistance(Vector3 player, Vector3 npc) =>
        MathF.Abs(player.Y - npc.Y) <= 2.5f &&
        NpcInteractionGuard.InteractionRange.HasArrived(player, npc);

    internal static bool MemberPresent(uint requiredZone, uint zone, bool visible, bool alive, Vector3 position, Vector3 npc) =>
        zone==requiredZone && visible && alive && Near(position,npc);
}

internal enum EntranceStep
{
    Load, Wait, Crystal, AwaitZone, Land, Dismount, Verify, Navigate, Gather, Ready, Manual, Failed
}

// One travel operation per entry. No callbacks survive a stop. A successful
// request is never evidence of a zone change, a stable landing or a live NPC.
internal sealed class EntranceRouteState
{
    private long? _arrival, _stableZone, _crystalAt, _allHere, _dismountAt;
    private uint _startZone;
    private bool _delivered;
    internal const long TravelTimeoutMs = 600_000;
    internal bool HandedOff {get;private set;}
    internal bool IssuedCrystal => _crystalAt.HasValue;
    internal bool Failed {get;private set;}

    internal static bool Applies(FarmingPlan plan,bool inDuty) =>
        !inDuty && !plan.EmergencyTakeover && plan.DungeonId is >=1 and <=4;

    internal EntranceStep Next(long now, in EntranceRoute route, uint zone, bool enabled,
        bool loading, bool blocked, bool mounted, bool inAir, Vector3 position,
        Vector3? npc, bool waitForParty, bool partyHere, bool interacts = true)
    {
        if(Failed)return EntranceStep.Failed;
        if(loading || zone==0 || !float.IsFinite(position.LengthSquared()))
        {
            _arrival=_stableZone=_allHere=null;
            return EntranceStep.Load;
        }
        if(_startZone==0)_startZone=zone;
        if(zone!=route.Zone)
        {
            _arrival=_stableZone=_allHere=null;
            if(_delivered || zone!=_startZone)return Fail();
            if(!enabled)return EntranceStep.Manual;
            if(_crystalAt.HasValue)return now-_crystalAt.Value<60000 ? EntranceStep.AwaitZone : Fail();
            if(blocked)return EntranceStep.Wait;
            _crystalAt=now;
            return EntranceStep.Crystal;
        }
        _delivered=true;
        if(!HandedOff && blocked)
        {
            _arrival=_allHere=null;
            return EntranceStep.Wait;
        }
        _stableZone??=now;
        var target=npc??route.Origin;
        bool localArrival = enabled && interacts && !HandedOff
            ? EntranceRoute.AtInteractionDistance(position, target) : EntranceRoute.Near(position, target);
        if(npc.HasValue && localArrival && !mounted && !inAir)
        {
            _arrival??=now;
            if(now-_arrival.Value<400)return EntranceStep.Verify;
            if(waitForParty)
            {
                if(!partyHere)
                {
                    _allHere=null;
                    return EntranceStep.Gather;
                }
                _allHere??=now;
                if(now-_allHere.Value<650)return EntranceStep.Gather;
            }
            HandedOff=true;
            return EntranceStep.Ready;
        }
        _allHere=_arrival=null;
        if(!enabled)return EntranceStep.Manual;
        if(blocked)return EntranceStep.Wait;
        if(!mounted)_dismountAt=null;
        if(inAir)return EntranceStep.Land;
        if(mounted)
        {
            if(_dismountAt.HasValue)return now-_dismountAt.Value<4500 ? EntranceStep.Wait : EntranceStep.Land;
            _dismountAt=now;
            return EntranceStep.Dismount;
        }
        if(now-_stableZone.Value<1200)return EntranceStep.Load;
        // A catalog point can start a walk, but can never authorise entry.
        if(npc==null && EntranceRoute.Near(position,target))return EntranceStep.Load;
        return EntranceStep.Navigate;
    }

    // Revoke arrival evidence without restarting travel or cancelling an owned NPC dialogue.
    internal void InvalidateArrival() => _arrival=_allHere=null;

    internal void Recheck()
    {
        HandedOff=false;
        InvalidateArrival();
    }

    private EntranceStep Fail(){Failed=true;return EntranceStep.Failed;}
}
