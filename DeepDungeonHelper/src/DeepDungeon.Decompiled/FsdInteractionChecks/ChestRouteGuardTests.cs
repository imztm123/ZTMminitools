using System.Numerics;
using DeepDungeon.Fsd.Core;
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

    [Fact]
    public void PT32_exit_popping_in_does_not_abandon_the_chest_to_start_a_pull()
    {
        var chest = A with { Key="chest:1073745759", Position=new(-356,0,441), RoomIndex=21 };
        ObjectiveSite? head = null;
        int kept=0;
        for(int step=0;step<367;step++)
        {
            // 184 marker plans, 183 live beacon plans. Both chests still eligible.
            var observed=chest with { Id=step%2==0 ? -3 : 1, RoomIndex=step%2==0 ? 21 : -1 };
            System.Collections.Generic.List<ObjectiveSite> route = step%2==0 ? [observed] : [];
            if (ChestRouteGuard.ContinueOptional(route, [B,observed], head,false,false,true)) kept++;
            Assert.Equal(observed,Assert.Single(route));
            head=route[0];
        }
        Assert.Equal(183,kept);
    }

    [Fact]
    public void Optional_chest_never_replaces_required_work_or_defeats_filters()
    {
        foreach(var replacement in new[]{B, A with { Kind=ObjectiveSiteKind.Hoard },A with { Chest=FloorChestKind.Banded },
            A with { Status=ObjectiveSiteStatus.Done }, A with { Position=B.Position }, A with { Chest=FloorChestKind.Silver }})
        {
            Assert.False(ChestRouteGuard.ContinueOptional([], [replacement], A,false,false,true));
            if (replacement.Kind!=ObjectiveSiteKind.ConfirmedChest || replacement.Chest==FloorChestKind.Banded ||
                replacement.Key==A.Key)
                Assert.False(ChestRouteGuard.ContinueOptional([replacement], [A], A,false,false,true));
        }
        Assert.False(ChestRouteGuard.ContinueOptional([], [], A,false,false,true));
        Assert.False(ChestRouteGuard.ContinueOptional([], [A], null,false,false,true));
        Assert.False(ChestRouteGuard.ContinueOptional([], [A], A,true,false,true));
        Assert.False(ChestRouteGuard.ContinueOptional([], [A], A,false,true,true));
        Assert.False(ChestRouteGuard.ContinueOptional([], [A], A,false,false,false));
    }


    [Fact]
    public void Ordinary_detours_can_reorder_or_drop_an_approach_without_granting_rights_to_closed_chests()
    {
        System.Collections.Generic.List<ObjectiveSite> route=[B];
        Assert.True(ChestRouteGuard.ContinueOptional(route,[A,B],A,false,false,false));
        Assert.Equal(new[]{A,B},route);
        Assert.False(ChestRouteGuard.ContinueOptional(route,[A,B],A,false,false,true));
        Assert.False(ChestRouteGuard.ContinueOptional([B],[B],A,false,false,true));
        foreach(var kind in new[]{ObjectiveSiteKind.RoomProbe,ObjectiveSiteKind.Passage,ObjectiveSiteKind.Candidate,
            ObjectiveSiteKind.HoardIndicator,ObjectiveSiteKind.Hoard,ObjectiveSiteKind.PassageSearch})
            Assert.False(ChestRouteGuard.ContinueOptional([B with {Kind=kind}], [A,B], A,false,false,true));
    }


    [Fact]
    public void PT32_optional_room_is_stable_in_either_load_order_and_never_changes_exit_identity()
    {
        var rooms=new RoomSitePlanner.RoomDistanceEstimator(
            [(16,new(-364,0,346.0514f)),(21,new(-364,0,419.1201f))],(_,_)=>null);
        Vector3 lamp=new(-364.1983f,2,456.0354f);
        var actor=new PassageGoal(rooms.RoomOf(lamp),lamp,1073745751);
        Assert.Equal(-1,actor.Room);
        var marker=new PassageGoal(21,new(-364,0,419.1201f));
        Assert.Equal(21,rooms.RoomOf(new(-356,2,441)));
        foreach(var current in new[]{actor,marker,actor,marker})
            Assert.Equal(21,ChestRouteGuard.DetourRoom(current,21));
        Assert.Equal(-1,ChestRouteGuard.DetourRoom(actor,-1));
        Assert.Equal(-1,ChestRouteGuard.DetourRoom(null,21));
        Assert.Equal(16,ChestRouteGuard.DetourRoom(actor with {Room=16},21));
        Assert.Equal(-1,actor.Room);
        Assert.Equal(lamp,actor.Position);
    }


    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public void Moving_across_visibility_edge_only_changes_source_not_room(bool open,bool combat)
    {
        var actor=new PassageGoal(-1,new(-364.1983f,2,456.0354f),1073745751);
        var search=new PassageGoal(21,new(-364,0,419.1201f));
        var room=ChestRouteGuard.DetourRoom(search,-1);
        Assert.Equal(21,room);
        for(int i=0; i<367;i++)
        {
            bool visible=i%2==0;
            Assert.Equal(room,ChestRouteGuard.DetourRoom(visible?actor:search,visible?21:-1));
        }
        // Stability of metadata must not grant a lock during combat or after unlock.
        Assert.Equal(!combat && !open,ChestRouteGuard.ContinueOptional([], [A], A,open,combat,true));
    }

}
