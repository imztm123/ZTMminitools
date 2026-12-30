#nullable enable
using System;
using System.Collections.Generic;
using DeepDungeon.Fsd.Core;
using Lumina.Excel;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

// Only for cancelling a known vendor's top-level menu. Never grants
// permission to select a recipe or confirm an exchange.
internal sealed record GripMenuIdentity(string Shop, string Equipment, string Explain, string Cancel)
{
    private static readonly GripMenuIdentity Chinese =
        new("道具交换","将聚魔装备带出迷宫","听取说明","取消");

    internal static GripMenuIdentity? Load(uint item)
    {
        var (sheet,shop,equipment,explain,cancel)=item switch
        {
            23165u => ("custom/008/CtsDdd1Reward_00823",5u,6u,8u,9u),
            23166u => ("custom/008/CtsDdd2Reward_00826",4u,5u,7u,8u),
            38943u => ("custom/008/CtsDdd3Reward_00819",3u,5u,7u,8u),
            47098u => ("custom/009/CtsDdd4Reward_00944",3u,5u,7u,8u),
            _ => ("",0u,0u,0u,0u)
        };
        if (sheet.Length==0) return null;
        try
        {
            var rows=Service.DataManager.Excel.GetSheet<RawRow>(null,sheet);
            string Text(uint id,string suffix)
            {
                var row=rows.GetRow(id);
                return row.ReadStringColumn(0).ExtractText().EndsWith(suffix,StringComparison.Ordinal)
                    ? GripVendor.Normalize(row.ReadStringColumn(1).ExtractText()) : "";
            }
            bool firstPair=item is 23165 or 23166;
            return new(Text(shop,firstPair?"START_SHOP":"A1_000_021"),
                Text(equipment,firstPair?"START_SHOP2":"A1_000_022"),
                Text(explain,firstPair?"START_EXPLAIN":"A1_000_024"),
                Text(cancel,firstPair?"START_EXIT":"A1_000_025"));
        }
        catch (Exception ex)
        {
            Service.Log?.Warning($"[Grip] Menu vocabulary unavailable for {item}: {ex.GetType().Name}");
            return null;
        }
    }

    internal bool Matches(IReadOnlyList<string> labels)
    {
        bool Unique(string expected)
        {
            if (expected.Length==0) return false;
            int hits=0;
            foreach (var value in labels)
                if (GripVendor.Normalize(value)==expected) hits++;
            return hits==1;
        }
        return labels.Count>=3 && Shop!=Equipment && Equipment!=Cancel && Shop!=Cancel &&
            Unique(Shop) && Unique(Equipment) && (Unique(Explain) || Unique(Cancel));
    }

    internal static bool MayClose(bool sameVendor, int recipe, IReadOnlyList<string> labels, GripMenuIdentity? localized) =>
        sameVendor && (recipe>=0 && recipe<labels.Count || localized?.Matches(labels)==true || Chinese.Matches(labels));
}
