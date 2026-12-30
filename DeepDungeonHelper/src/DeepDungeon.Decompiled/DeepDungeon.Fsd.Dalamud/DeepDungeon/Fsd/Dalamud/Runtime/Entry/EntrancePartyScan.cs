#nullable enable
using System;
using System.Numerics;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

// No character identifiers are retained in the scan result or its diagnostics.
internal readonly record struct EntranceMember(uint Zone, uint Entity, uint LoadedEntity,
    bool Loaded, bool Alive, uint Job, Vector3 Position);

internal readonly record struct EntrancePartyScan(int? Nearby, int MissingSlot, string? Reason)
{
    internal bool Complete => Nearby >= 2 && Reason == null;
    internal static EntrancePartyScan Pending(string reason) => new(null,0,reason);

    internal static bool Matches(in TeamRoster roster, string? pinned, int actual) =>
        roster.PartySize is >= 2 and <= 4 && roster.PartySize == actual && roster.Key == pinned;

    internal static bool TryBind(in TeamRoster roster, string? pinned, int actual, ref int expected)
    {
        if (!Matches(roster,pinned,actual) || expected!=0 && expected!=roster.PartySize) return false;
        expected=roster.PartySize;
        return true;
    }

    internal static EntrancePartyScan Inspect(in TeamRoster roster, string? pinned, int actual,
        FarmingMode mode, in EntranceRoute route, Vector3 npc, ReadOnlySpan<EntranceMember> members)
    {
        if (!Matches(roster,pinned,actual) || members.Length!=actual || roster.Index!=-1)
            return Pending("roster");
        int present=0, first=0;
        string? reason=null;
        for (int i=0;i<members.Length;i++)
        {
            var m=members[i];
            string? failure = m.Zone!=route.Zone ? "zone" :
                !m.Loaded ? "object-unloaded" :
                m.Entity is 0 or 0xE0000000 || m.LoadedEntity!=m.Entity ? "entity" :
                !m.Alive ? "dead" :
                mode==FarmingMode.DeepProgression && m.Job==0 ? "job-loading" :
                mode==FarmingMode.DeepProgression && !TeamPolicy.AllowsJob(mode,m.Job) ? "job" :
                MathF.Abs(m.Position.Y-npc.Y)>2.5f ? "height" :
                !EntranceRoute.MemberPresent(route.Zone,m.Zone,m.Loaded,m.Alive,m.Position,npc) ? "distance" : null;
            if (failure==null) present++;
            else if (reason==null) { first=i+1; reason=failure; }
        }
        return new(present,first,reason);
    }
}
