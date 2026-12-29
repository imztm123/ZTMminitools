#nullable enable
using System;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Runtime;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private bool _checkRanged, _undergroundOnly=true;
    private int _nearMinimum=1;
    private int _threatMode=(int)ThreatKind.Unavoidable;
    private static readonly string[] ThreatZh=["本层已发现远程怪","25 米内有远程怪","即将主动攻击远程怪",
        "远程怪已与我交战","即将攻击或已与我交战（推荐）"];
    private static readonly string[] ThreatEn=["Loaded ranged enemy","Ranged enemy within 25y","About to pull a ranged enemy",
        "Ranged enemy engaged with me","About to pull or engaged (recommended)"];

    internal static string RangedFilterSummary(ThreatFilter filter) =>
        L10n.Text("远程威胁 · ","Ranged threat · ")+L10n.Labels(ThreatZh,ThreatEn)[(int)filter.Kind]+
        (filter.MinimumNearby >= 2 ? L10n.Text($" · 至少 {filter.MinimumNearby} 只",$" · min {filter.MinimumNearby}") : "")+
        (filter.UndergroundOnly ? L10n.Text(" · 仅地下偏移"," · Below ground only") : "");

    private ThreatFilter? DrawRangedFilter(ItemTrigger trigger)
    {
        ImGui.Checkbox(L10n.Text("附加实时远程威胁条件","Require a live ranged threat"),ref _checkRanged);
        ImGui.SameLine();
        DrawHelpMarker(L10n.Text("只检测普通层已加载的存活敌人，按四宫偏移实测名单识别。需同时满足上方的使用条件。未加载的房间可能暂时看不到怪。",
            "Checks living enemies loaded on normal floors against the offset threat list. The item trigger above must also match. Distant rooms may not be loaded yet."));
        if (!_checkRanged) return null;
        var labels=L10n.Labels(ThreatZh,ThreatEn);
        ImGui.SetNextItemWidth(-1);
        ImGui.Combo("##threatMode",ref _threatMode,labels,labels.Length);
        var kind=(ThreatKind)_threatMode;
        ImGui.TextWrapped(kind switch
        {
            ThreatKind.Observed => L10n.Text("已加载范围内有符合名单的怪就满足，包括其他房间尚未交战的怪。",
                "Any loaded ranged enemy counts, even an idle one in a different room."),
            ThreatKind.Nearby => L10n.Text("按水平距离计算，不要求交战。隔墙的怪也可能计入。",
                "Uses horizontal distance. Enemies behind walls also count."),
            ThreatKind.BeforePull => L10n.Text("DDH 已选定能攻击到的远程怪，准备开怪时才触发。已经进战时不触发。",
                "Only before DDH pulls an in-range ranged target. Does not trigger after combat begins."),
            ThreatKind.Engaged => L10n.Text("远程怪已进战，且在你的仇恨列表中或以你为目标。只攻击队友的怪不计入。",
                "Requires a fighting ranged enemy targeting you or on your enmity list. A teammate's target alone does not count."),
            _ => L10n.Text("远程怪路过时不消耗。DDH 即将开怪，或该怪已与你交战时才触发。",
                "Ignore passing enemies. Trigger when DDH is about to pull one or it is already fighting you.")
        });
        ImGui.Checkbox(L10n.Text("仅在地下偏移生效时判断","Only while below ground"),ref _undergroundOnly);
        if (kind == ThreatKind.Nearby)
        {
            ImGui.SetNextItemWidth(Em*9);
            if (ImGui.InputInt(L10n.Text("至少几只（1–10）","Minimum nearby (1–10)"), ref _nearMinimum,1,1))
                _nearMinimum=Math.Clamp(_nearMinimum,1,10);
        }
        var filter=new ThreatFilter(kind,_undergroundOnly) { MinimumNearby=kind == ThreatKind.Nearby && _nearMinimum > 1 ? _nearMinimum : 0 };
        if (!filter.Valid(trigger))
            ImGui.TextWrapped(L10n.Text("此组合无法同时满足，请更换使用条件或远程威胁条件。",
                "These conditions are incompatible. Change the trigger or the threat filter."));
        if (_ruleSlot==10)
            ImGui.TextWrapped(L10n.Text("建议搭配「禁止使用道具」。仍遵守保留量，传送门开启后不再解除。其他不带此条件的规则仍会单独判断。",
                "Pair with Item Penalty. Reserves apply and Serenity stops after the passage opens. Other rules are evaluated separately."));
        return filter;
    }
}
