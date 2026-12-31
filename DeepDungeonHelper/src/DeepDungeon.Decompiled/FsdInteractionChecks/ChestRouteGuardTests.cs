using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using Xunit;
using Work=DeepDungeon.Fsd.Dalamud.Coord.RoomSitePlanner.RouteWorkItem;

namespace FsdInteractionChecks;

public sealed class ChestRouteGuardTests
{
    private static readonly ObjectiveSite A=new(1,ObjectiveSiteKind.ConfirmedChest,-1,
        new(233.2696f,0,376.5526f),5,3,ObjectiveSiteStatus.Open,null,FloorChestKind.Gold,"chest:1073799043");
    private static readonly ObjectiveSite B=A with {Key="chest:1073799049",Position=new(405.0117f,0,270.6995f)};
    private static readonly ObjectiveSite C=A with {Key="chest:1073799045",Position=new(349.4768f,0,227.1159f)};
    private static Work TaskFor(ObjectiveSite s)=>new(s,0,0);

    [Fact]
    public void HoH25_visible_and_cached_assign_the_same_room_even_at_28_to_30_metres()
    {
        var dist=new RoomSitePlanner.RoomDistanceEstimator(
            [(15,new(216,0,354)), (7,new(328,0,246)), (13,new(384,0,300)), (8,new(384,0,246))],(_,_)=>null);
        foreach (var (chest,room) in new[]{(A,15),(B,-1),(C,7)})
        {
            Assert.Equal(room,ChestRouteGuard.Assign(chest,dist).RoomIndex);
            Assert.Equal(room,ChestRouteGuard.Assign(chest with {Id=-3,RoomIndex=room},dist).RoomIndex);
        }
        Assert.Equal(A with {Chest=FloorChestKind.Banded}, ChestRouteGuard.Assign(A with {Chest=FloorChestKind.Banded},dist));
    }

    [Fact]
    public void A_changing_visibility_order_cannot_reverse_an_active_leg()
    {
        ObjectiveSite previous=B;
        for (int i=0;i<104;i++)
        {
            var updated=B with {Id=i%2==0?1:-3};
            List<Work> path=[TaskFor(A),TaskFor(C),TaskFor(updated)];
            if (i%2!=0) path.Reverse();
            ChestRouteGuard.Retain(path,previous,true,false);
            Assert.Equal(updated,path[0].Site);
            previous=path[0].Site;
        }
    }

    [Fact]
    public void Combat_removed_completed_special_or_changed_chests_and_other_work_always_yield()
    {
        foreach(var head in new[]{A with {Chest=FloorChestKind.Banded},A with {Kind=ObjectiveSiteKind.Passage},
            A with {Kind=ObjectiveSiteKind.Quota},A with {Kind=ObjectiveSiteKind.RoomProbe},A with {Kind=ObjectiveSiteKind.Hoard}})
            Assert.False(ChestRouteGuard.Retain([TaskFor(head),TaskFor(B)],B,true,false));
        Assert.False(ChestRouteGuard.Retain([TaskFor(A),TaskFor(B)],B,true,true));
        Assert.False(ChestRouteGuard.Retain([TaskFor(A),TaskFor(B)],B,false,false));
        Assert.False(ChestRouteGuard.Retain([TaskFor(A),TaskFor(C)],B,true,false));
        foreach (var invalid in new[]{B with {Status=ObjectiveSiteStatus.Done},B with {Chest=FloorChestKind.Silver},
            B with {Position=A.Position},B with {Position=new(float.NaN,1,2)}})
            Assert.False(ChestRouteGuard.Retain([TaskFor(A),TaskFor(invalid)],B,true,false));
    }
}
