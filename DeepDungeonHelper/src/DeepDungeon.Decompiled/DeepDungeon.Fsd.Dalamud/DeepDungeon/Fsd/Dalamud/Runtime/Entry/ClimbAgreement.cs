#nullable enable
using System;
using System.Collections.Generic;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

// Extends the existing party challenge only for a one-shot climb. An offer
// conveys set numbers, never an index or any authorization to reset a slot.
internal sealed class ClimbAgreement(FarmingPlan plan, int insideFloor, PartyClimbSlots local)
{
    private readonly Dictionary<ulong,PartyClimbSlots> _members=new();
    internal bool Inside => insideFloor>0;
    internal int Agreed {get; private set;}
    internal string Prefix => FormattableString.Invariant(
        $"[DDHT:C{plan.ClimbMarker}{plan.DungeonId}{(plan.SummitRush?"S":"N")}{(Inside?"I":"O")}:{insideFloor}:{plan.TeamRoster[..10]}:");

    internal string Extend(string line,bool commit=false) =>
        line[..^1]+":"+(commit?new PartyClimbSlots(PartyClimbSlots.Bit(Agreed),0):local).Encode()+"]";

    internal bool Split(ref string line,out PartyClimbSlots offer)
    {
        offer=default;
        line=FixedPartyChatIdentity.Normalize(line);
        int last=line.LastIndexOf(':');
        if(last<0 || !line.EndsWith(']') ||
            !PartyClimbSlots.Read(line[(last+1)..^1],plan.MaxFloor,out offer)) return false;
        line=line[..last]+"]";
        return true;
    }

    internal bool Receive(ulong sender,PartyClimbSlots offer,bool commit)
    {
        if(sender==0 || !plan.ValidSavedClimb() || !plan.IsTeam || offer.Floors==0) return false;
        if (Inside && offer!=local) return false;
        if (commit)
        {
            if(!plan.TeamMember || offer.Ambiguous!=0 || offer.Floors!=PartyClimbSlots.Bit(offer.Highest) ||
                !_members.TryGetValue(sender,out var advertised) ||
                (local.Floors & advertised.Floors & offer.Floors)!=offer.Floors ||
                ((local.Ambiguous|advertised.Ambiguous)&offer.Floors)!=0) return false;
            Agreed=offer.Highest;
        }
        else _members[sender]=offer;
        return true;
    }

    internal bool Choose(IEnumerable<ulong> ready,out string error)
    {
        var common=local;
        var unique=new HashSet<ulong>();
        error=L10n.Text("队员核档信息不完整，已保留存档。","Incomplete party save check. Saves kept.");
        foreach(var peer in ready)
        {
            if(!unique.Add(peer) || !_members.TryGetValue(peer,out var slots)) return false;
            common=common.Intersect(slots);
        }
        if(plan.TeamMember || unique.Count!=plan.MemberCount || !common.TrySelect(out int entry,out error))
            return false;
        Agreed=entry;
        return true;
    }
}
