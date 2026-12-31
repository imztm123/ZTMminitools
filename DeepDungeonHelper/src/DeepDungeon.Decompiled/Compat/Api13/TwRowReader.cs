#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using FFXIVClientStructs.FFXIV.Component.GUI;
using FFXIVClientStructs.FFXIV.Client.System.String;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;
using Lumina.Text.Payloads;

namespace DeepDungeon.Fsd.Dalamud.GameState;

// Snapshot values only. UI pointers are only dereferenced on the UI thread during Capture.
internal readonly record struct TwRowLabel(uint Id, ushort Kind, int Depth, string Text);
internal readonly record struct TwSaveLabels(string Empty, string? Failed, string? Completed);

internal static class TwRowPolicy
{
    private static readonly Regex FloorText=new(
        @"\A(?:(?:第\s*)?([0-9]{1,3})\s*[層层]|(?:Floor\s+)([0-9]{1,3})|B?([0-9]{1,3})F)\z",
        RegexOptions.CultureInvariant|RegexOptions.IgnoreCase|RegexOptions.NonBacktracking);
    private static string Hash(string s)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    internal static bool TryFloor(string text,out int floor)
    {
        floor=0;
        if(text.Length>40)return false;
        if(text.AsSpan().ContainsAnyInRange('０','９'))
            text=string.Create(text.Length,text,static (span,s)=>{
                for(int i=0;i<s.Length;i++)span[i]=s[i] is >= '０' and <= '９' ? (char)('0'+(s[i]-'０')) : s[i];
            });
        var m=FloorText.Match(text.Trim());
        if(!m.Success)return false;
        return int.TryParse(m.Groups[1].Value+m.Groups[2].Value+m.Groups[3].Value,out floor) && floor>0;
    }

    internal static string Category(string text,TwSaveLabels labels,out int floor)
    {
        floor=0;
        if(text.Length==0)return "blank";
        if(text==labels.Empty.Trim())return "empty";
        if(SaveSlotUiPolicy.IsBlockingMessage(text,labels.Failed,labels.Completed))
            return text==labels.Failed?"failed":"completed";
        if(text is "讀取中" or "读取中" or "載入中" or "加载中" or "Loading" or "..." or "…" ||
            text.StartsWith("讀取中",StringComparison.Ordinal) || text.StartsWith("載入中",StringComparison.Ordinal))
            return "loading";
        // A missing optional sheet row never converts an explicit warning into an enterable save.
        if(text is "失敗" or "攻略失敗" or "已失敗" or "已完成" or "通關" or "已通關" or "鎖定" or
           "已鎖定" or "無法進入" or "Failed" or "Cleared" or "Locked")return "blocked";
        if(TryFloor(text,out floor))return "floor";
        if(text.Any(char.IsDigit) && (text.Contains('層') || text.Contains('层') ||
            text.Contains("Floor",StringComparison.OrdinalIgnoreCase)))return "invalid-floor";
        if(text.Any(char.IsDigit))return "counter";
        return "label";
    }

    internal static bool Select(uint dungeon,int index,bool disabled,TwSaveLabels labels,
        IReadOnlyList<TwRowLabel> nodes,out SaveSlotSnapshot slot,out string reason,bool deleteList=false)
    {
        slot=default;
        reason="invalid-row";
        if(dungeon is <1 or >4 || index is <0 or >1 || nodes.Count is 0 or >TwRowReader.MaxNodes)return false;
        if(string.IsNullOrWhiteSpace(labels.Empty) || labels.Empty.Length>128 ||
            TryFloor(labels.Empty,out _) || SaveSlotUiPolicy.IsBlockingMessage(labels.Empty.Trim(),labels.Failed,labels.Completed) ||
            !labels.Empty.Any(char.IsLetter)) {reason="empty-label-unavailable";return false;}
        bool empty=false,blocked=false,failed=false,completed=false;
        int start=0;
        var other=new StringBuilder();
        var identity=new List<string>();
        foreach(var node in nodes)
        {
            string text=node.Text.Trim();
            if(text.Length>256){reason="oversize";return false;}
            // TW can include the row title as a visible text node even for a new save.
            // It carries no progress. Only ignore an exact title for this renderer.
            if(text is "存檔1" or "存檔2" or "存檔１" or "存檔２")
            {
                if(text[^1] != '1'+index && text[^1] != '１'+index){ reason="row-title-index"; return false; }
                continue;
            }
            string kind=Category(text,labels,out int floor);
            switch(kind)
            {
                case "blank": continue;
                case "loading": case "invalid-floor": reason=kind;return false;
                case "empty": empty=true;continue;
                case "floor":
                    if(floor>(dungeon==1?200:100)){reason="outside-dungeon";return false;}
                    if(start!=0 && start!=floor){reason="conflicting-floors";return false;}
                    start=floor;continue;
                case "failed": failed=true;break;
                case "completed": completed=true;break;
                case "blocked": blocked=true;break;
                case "label":
                    if(text.Any(char.IsLetter))identity.Add(text);
                    break;
            }
            other.Append(node.Id).Append(':').Append(node.Kind).Append(':').Append(text.Length).Append(':').Append(text);
        }
        if(empty && (start!=0 || other.Length!=0)){reason="conflicting-empty";return false;}
        if(!empty && start==0){reason="progress-unreadable";return false;}
        // Only an explicitly verified delete list can select a failed row.
        // Entry still rejects it. Disabled, ambiguous and completed rows never qualify.
        bool selectable = !disabled && !blocked && !completed &&
            (failed ? deleteList && !empty : empty || start%10==1);
        string progress=empty ? labels.Empty.Trim() : $"第{start}層";
        string source=empty || identity.Count==0 ? "" : Hash(string.Join("\u001f",identity));
        if(!SaveSlotUiPolicy.TryParse(index,progress,labels.Empty,source,selectable,out var parsed,out _) ||
            parsed.Empty!=empty || parsed.StartFloor!=start) {reason="invalid-progress";return false;}
        slot=parsed with { CompletedSelectable=deleteList && completed && !empty && !disabled && !failed && !blocked,
            RowFingerprint=Hash($"{dungeon}/{index}/{start}/{empty}/{other}") };
        reason=blocked?"blocked":failed?"failed":disabled?"disabled":empty?"empty":"occupied";
        return true;
    }
}

internal sealed class TwRowReader
{
    // Live 7.3 layouts use component references starting at 1000. The API 13
    // reference enum starts at 10000. A reference number never identifies a List.
    internal static bool ComponentCandidate(NodeType type) => (ushort)type >= 1000;

    internal const int MaxNodes=96;
    private const int MaxDepth=8;
    private readonly HashSet<nint> _visited=new(),_active=new();
    private readonly HashSet<nint> _otherRows;
    private readonly List<TwRowLabel> _texts=new();
    private readonly List<(uint Id,ushort Type,int Depth,bool Visible)> _shape=new();
    internal IReadOnlyList<TwRowLabel> Texts=>_texts;
    internal string Error {get;private set;}="";
    private int _steps;
    private nint _owner;
    internal TwRowReader(HashSet<nint> priorRows)=>_otherRows=priorRows;
    private bool Fail(string why){Error=why;return false;}

    // No raw labels or pointers in diagnostic output, even when the UI is unrecognised.
    internal object Diagnostic(TwSaveLabels labels)=>new {
        nodes=_shape.Select(x=>new { id=x.Id,type=x.Type,depth=x.Depth,visible=x.Visible }).ToArray(),
        text=_texts.Select(n=>{
            var kind=TwRowPolicy.Category(n.Text,labels,out var floor);
            return new {id=n.Id,type=n.Kind,depth=n.Depth,kind,length=n.Text.Length,
                digits=n.Text.Count(char.IsDigit),floorMarker=n.Text.Contains('層')||n.Text.Contains('层'),floor=kind=="floor" && floor<=200?floor:(int?)null};
        }).ToArray()
    };

    internal static unsafe bool Readable(void* address,nuint bytes)
    {
        if(address==null || (nuint)address<65536 || bytes==0 || (nuint)address>nuint.MaxValue-bytes)return false;
        global::TerraFX.Interop.Windows.MEMORY_BASIC_INFORMATION page;
        if(global::TerraFX.Interop.Windows.Windows.VirtualQuery(address,&page,(nuint)sizeof(global::TerraFX.Interop.Windows.MEMORY_BASIC_INFORMATION))==0)
            return false;
        return page.State==0x1000 && (page.Protect&0x100)==0 && (page.Protect&0xff) is 2 or 4 or 8 or 32 or 64 or 128 &&
            (nuint)address+bytes<=(nuint)page.BaseAddress+page.RegionSize;
    }

    internal static unsafe bool CheckList(AtkUldManager* manager,int max)
    {
        if(manager==null || manager->NodeListCount<1 || manager->NodeListCount>max ||
            manager->NodeListSize!=0 && manager->NodeListCount>manager->NodeListSize)return false;
        return Readable(manager->NodeList,(nuint)manager->NodeListCount*(nuint)sizeof(nint));
    }

    internal unsafe bool Capture(AtkComponentListItemRenderer* row,int index)
    {
        if(!Readable(row,(nuint)sizeof(AtkComponentListItemRenderer)) || row->ListItemIndex!=index || index is <0 or >1)
            return Fail("renderer-index");
        _owner=(nint)row->OwnerNode;
        if (_owner!=0 && (!Readable(row->OwnerNode,(nuint)sizeof(AtkComponentNode)) ||
            (row->OwnerNode->NodeFlags & NodeFlags.Visible)==0))return Fail("renderer-hidden");
        if(!Manager(&row->UldManager,0))return false;
        _otherRows.UnionWith(_visited);
        return true;
    }

    private unsafe bool Manager(AtkUldManager* m,int depth)
    {
        if(!CheckList(m,MaxNodes))return Fail("row-node-count");
        int count=m->NodeListCount;
        var list=m->NodeList;
        for(int i=0;i<count;i++)
        {
            if(list[i]==null)return Fail("null-node");
            if(!Visit(list[i],depth))return false;
        }
        return m->NodeList==list && m->NodeListCount==count || Fail("layout-changing");
    }

    private unsafe bool Visit(AtkResNode* node,int depth)
    {
        if(++_steps>MaxNodes*4 || depth>MaxDepth)return Fail("traversal-limit");
        nint key=(nint)node;
        if(_active.Contains(key))return Fail("node-cycle");
        if(_otherRows.Contains(key))return Fail("cross-row");
        if(!_visited.Add(key))return true;
        if(_visited.Count>MaxNodes || !Readable(node,(nuint)sizeof(AtkResNode)))return Fail("node-unreadable");
        _active.Add(key);
        var kind=node->Type;
        bool visible=(node->NodeFlags&NodeFlags.Visible)!=0;
        // UldManager can also list a hidden subtree's text as a top-level entry.
        // Check its ancestry even when the child is visited first.
        var ancestor=node->ParentNode;
        for(int hops=0; visible && ancestor!=null && (nint)ancestor!=_owner;hops++)
        {
            if (hops>=MaxDepth || ancestor==node || !Readable(ancestor,(nuint)sizeof(AtkResNode)) ||
                _otherRows.Contains((nint)ancestor))return Fail("parent-link");
            visible=(ancestor->NodeFlags&NodeFlags.Visible)!=0;
            ancestor=ancestor->ParentNode;
        }
        _shape.Add((node->NodeId,(ushort)kind,depth,visible));
        if(visible)
        {
            if(kind==NodeType.Text || kind==NodeType.Counter)
            {
                if(!Readable(node,(nuint)(kind==NodeType.Text?sizeof(AtkTextNode):sizeof(AtkCounterNode))))return Fail("text-unreadable");
                Utf8String* text=kind==NodeType.Text?&((AtkTextNode*)node)->NodeText:&((AtkCounterNode*)node)->NodeText;
                if(!TryText(text,out var value))return Fail("text-invalid");
                if(value.Length>0)_texts.Add(new(node->NodeId,(ushort)kind,depth,value));
            }
            else if(ComponentCandidate(kind))
            {
                if(!Readable(node,(nuint)sizeof(AtkComponentNode)))return Fail("component-unreadable");
                var component=((AtkComponentNode*)node)->Component;
                if(!Readable(component,(nuint)sizeof(AtkComponentBase)) ||
                    component->OwnerNode!=(AtkComponentNode*)node)return Fail("component-owner");
                if(!Manager(&component->UldManager,depth+1))return false;
            }
            if(node->ChildCount>MaxNodes)return Fail("child-count");
            var child=node->ChildNode;
            if(child==null && node->ChildCount!=0)return Fail("children-pending");
            if(child!=null && (!Children(node,child,true,depth)||!Children(node,child,false,depth)))return false;
        }
        _active.Remove(key);
        return true;
    }

    private unsafe bool Children(AtkResNode* parent,AtkResNode* current,bool previous,int depth)
    {
        // Never follow siblings of a row root into the next renderer.
        int count=0;
        while(current!=null)
        {
            if(++count>MaxNodes || !Readable(current,(nuint)sizeof(AtkResNode)) ||
                current->ParentNode!=parent)return Fail("child-link");
            if(!Visit(current,depth+1))return false;
            current=previous?current->PrevSiblingNode:current->NextSiblingNode;
        }
        return true;
    }

    internal static unsafe bool TryText(Utf8String* text,out string value)
    {
        value="";
        if(text->BufUsed==0 && text->StringLength==0)return true;
        if(text->BufUsed<1 || text->BufUsed>1024 || text->BufUsed>text->BufSize ||
            !text->StringPtr.HasValue || !Readable((byte*)text->StringPtr,(nuint)text->BufUsed))return false;
        var bytes=text->AsSpan();
        if(((byte*)text->StringPtr)[text->BufUsed-1]!=0)return false;
        return Plain(bytes,out value);
    }

    // This API 13 Lumina build returns false from Validate even for plain valid
    // UTF-8. Check the bounded payloads directly and reject non-display macros.
    internal static bool Plain(ReadOnlySpan<byte> bytes,out string value)
    {
        value="";
        if(bytes.Length>1023 || bytes.IndexOf((byte)0)>=0)return false;
        var plain=new ReadOnlySeStringSpan(bytes);
        foreach(var part in plain)
        {
            if(part.Type==ReadOnlySePayloadType.Text)
            {
                if(!System.Text.Unicode.Utf8.IsValid(part.Body))return false;
            }
            else if(part.Type!=ReadOnlySePayloadType.Macro ||
                part.MacroCode is not (MacroCode.Color or MacroCode.EdgeColor or MacroCode.Bold or MacroCode.Italic or
                    MacroCode.ColorType or MacroCode.EdgeColorType or MacroCode.NewLine))return false;
        }
        value=plain.ExtractText().Trim();
        return value.Length<=256;
    }
}
