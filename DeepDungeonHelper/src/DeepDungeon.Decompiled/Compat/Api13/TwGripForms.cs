#nullable enable
using System;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

// API 13 crafting dialogs. The exchange shop consumes grips for weapons and
// is a different UI. Shop rows and "只顯示最新加入的道具" never authorize crafting.
internal static class TwGripForms
{
    private static string Canon(string value) => GripVendor.Normalize(value)
        .Replace('･','·').Replace('∙','·').Replace('⋅','·');

    private static string? Item(GripVendor vendor)
    {
        string? name=(vendor.NpcId,vendor.ItemId) switch
        {
            (1017338,23165)=>"聚魔柄",
            (1025848,23166)=>"天之聚魔柄",
            (1044503,38943)=>"正統聚魔柄",
            _=>null
        };
        return name!=null && vendor.AetherpoolCost==10 && !string.IsNullOrWhiteSpace(vendor.Name) &&
            Canon(vendor.Name)==Canon(name) ? name : null;
    }

    internal static int Recipe(GripVendor vendor,string[] labels,TwGripText? sheet,int original)
    {
        if (Item(vendor) is not { } item) return sheet?.Find(labels)??original;
        string wanted=Canon("製作"+item);
        string? local=sheet==null?null:Canon(sheet.Menu);
        int result=-1;
        for (int i=0;i<labels.Length;i++)
        {
            string label=Canon(labels[i]);
            if (label!=wanted && label!=local) continue;
            if (result!=-1) return -1;
            result=i;
        }
        return result;
    }

    private const string Warning="※「聚魔裝備（武器·盾）」和「聚魔裝備（防具）」的強化值都會減少10。";
    private static string Intro(string item) => $"確定要製作「{item}」嗎？";

    internal static bool Verified(GripVendor vendor,string prompt) =>
        Item(vendor) is { } item && prompt.Contains("10",StringComparison.Ordinal) && Canon(prompt)==Canon(Intro(item)+Warning);
    internal static bool HeaderOnly(GripVendor vendor,string text) =>
        Item(vendor) is { } item && Canon(text)==Canon(Intro(item));
    internal static bool CostLine(string line) => line.Contains("10",StringComparison.Ordinal) && Canon(line)==Canon(Warning);

    internal static bool Join(GripVendor vendor,string header,string? warning,int count,out string body)
    {
        body="";
        if (count!=1 || warning==null || !HeaderOnly(vendor,header) || !CostLine(warning)) return false;
        body=header+warning;
        return Verified(vendor,body);
    }
}
