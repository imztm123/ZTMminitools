#nullable enable
using System.Collections.Generic;
using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Core;
using Work=DeepDungeon.Fsd.Dalamud.Coord.RoomSitePlanner.RouteWorkItem;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal static class ChestRouteGuard
{
    private static bool Ordinary(ObjectiveSite site) =>
        site is { Kind:ObjectiveSiteKind.ConfirmedChest, Status:ObjectiveSiteStatus.Open,
            Chest:not FloorChestKind.Banded } && !string.IsNullOrEmpty(site.Key);

    // Live observations use a general 28m lookup, cached chests use a 30m
    // horizontal lookup. Resolve both against the same reachable floor anchors.
    internal static ObjectiveSite Assign(ObjectiveSite site,RoomSitePlanner.RoomDistanceEstimator rooms) =>
        Ordinary(site) ? site with { RoomIndex=rooms.RoomOf(site.Position) } : site;

    // The active op still owns all timeouts and failure budgets. Never put a
    // rejected, reassigned or completed chest back into the candidate set.
    internal static bool Retain(List<Work> path,ObjectiveSite? current,bool harvest,bool combat)
    {
        if (!harvest || combat || current is not { } previous || !Ordinary(previous) ||
            path.Count<2 || !Ordinary(path[0].Site) || path[0].Site.Key==previous.Key) return false;
        for(int i=1;i<path.Count;i++)
        {
            var candidate=path[i];
            if (candidate.Site.Key!=previous.Key) continue;
            if (!Ordinary(candidate.Site) || candidate.Site.Chest!=previous.Chest ||
                !(Vector3.DistanceSquared(candidate.Site.Position,previous.Position)<=0.01f)) return false;
            path.RemoveAt(i);
            path.Insert(0,candidate);
            return true;
        }
        return false;
    }

    // A distant exit can alternate between a map-room search and a live
    // beacon. Losing its incidental detour must not turn an active approach
    // into a new pull. Only take the same chest from this rebuild's filtered
    // optional set. The operation keeps its own failure/interaction budget.
    internal static bool ContinueOptional(List<ObjectiveSite> route, List<ObjectiveSite> optional,
        ObjectiveSite? current, bool passageOpen, bool combat, bool canHunt)
    {
        if (passageOpen || combat || (route.Count == 0 && !canHunt) ||
            current is not { } prior || !Ordinary(prior)) return false;
        // Another ordinary detour can replace this one even when there is
        // no quota. Never pull discovery, passage or required work forward.
        foreach (var next in route)
            if (!Ordinary(next) || next.Key == prior.Key) return false;
        foreach (var site in optional)
        {
            if (!Ordinary(site) || site.Key != prior.Key || site.Chest != prior.Chest ||
                !(Vector3.DistanceSquared(site.Position, prior.Position) <= 0.01f)) continue;
            route.Insert(0,site);
            return true;
        }
        return false;
    }


    // A single reachable map marker is stable even if the live actor lies
    // beyond RoomOf's 30m radius. This ONLY orders optional detours.
    // It never supplies an exit destination or an identity for a HoH lamp.
    internal static int DetourRoom(PassageGoal? goal, int uniqueMarker)
    {
        if (uniqueMarker >= 0 &&
            goal is { IsSearch:false, Room:<0 }) return uniqueMarker;
        return goal?.Room ?? -1;
    }

}
