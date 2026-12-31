#nullable enable
using System;
using System.Linq;
using System.Text;
using DeepDungeon.Fsd.Core;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Lumina.Text.Payloads;
using Lumina.Text.ReadOnly;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

// Optional, exact local templates for the 7.3 vendors. The worksheet keys,
// not the order of the displayed choices, identify the transaction.
internal sealed record TwGripText(string Menu,string Question)
{
    internal static (string Sheet,string Choice,string Prompt)? Keys(uint item) => item switch
    {
        23165 => ("custom/008/CtsDdd1Reward_00823","TEST_START_EXCHANGE","TEST_EXCHANGE_MENU_TITLE"),
        23166 => ("custom/008/CtsDdd2Reward_00826","START_EXCHANGE","TEST_EXCHANGE_MENU_TITLE"),
        38943 => ("custom/008/CtsDdd3Reward_00819","A1_000_023","Q2_000_053"),
        _ => null
    };

    // ExtractText() alone drops the Sheet(Item, id, 0) placeholder.
    internal static string? Render(ReadOnlySpan<byte> bytes,GripVendor vendor)
    {
        if(string.IsNullOrWhiteSpace(vendor.Name) || vendor.Name.Length>80 || bytes.Length>2048)return null;
        var text=new StringBuilder();
        int replacements=0;
        foreach(var part in new ReadOnlySeStringSpan(bytes))
        {
            if(part.Type==ReadOnlySePayloadType.Text)
            {
                if(!System.Text.Unicode.Utf8.IsValid(part.Body))return null;
                text.Append(Encoding.UTF8.GetString(part.Body));
            }
            else if(part.Type!=ReadOnlySePayloadType.Macro)return null;
            else if(part.MacroCode==MacroCode.Sheet)
            {
                if(++replacements>1 || part.ExpressionCount!=3 ||
                    !part.TryGetExpression(out var sheet,out var id,out var column) ||
                    !sheet.TryGetString(out var name) || !name.Data.SequenceEqual("Item"u8) ||
                    !id.TryGetUInt(out var actual) || actual!=vendor.ItemId ||
                    !column.TryGetUInt(out var index) || index!=0)return null;
                text.Append(vendor.Name);
            }
            else if(part.MacroCode is not (MacroCode.Color or MacroCode.EdgeColor or MacroCode.ColorType or
                MacroCode.EdgeColorType or MacroCode.Bold or MacroCode.Italic or MacroCode.NewLine))return null;
        }
        if(replacements!=1)return null;
        string value=GripVendor.Normalize(text.ToString());
        return value.Length>0 && value.Length<=500 ? value : null;
    }

    internal static TwGripText? Validate(GripVendor vendor,string? menu,string? prompt)
    {
        if(Keys(vendor.ItemId)==null || vendor.AetherpoolCost!=10 || string.IsNullOrEmpty(menu) ||
            string.IsNullOrEmpty(prompt))return null;
        string name=GripVendor.Normalize(vendor.Name);
        if(name.Length==0 || !menu.Contains(name,StringComparison.Ordinal) ||
            !prompt.Contains(name,StringComparison.Ordinal) || menu==name || !prompt.Contains('?') ||
            !prompt.Contains("聚魔装备",StringComparison.Ordinal) || !prompt.Contains("武器",StringComparison.Ordinal) ||
            !prompt.Contains("盾",StringComparison.Ordinal) || !prompt.Contains("防具",StringComparison.Ordinal) ||
            !prompt.Contains("强化",StringComparison.Ordinal) ||
            !(prompt.Contains("减少",StringComparison.Ordinal)||prompt.Contains("降低",StringComparison.Ordinal)||
              prompt.Contains("扣除",StringComparison.Ordinal)) ||
            !prompt.Contains("10",StringComparison.Ordinal) || prompt.Count(char.IsDigit)!=2)return null;
        return new(menu,prompt);
    }

    internal int Find(string[] labels)
    {
        int index=-1;
        for(int i=0;i<labels.Length;i++)
        {
            if(GripVendor.Normalize(labels[i])!=Menu)continue;
            if(index>=0)return -1;
            index=i;
        }
        return index;
    }

    internal static TwGripText? Load(GripVendor vendor)
    {
        if(Keys(vendor.ItemId) is not { } keys)return null;
        var rows=Service.DataManager.Excel.GetSheet<RawRow>(null,keys.Sheet);
        string prefix="TEXT_"+keys.Sheet[(keys.Sheet.LastIndexOf('/')+1)..].ToUpperInvariant()+"_";
        string? menu=null,prompt=null;
        bool menuSeen=false,promptSeen=false;
        foreach(var row in rows)
        {
            var key=row.ReadStringColumn(0).ExtractText();
            if(key==prefix+keys.Choice)
            {
                if(menuSeen)return null;
                menuSeen=true;
                menu=Render(row.ReadStringColumn(1).Data.Span,vendor);
            }
            else if(key==prefix+keys.Prompt)
            {
                if(promptSeen)return null;
                promptSeen=true;
                prompt=Render(row.ReadStringColumn(1).Data.Span,vendor);
            }
        }
        return Validate(vendor,menu,prompt);
    }
}

internal sealed partial class GripExchangeController
{
    private TwGripText? _twText;
    private (uint Area,int Floor,int Weapon,int Armor,int Reserve,bool Emergency)? _twBudget;

    partial void ResolveClientGrip()
    {
        _twText=null;
        try
        {
            var name=Service.DataManager.GetExcelSheet<Item>().GetRowOrDefault(_vendor.ItemId)?.Name.ExtractText().Trim();
            if(!string.IsNullOrEmpty(name))
            {
                _vendor=_vendor with {Name=name};
                _twText=TwGripText.Load(_vendor);
            }
            TwTrace.Emit("tw-grip",new {stage="templates",_vendor.ItemId,hasName=!string.IsNullOrEmpty(name),
                localized=_twText!=null,english=EnglishDialogue},"grip-text",_vendor.ItemId.ToString(),true);
        }
        catch(Exception ex)
        {
            TwTrace.Emit("tw-grip",new {stage="template-unavailable",_vendor.ItemId,error=ex.GetType().Name},
                "grip-text","unavailable",true);
        }
    }

    partial void ResolveMenuIndex(string[] labels,ref int index)
    {
        if (!EnglishDialogue) index=TwGripForms.Recipe(_vendor,labels,_twText,index);
        else if (_twText!=null) index=_twText.Find(labels);
        TwTrace.Emit("tw-grip",new {stage="menu",_vendor.ItemId,choices=labels.Length,index,
            localized=_twText!=null,expected=_vendor.MenuIndex},"grip-menu",$"{_vendor.ItemId}/{index}");
    }

    partial void VerifyClientPrompt(string prompt,ref bool valid)
    {
        // Retain the original strict parser for the alternate area-qualified
        // text used by the same vendor on some clients.
        bool observed=!EnglishDialogue && TwGripForms.Verified(_vendor,prompt);
        if(_twText!=null)valid |= GripVendor.Normalize(prompt)==_twText.Question;
        valid |= observed;
        TwTrace.Emit("tw-grip",new {stage="confirm",_vendor.ItemId,localized=_twText!=null,
            cost=Cost,valid,observed},"grip-verify",$"{_vendor.ItemId}/{valid}");
    }

    partial void ObserveGripBudget(RunContext context,GripLevels levels)
    {
        bool emergency=context.FarmingPlan?.EmergencyTakeover==true;
        int reserve=context.Configuration.GripReserve;
        var key=(context.Duty.DungeonId,(int)context.Duty.Floor,levels.Weapon,levels.Armor,reserve,emergency);
        if(_twBudget==key)return;
        _twBudget=key;
        TwTrace.Emit("tw-grip",new {stage="sample",area=context.Duty.DungeonId,floor=context.Duty.Floor,
            levels.Weapon,levels.Armor,valid=levels.Valid,reserve,emergency,
            policy=emergency?"takeover-stop":"normal",affordable=levels.Available(reserve)},
            "grip-sample",key.ToString(),true);
    }
}
