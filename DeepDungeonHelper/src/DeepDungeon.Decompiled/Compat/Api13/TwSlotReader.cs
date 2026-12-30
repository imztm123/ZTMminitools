#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using OmenTools.Extensions;

namespace DeepDungeon.Fsd.Dalamud.GameState;

internal sealed class TwStableRows
{
    private (nint Window, uint Instance, nint List, uint Dungeon, bool Delete, ulong Player,
        SaveSlotSnapshot First,SaveSlotSnapshot Second)? _last;
    private long _start,_seen;
    internal void Reset()=>_last=null;
    internal bool Observe(nint window,uint instance,nint list,uint dungeon,bool deleting,ulong player,
        IReadOnlyList<SaveSlotSnapshot> rows,long now)
    {
        if (rows.Count!=2 || rows[0].Index!=0 || rows[1].Index!=1 || player==0 || window==0 || list==0)
        { Reset();return false; }
        var next=(window,instance,list,dungeon,deleting,player,rows[0],rows[1]);
        if(_last!=next || now<_seen || now-_seen>2500)
        {
            _start=now;
            _last=next;
        }
        _seen=now;
        return now-_start>=180;
    }
}

internal static unsafe class TwSlotReader
{
    internal static readonly TwStableRows Stable=new();
    internal unsafe delegate AtkComponentList* ResolveList(AtkResNode* node);
    // Keep native type discrimination. Neither the node id nor the component
    // reference (1005 in both observed layouts) is a sufficient type check.
    internal static string? FindList(AtkUldManager* manager, ResolveList resolve,
        out AtkComponentList* list, out int candidates, out ushort listType, out uint listNode)
    {
        list=null; candidates=0; listType=0; listNode=0;
        if(!TwRowReader.CheckList(manager,256))return "addon-layout";
        var nodes=manager->NodeList;
        int length=manager->NodeListCount;
        for(int i=0;i<length;i++)
        {
            var node=nodes[i];
            if(node==null)continue;
            if(!TwRowReader.Readable(node,(nuint)sizeof(AtkResNode)))return "addon-node";
            if(!TwRowReader.ComponentCandidate(node->Type))continue;
            candidates++;
            if(!TwRowReader.Readable(node,(nuint)sizeof(AtkComponentNode)))return "component-node";
            var component=((AtkComponentNode*)node)->Component;
            if(!TwRowReader.Readable(component,(nuint)sizeof(AtkComponentBase)))return "component-not-ready";
            var current=resolve(node);
            if(current==null)continue;
            if((AtkComponentBase*)current!=component || component->OwnerNode!=(AtkComponentNode*)node)
                return "list-owner";
            if(list!=null && list!=current)return "multiple-lists";
            list=current;
            listType=(ushort)node->Type;
            listNode=node->NodeId;
        }
        if(nodes!=manager->NodeList || length!=manager->NodeListCount)return "list-changed";
        if(list==null)return "list-not-found";
        if(!TwRowReader.Readable(list,(nuint)sizeof(AtkComponentList)))return "list-unreadable";
        return list->IsUpdatePending ? "list-pending" : null;
    }

    internal static bool Read(uint expected,bool? delete,out IReadOnlyList<SaveSlotSnapshot> slots,out string error,int? confirmSlot=null)
    {
        slots=Array.Empty<SaveSlotSnapshot>();
        error="";
        var notes=new List<object>(2);
        int? area=null;
        bool? deleting=null;
        uint? window=null;
        int candidates=0; ushort listType=0; uint listNode=0;
        int? count=null;
        int? selected=null;
        bool emptyLabel=false,failedLabel=false,completedLabel=false;
        string Issue(string reason,bool transient=false)
        {
            if(!transient)Stable.Reset();
            TwTrace.Emit("tw-save-read",new { reason,expected,area,delete,deleting,window,candidates,listType,listNode,count,selected,
                emptyLabel,failedLabel,completedLabel,rows=notes },"save-read",reason);
            return "存檔列表尚未確認，未操作 ["+reason+"]";
        }
        try
        {
            if(!DeepDungeonUi.TryGetVisibleAddon("DeepDungeonSaveData",out var addon) ||
                !TwRowReader.Readable(addon,(nuint)sizeof(AtkUnitBase)) || !addon->IsAddonAndNodesReady())
            { error=Issue("addon-not-ready");return false; }
            window=addon->Id;
            if(!TwRowReader.CheckList(&addon->UldManager,256) || addon->AtkValuesCount is <12 or >512 ||
                !TwRowReader.Readable(addon->AtkValues,(nuint)addon->AtkValuesCount*(nuint)sizeof(AtkValue)))
            { error=Issue("addon-layout");return false; }
            area=EntryUiReader.IntAt(addon,11);
            if(area is not (>=1 and <=4) || expected!=0 && area!=expected ||
                !PtEntryText.TryForDungeon((uint)area.Value,out var text))
            {error=Issue("dungeon-mismatch");return false;}
            var title=EntryUiReader.StringAt(addon,10);
            deleting=title==text.DeleteSaveTitle;
            if(string.IsNullOrWhiteSpace(title) || text.ReadSaveTitle==text.DeleteSaveTitle ||
                !deleting.Value && title!=text.ReadSaveTitle || delete.HasValue && delete!=deleting)
            {error=Issue("list-purpose");return false;}
            ulong player=Service.PlayerState.ContentId;
            if(player==0 || Service.LocalPlayer==null)
            {error=Issue("player-loading");return false;}
            var issue=FindList(&addon->UldManager,static node=>node->GetAsAtkComponentList(),
                out var list,out candidates,out listType,out listNode);
            if(issue!=null){error=Issue(issue);return false;}
            if(!TwRowReader.Readable(list->VirtualTable,(nuint)sizeof(AtkComponentList.AtkComponentListVirtualTable)) ||
               list->VirtualTable->GetItemCount==null){error=Issue("list-initializing");return false;}
            count=list->GetItemCount();
            selected=list->SelectedItemIndex;
            if(count!=2){error=Issue("list-count");return false;}
            if(confirmSlot.HasValue && (confirmSlot is <0 or >1 || selected!=confirmSlot && selected!=-1))
            {error=Issue("confirmation-slot-changed");return false;}
            var sheet=Service.DataManager.GetExcelSheet<Addon>();
            string Label(uint row)=>sheet?.GetRowOrDefault(row)?.Text.ExtractText().Trim()??"";
            var labels=new TwSaveLabels(Label(10404),Label(10499),Label(10497));
            emptyLabel=labels.Empty.Length>0;
            failedLabel=!string.IsNullOrWhiteSpace(labels.Failed);
            completedLabel=!string.IsNullOrWhiteSpace(labels.Completed);
            if(!emptyLabel){error=Issue("empty-label-unavailable");return false;}
            var rows=new SaveSlotSnapshot[2];
            var visited=new HashSet<nint>();
            string? problem=null;
            for(int i=0;i<rows.Length;i++)
            {
                var renderer=list->GetItemRenderer(i);
                var reader=new TwRowReader(visited);
                if(!reader.Capture(renderer,i))
                {
                    notes.Add(new {i,layout=reader.Diagnostic(labels)});
                    error=Issue(reader.Error);return false;
                }
                bool disabled=list->GetItemDisabledState(i);
                bool ok=TwRowPolicy.Select((uint)area.Value,i,disabled,labels,reader.Texts,out rows[i],out var reason,
                    deleteList:delete==true && deleting==true);
                notes.Add(new {i,disabled,reason,layout=reader.Diagnostic(labels)});
                if(!ok)problem??=reason;
                if(renderer!=list->GetItemRenderer(i) || renderer->ListItemIndex!=i ||
                    disabled!=list->GetItemDisabledState(i)){error=Issue("row-changed");return false;}
            }
            if(problem!=null){error=Issue(problem);return false;}
            if(list->IsUpdatePending || list->GetItemCount()!=count || Service.PlayerState.ContentId!=player ||
               addon->Id!=window || area!=EntryUiReader.IntAt(addon,11) || title!=EntryUiReader.StringAt(addon,10))
            {error=Issue("list-changed");return false;}
            if(!Stable.Observe((nint)addon,addon->Id,(nint)list,(uint)area.Value,deleting.Value,player,rows,Environment.TickCount64))
            {error=Issue("stabilizing",true);return false;}
            slots=rows;
            TwTrace.Emit("tw-save-read",new { reason="stable",expected,area,deleting,window,candidates,listType,listNode,count,selected,
                emptyLabel,failedLabel,completedLabel,rows=notes },"save-read",
                $"ok-{area}-{deleting}-{rows[0].StartFloor}-{rows[1].StartFloor}-{rows[0].Enterable}-{rows[1].Enterable}");
            return true;
        }
        catch(Exception ex) { error=Issue("read-"+ex.GetType().Name);return false; }
    }
}
