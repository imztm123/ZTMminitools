#nullable enable
using System;
using System.Numerics;
using BossMod;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Coord;
using MasterPlayer.MechanicRuntime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class LocalDodgeHeightTests
{
    private static readonly DateTime Now = new(2026,12,29,17,27,19,DateTimeKind.Utc);

    private static EncounterPlanningSnapshot Local(ushort zone,ShapeDistance shape)
    {
        var hints=new AIHints();
        hints.AddForbiddenZone(shape,Now.AddSeconds(5),42,singleImpact:true);
        return EncounterPlanningSnapshot.CaptureLocalHazards(zone,Now,default,hints)!;
    }

    private static EncounterRoute Route(Vector2 start, Vector2 end) =>
        new(0,Now,EncounterRouteKind.Ready,[new(start,0),new(end,2),new(end,6)],0,0,8,"auto-sipp-reuse");

    // Actual incident coordinates. Interpolate the terrain between the logged
    // heights because JSONL does not contain the collision mesh.
    [Theory]
    [InlineData(1108,-385.43375f,2.435607f,300.40375f,-396.625f,0.19900334f,296.625f,-373.43164f,1.9584594f,301.66602f)]
    [InlineData(1107,-371.82938f,2.4176447f,304.5082f,-372.375f,0.28677177f,286.375f,-372.125f,2.177904f,305.125f)]
    public void Sloped_escape_does_not_inherit_an_attack_stand_in_another_room(ushort zone,
        float x,float y,float z,float ex,float ey,float ez,float sx,float sy,float sz)
    {
        var pos=new Vector2(x,z);
        var end=new Vector2(ex,ez);
        var stand=new Vector3(sx,sy,sz);
        var snap=Local(zone,new SDCircle(new WPos(x,z),zone==1108?30:22));
        var request=new NavigationRequest(Now,pos,new(sx,sz),15,16.8f,null,snap){PlayerHeight=y};
        var route=Route(pos,end);
        float? Ramp(Vector3 p,float _) => y+(ey-y)*Vector2.Distance(pos,new(p.X,p.Z))/Vector2.Distance(pos,end);
        var old=NavigationBridgeSafety.CheckPath(new(x,y,z),[pos,end,end],Ramp,intendedEndY:sy);
        Assert.Equal("endpoint-layer-mismatch",old.Reason);
        Assert.True(NavigationSurface.CheckRegionHeights(request,route,stand,Ramp).Allowed);
        Assert.Equal("step-height-cliff",NavigationSurface.CheckRegionHeights(request,route,stand,(_,_)=>y-2).Reason);
        Assert.Equal(old.Reason,NavigationSurface.CheckRegionHeights(request,route,new(ex,sy,ez),Ramp).Reason);
        Assert.Equal(old.Reason,NavigationSurface.CheckRegionHeights(request,route with { Timed=false },stand,Ramp).Reason);
        Assert.Equal(old.Reason,NavigationSurface.CheckRegionHeights(request with {Encounter=null},route,stand,Ramp).Reason);
        Assert.Equal(old.Reason,NavigationSurface.CheckRegionHeights(request with {Encounter=snap with {EncounterId=42}},route,stand,Ramp).Reason);
    }

    [Theory]
    [InlineData(1108,-396.9302f,0.5581782f,298.10583f,-396.875f,298.125f,-373.43164f,1.9584594f,301.66602f)]
    [InlineData(1107,-375.6304f,0.37039137f,279.17352f,-375.625f,279.125f,-377.46582f,1.858769f,295.81458f)]
    public void Corrections_use_actual_ground_and_keep_cross_layer_and_repeat_guards(ushort zone,
        float x,float y,float z,float ex,float ez,float sx,float sy,float sz)
    {
        var player=new Vector3(x,y,z);
        var end=new Vector2(ex,ez);
        var stand=new Vector3(sx,sy,sz);
        var snap=Local(zone,new SDCircle(default,30));
        var route=Route(new(x,z),end);
        var guard=new NavigationCorrectionGuard();
        Assert.Equal(NavigationCorrectionDecision.CrossLayerRejected,guard.Evaluate(1,end,y,sy));
        float? Floor(float? h) => NavigationSurface.CorrectionHeight(player,end,stand,snap,route,(_,_)=>h);
        Assert.Null(Floor(null));
        Assert.Null(NavigationSurface.CorrectionHeight(player,end,null,snap,route,(_,_)=>null));
        Assert.Equal(NavigationCorrectionDecision.CrossLayerRejected,guard.Evaluate(2,end,y,Floor(y+2)!.Value));
        Assert.Equal(NavigationCorrectionDecision.Allow,guard.Evaluate(3,end,y,Floor(y+0.02f)!.Value));
        Assert.Equal(NavigationCorrectionDecision.RepeatedEndpointRejected,guard.Evaluate(4,end,y,Floor(y)!.Value));
        Assert.Equal(sy,NavigationSurface.CorrectionHeight(player,end,new(ex,sy,ez),snap,route,(_,_)=>y));
    }

    [Theory]
    [InlineData(561)]
    [InlineData(785)]
    [InlineData(1108)]
    [InlineData(1290)]
    public void Ordinary_floor_layers_work_for_all_hazard_shapes(ushort zone)
    {
        ShapeDistance[] shapes=[new SDCircle(default,30),new SDDonut(default,8,40),
            new SDCone(default,40,default,60f.Degrees()),new SDRect(default,default(Angle),40,0,3)];
        foreach(var shape in shapes)
        {
            var end=new Vector2(15,0);
            var request=new NavigationRequest(Now,default,default,1,6,null,Local(zone,shape));
            var route=Route(default,end);
            Assert.True(NavigationSurface.CheckRegionHeights(request,route,new(1,3,1),(_,_)=>0).Allowed);
            Assert.False(NavigationSurface.CheckRegionHeights(request,route,new(15,3,0),(_,_)=>0).Allowed);
            Assert.False(NavigationSurface.CheckRegionHeights(request,route,new(1,3,1),(p,_)=>p.X>8?3:0).Allowed);
        }
    }
}
