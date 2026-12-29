#nullable enable
using System;
using System.Numerics;
using BossMod;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal static class LocalDodgeSafety
{
    internal const string Drone = "orthos-drone-32874";
    private const float Preferred = 12f;
    internal static bool IsDrone(EncounterPlanningSnapshot? s) =>
        s is { Territory:1108, UsesDutyTerrain:true, EncounterId:0, Hazards.Length:1 } &&
        s.Hazards[0].Geometry?.Kind == Drone && s.Hazards[0].Shape is SDCircle;

    // Keep the original 10m envelope in confined spaces, short casts or overlaps.
    // A clear route beyond the extra margin must exist before asking SIPP for it.
    internal static EncounterPlanningSnapshot PreferDroneMargin(EncounterPlanningSnapshot s, Vector3 player,
        float speed, DateTime now, INavigationTerrain? map)
    {
        if (!IsDrone(s) || map==null || !float.IsFinite(speed) || speed<=0) return s;
        var h=s.Hazards[0];
        var g=h.Geometry!;
        var center=new Vector2(g.OriginX,g.OriginZ);
        var current=new Vector2(player.X,player.Z);
        var delta=current-center;
        float distance=delta.Length();
        if (!float.IsFinite(distance) || distance>Preferred+1f || h.Activation<=now) return s;
        float budget=(float)(h.Activation-now).TotalSeconds*Math.Min(6f,speed);
        if (budget<Preferred+1f-distance) return s;
        float direction=MathF.Atan2(delta.Y,delta.X);
        for (int i=0;i<17;i++)
        {
            float angle=direction+((i+1)/2)*(i%2==0?1:-1)*MathF.PI/16;
            Vector2 end=center+new Vector2(MathF.Cos(angle),MathF.Sin(angle))*(Preferred+1f);
            if (Vector2.Distance(current,end)>budget || Vector2.Dot(delta,end-current)<-0.001f ||
                !map.CanStandXZ(end) || !map.CanTraverseFromGrounded(player,end)) continue;
            var buffered=h with {Shape=new SDCircle(new WPos(center.X,center.Y),Preferred)};
            return s with { Hazards=[buffered] };
        }
        return s;
    }

    // Do not steer a player who has already cleared a lone blast back to the
    // minimum distance while waiting for its action effect.
    internal static bool PullsBackToBlast(EncounterPlanningSnapshot? s, Vector2 player,
        NavigationCommand command, DateTime now)
    {
        if (!IsDrone(s) || s!.Hazards[0].Activation<=now || command.Kind==NavigationCommandKind.Replan) return false;
        var g=s.Hazards[0].Geometry!;
        var center=new Vector2(g.OriginX,g.OriginZ);
        float current=Vector2.Distance(player,center);
        if (current<g.OuterRadius+0.6f) return false;
        float limit=MathF.Min(current,Preferred+0.6f)-0.03f;
        bool Enters(Vector2 end)
        {
            Vector2 d=end-player;
            if (d.LengthSquared()<0.000001f) return false;
            float t=Math.Clamp(Vector2.Dot(center-player,d)/d.LengthSquared(),0f,1f);
            return Vector2.DistanceSquared(player+d*t,center)<limit*limit;
        }
        return (command.Correction is { } correction && Enters(correction)) ||
            (command.Kind==NavigationCommandKind.Move && Enters(command.Target));
    }
}
