#nullable enable
using System;
using System.Numerics;
using System.Linq;
using DeepDungeon.Fsd.Dalamud.GameState;
using Lumina.Excel.Sheets;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

// The Eight Sentinels is a separate mesh island. Burnel offers a normal
// game transfer from Revenant's Toll using Warp row 131508. The destination
// is never treated as arrival at Khatun.
internal sealed class OrthosEntranceTransfer
{
    internal const uint WarpId=131508;
    internal const uint PopRange=9560843;
    internal static readonly EntranceRoute Guide=new(3,156,24,1044509,
        new Vector3(16.9527f,20.58435f,-664.5457f),1.85195f);
    internal static readonly Vector3 Exit=new(663.5269f,-.9258871f,-112.3435f);
    internal enum Phase { None,Approach,Prompt,Transition,Done }
    internal Phase State {get;private set;}
    private string? _question;
    private ulong _npc;
    private long _since;
    internal bool Pending=>State is Phase.Prompt or Phase.Transition;
    internal bool Walking=>State==Phase.Approach;
    internal void Skip() { if(State==Phase.None)State=Phase.Done; }

    internal static bool AtHub(EntranceRoute route,uint zone,Vector3 player) =>
        route is {Area:3,Zone:156,Npc:1044504} && zone==156 && Vector3.Distance(player,Guide.Origin)<=75;

    internal bool Start(long now)
    {
        if(State!=Phase.None)return false;
        try
        {
            var npc=Service.DataManager.GetExcelSheet<ENpcBase>().GetRowOrDefault(Guide.Npc);
            var warp=Service.DataManager.GetExcelSheet<Warp>().GetRowOrDefault(WarpId);
            if(!npc.HasValue || !npc.Value.ENpcData.Any(x=>x.RowId==WarpId) ||
                !warp.HasValue || warp.Value.TerritoryType.RowId!=Guide.Zone ||
                warp.Value.PopRange.RowId!=PopRange)return false;
            _question=PtEntryText.Normalize(warp.Value.Question.ExtractText());
            if(string.IsNullOrWhiteSpace(_question))return false;
        }
        catch(Exception) {return false;}
        State=Phase.Approach;
        _since=now;
        return true;
    }

    internal static bool Match(string? expected,string actual,ulong owner,ulong current,
        uint npc,uint zone,Vector3 player,Vector3 position) =>
        !string.IsNullOrWhiteSpace(expected) && PtEntryText.Normalize(actual)==expected &&
        zone==Guide.Zone && owner!=0 && owner==current && Guide.MatchesNpc(npc,position) &&
        EntranceRoute.Near(player,position);

    internal bool Expired(long now)=>now-_since>(State switch
        { Phase.Prompt=>10000,Phase.Transition=>30000,_=>90000 });

    internal bool Reached(uint zone,Vector3 player)
    {
        if(!Pending || zone!=Guide.Zone || Vector3.Distance(player,Exit)>15)return false;
        State=Phase.Done;
        return true;
    }

    internal unsafe bool Interact(long now,ulong id)
    {
        if(!Walking || id==0 || DeepDungeonUi.IsAddonVisible("SelectYesno") ||
           DeepDungeonUi.IsAddonVisible("SelectString") || DeepDungeonUi.IsAddonVisible("Talk") ||
           !NpcInteractionGuard.TryInteract(Guide.Npc,"EO transfer",out _,out var actual,id))return false;
        State=Phase.Prompt;
        _npc=actual;
        _since=now;
        return true;
    }

    internal unsafe bool TryConfirm(long now,Vector3 player,uint zone)
    {
        if(State!=Phase.Prompt || Expired(now) || now-_since<300 ||
            !DeepDungeonUi.TryGetSelectYesNo(out var yes) ||
            !DeepDungeonUi.TryGetConfirmationPromptText(yes,out string current,out _,plainText:true))return false;
        var source=Service.GameObjects.SearchById(_npc);
        if(source==null || !Match(_question,current,_npc,source.GameObjectId,source.BaseId,zone,player,source.Position))
            return false;
        var button=((FFXIVClientStructs.FFXIV.Client.UI.AddonSelectYesno*)yes)->YesButton;
        if(button==null || !button->IsEnabled)return false;
        State=Phase.Transition;
        _since=now;
        return DeepDungeonUi.Fire(yes,0);
    }
}
