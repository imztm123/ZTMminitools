#nullable enable
using System;
using System.Numerics;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

// These are mesh destinations only. Never turn a sample into an object,
// an interaction, a receipt or evidence of completion. Sampled from a 1108
// floor 100 descent, where the real actor first loaded ~103 m away.
internal static class OrthosSummitApproach
{
    internal const uint Territory=1108;
    private static readonly Vector3[] Descent =
    [
        new(15.8f,-639.8f,385.5f),
        new(9.08f,-655.47f,323.62f),
        new(-37f,-668.5f,237.3f),
        new(-49.2f,-678.7f,166.7f),
        new(-15.8f,-690.2f,115.6f),
        new(0f,-694.955f,6f)
    ];

    internal static bool IsLeg(in TerminalTarget target) =>
        target is { Leg:TerminalLeg.OrthosDescent, DungeonId:3, Floor:100, ObjectId:0,
            BaseId:ResultAltarPolicy.OrthosAltarBaseId, Position: { } point } &&
        point==Descent[^1];

    // First let a mesh find its own complete route to the reward area.
    // Only if it cannot do so, try independent *forward* intermediate
    // projections. The player's previous detours and timing are not a path.
    internal static bool TryProbe(Vector3 player,int index,out Vector3 point)
    {
        point=Descent[^1];
        if(index==0)return true;
        for(int i=0;i<Descent.Length-1;i++)
        {
            var probe=Descent[i];
            if(player.Z<=probe.Z+6f || Vector3.DistanceSquared(player,probe)<49f)continue;
            if(--index!=0)continue;
            point=probe;
            return true;
        }
        return false;
    }

    internal static bool TryWaypoint(uint dungeon,int floor,uint territory,uint expected,
        Vector3 player,bool observed,bool failed,out TerminalTarget waypoint)
    {
        waypoint=default;
        if (dungeon!=3 || floor!=100 || territory!=Territory || expected!=ResultAltarPolicy.OrthosAltarBaseId ||
            observed || failed || !float.IsFinite(player.LengthSquared()) ||
            player.Z is < 0 or > 465 || player.Y is < -715 or > -605 || Math.Abs(player.X)>130)
            return false;
        if(Vector3.DistanceSquared(player,Descent[^1])<64f)return false;
        waypoint=new(TerminalLeg.OrthosDescent,expected,Descent[^1],DungeonId:dungeon,Floor:floor);
        return true;
    }

    internal static bool Expired(DateTime start,DateTime accessible,DateTime dispatched,DateTime now) =>
        accessible==default && dispatched==default
            ? start!=default && (now-start).TotalSeconds>=240
            : TerminalTiming.InteractionExpired(accessible==default?start:accessible,accessible,dispatched,now);
}
