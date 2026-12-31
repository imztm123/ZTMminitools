#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

// Decisions are still local. A party message is never a save receipt or permission to delete.
internal readonly record struct HoardOffer(TargetHoard Goal,int Sets,int Rounds,int Received,int Mask)
{
    internal string Encode() => FormattableString.Invariant(
        $"{Goal.Item}.{Goal.Quantity}.{Goal.Rounds}.{Sets}.{Rounds}.{Received}.{Mask}");

    internal static bool TryRead(string value,uint area,out HoardOffer offer)
    {
        offer=default;
        if (value.Length is <13 or >64) return false;
        string[] fields=value.Split('.');
        if (fields.Length!=7) return false;
        Span<int> nums=stackalloc int[7];
        for(int i=0;i<7;i++)
            if(!int.TryParse(fields[i],NumberStyles.None,CultureInfo.InvariantCulture,out nums[i])) return false;
        var goal=new TargetHoard((uint)nums[0],nums[1],nums[2]);
        if(!goal.Valid(area) || nums[4]>nums[3] || nums[6] is <1 or >255) return false;
        var band=HoardBand.Find(area,goal.Item)!;
        if((nums[6] & ~band.EntryMask)!=0) return false;
        offer=new(goal,nums[3],nums[4],nums[5],nums[6]);
        return offer.Encode()==value;
    }
}

internal sealed class TargetHoardParty(FarmingSession session,bool settlement)
{
    private readonly Dictionary<ulong,int> _masks=new();
    private int? _localMask;
    internal bool IsSettlement => settlement;
    private bool NewSave => !settlement && session.OwnedSlot<0;
    internal string Prefix(int floor) => FormattableString.Invariant(
        $"[DDHT:{session.Plan.DungeonId}:T{(settlement?"E":NewSave?"N":"C")}:{(NewSave?0:floor)}:{session.Plan.TeamRoster[..10]}:");

    private HoardOffer Offer(int mask) => new(session.Plan.Target!,session.DirectedSets,
        session.DirectedRounds,session.SacksReceived,mask);

    internal static bool CanCommit(string? replied,DateTime at,string? payload,DateTime now) =>
        replied is { Length:10 } && payload is { Length:12 } && payload.StartsWith("P:",StringComparison.Ordinal) &&
        TeamLobby.Fresh(at,now) && TeamLobbyChat.MatchesField(payload.AsSpan(2),replied);

    internal static string CommitPrefix(string prefix) => prefix.Replace("[DDHT:","[DDHT:V",StringComparison.Ordinal);

    internal string Extend(string message,bool commit=false)
    {
        var band=session.Plan.TargetBand!;
        int mask=commit ? SharedMask : NewSave && session.Plan.TeamMember ? (_localMask??=MemberMask(band)) : band.EntryMask;
        return message[..^1]+":"+Offer(mask).Encode()+"]";
    }

    // Isolate the extension before passing the ordinary message through the
    // same nonce, channel, roster, party identity and sender checks as READY.
    internal bool Split(ref string text,out HoardOffer offer)
    {
        offer=default;
        text=FixedPartyChatIdentity.Normalize(text);
        int last=text.LastIndexOf(':');
        if(last<1 || !text.EndsWith(']') ||
            !HoardOffer.TryRead(text[(last+1)..^1],session.Plan.DungeonId,out offer))return false;
        text=text[..last]+"]";
        return true;
    }

    internal bool Agree(ulong sender,HoardOffer incoming)
    {
        if (sender==0 || !incoming.Goal.Valid(session.Plan.DungeonId) || incoming.Mask<=0 ||
            (incoming.Mask & ~HoardBand.Find(session.Plan.DungeonId,incoming.Goal.Item)!.EntryMask)!=0 ||
            incoming.Sets!=session.DirectedSets || incoming.Rounds!=session.DirectedRounds ||
            incoming.Received!=session.SacksReceived) return false;
        if (session.Plan.TeamMember && !session.PlanConfirmed)
        {
            if (!NewSave || !session.AcceptLeaderGoal(incoming.Goal)) return false;
        }
        if (incoming.Goal!=session.Plan.Target) return false;
        _masks[sender]=incoming.Mask;
        return true;
    }

    internal int SharedMask
    {
        get
        {
            int mask=session.Plan.TargetBand!.EntryMask;
            if(session.Plan.TeamMember) mask &= _localMask??mask;
            foreach(var allowed in _masks.Values) mask&=allowed;
            return mask;
        }
    }

    // Only the leader sees the floor-selection menu. Members report the
    // cleared prerequisite sets. The live enabled options remain authoritative.
    internal static int ClearedMask(HoardBand band,Func<int,bool> cleared)
    {
        int mask=HoardBand.Bit(1);
        if (band.Dungeon==1)
        {
            if (cleared(50)) mask|=HoardBand.Bit(51);
        }
        else if(cleared(30))
        {
            mask|=HoardBand.Bit(21);
            if (band.Dungeon==4)
            {
                mask|=HoardBand.Bit(31);
                if (cleared(50)) mask|=HoardBand.Bit(51);
                if (cleared(70)) mask|=HoardBand.Bit(71);
            }
        }
        return mask & band.EntryMask;
    }

    private static int MemberMask(HoardBand band)
    {
        try
        {
            var ids=new Dictionary<int,uint>();
            foreach(var row in Service.DataManager.GetExcelSheet<ContentFinderCondition>())
            {
                if(row.ContentType.RowId!=21 || row.ContentLinkType!=1 ||
                    !GameState.DungeonCatalog.TryGetByTerritoryId(row.TerritoryType.RowId,out var area) ||
                    area.DutyDungeonId!=band.Dungeon ||
                    !area.TerritoryFloorRanges.TryGetValue(row.TerritoryType.RowId,out var range)) continue;
                ids[range.endFloor]=row.Content.RowId;
            }
            // Missing rows are not evidence of a low-level character. Refuse
            // the READY reply rather than silently coercing an unknown profile to F1.
            if (band.EntryMask==1) return 1;
            if (!ids.ContainsKey(band.Dungeon==1 ? 50 : 30) ||
                band.Dungeon==4 && (!ids.ContainsKey(50) || !ids.ContainsKey(70))) return 0;
            return ClearedMask(band,end=>ids.TryGetValue(end,out var id) && id!=0 && UIState.IsInstanceContentCompleted(id));
        }
        catch { return 0; }
    }
}
