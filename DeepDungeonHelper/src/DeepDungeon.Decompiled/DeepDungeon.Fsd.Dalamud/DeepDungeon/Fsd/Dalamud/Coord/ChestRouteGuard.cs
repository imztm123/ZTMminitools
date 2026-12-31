#nullable enable
using System.Collections.Generic;
using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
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
}
