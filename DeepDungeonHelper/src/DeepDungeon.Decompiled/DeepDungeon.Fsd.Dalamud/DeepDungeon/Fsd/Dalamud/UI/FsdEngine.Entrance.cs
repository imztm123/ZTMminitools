#nullable enable
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Runtime;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private string? EntranceActivity => _ddHost is { FsdActive:true, Context.Duty.IsInDuty:false } host
        ? host.Context.Entrance.Mini : null;
    private static string EntranceSection => L10n.Text("探索设置","Run settings");
    private static string EntranceOption => L10n.Text("自动前往深宫（入口）","Automatically travel to the deep dungeon entrance");
    private static string EntranceHint => L10n.Traditional
        ? "跨地圖時，先傳送到附近的乙太之光，再前往入口 NPC：距離不超過 75 公尺時步行，超過 75 公尺時飛行；同時支援 Navex 與 vnavmesh。傳送可能消耗金幣。"
        : L10n.Text("跨地图时先传送至附近的水晶，再前往入口 NPC：距离不超过75米时步行，超过75米时飞行；同时支持 Navex 与 vnavmesh。传送可能产生费用。",
            "From another area, teleport to the nearby aetheryte first. Walk when 75 m or less remain; fly when more than 75 m remain, using Navex or vnavmesh. Teleport fees may apply.");
    private string EntranceQuickHint => L10n.Traditional
        ? "跨地圖時仍先傳送到附近的乙太之光。抵達目標地圖後先用野外智能潛水 TP 前往入口；剩餘距離超過 75 公尺時改用飛行導航，否則步行導航。同時支援 Navex 與 vnavmesh。"
        : L10n.Text("跨地图时仍先传送至附近的水晶。进入目标地图后先用野外智能潜水TP前往入口；剩余距离大于75米时改用飞行导航，否则步行导航。同时支持 Navex 与 vnavmesh。",
            "From another area, teleport to the nearby aetheryte first. In the target map, use Smart Dive TP to reach the entrance first; if more than 75 m remain, fly with Navex or vnavmesh, otherwise walk. Teleport fees may apply.");
    private string EntranceHintText => EntranceTravel.UseSmartDiveTp(_configuration) ? EntranceQuickHint : EntranceHint;

    private void DrawEntranceOptions()
    {
        Section(EntranceSection);
        bool enabled=_configuration.AutoTravelToEntrance;
        if(ImGui.Checkbox(EntranceOption+"###ddhEntranceTravel",ref enabled))
        {
            _configuration.AutoTravelToEntrance=enabled;
            _configuration.Save();
        }
        if(enabled)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(L10n.Text("出行方式","Travel mode"));
            var normal=L10n.Text("常规移动","Normal travel");
            bool supported=EntranceTravel.SmartDiveTpSupported;
            var fast=supported
                ? L10n.Text("快速传送","Quick travel")
                : L10n.Text("快速传送（不可用）","Quick travel (unavailable)");
            bool wide=ImGui.GetContentRegionAvail().X>TextW(normal)+TextW(fast)+Em*9;
            if(wide)ImGui.SameLine();
            var mode=EntranceTravel.RequestsSmartDiveTp(_configuration)
                ? DeepDungeonTravelMode.SmartDiveTp
                : _configuration.EntranceTravelMode;
            if(ImGui.RadioButton(normal+"###entranceNormal",mode==DeepDungeonTravelMode.Normal)
                && mode!=DeepDungeonTravelMode.Normal)
            {
                _configuration.EntranceTravelMode=mode=DeepDungeonTravelMode.Normal;
                _configuration.SmartDiveTpEnabled=false;
                _configuration.Save();
            }
            if(wide)ImGui.SameLine();
            if(!supported)ImGui.BeginDisabled();
            if(ImGui.RadioButton(fast+"###entranceFast",mode==DeepDungeonTravelMode.SmartDiveTp)
                && mode!=DeepDungeonTravelMode.SmartDiveTp)
            {
                _configuration.EntranceTravelMode=mode=DeepDungeonTravelMode.SmartDiveTp;
                _configuration.SmartDiveTpEnabled=true;
                _configuration.Save();
            }
            if(!supported)
            {
                ImGui.EndDisabled();
                WrapColor(MutedText, L10n.Text("台服目前僅支援常規移動：水晶傳送＋Navex/vnavmesh 導航。",
                    "On TW only normal travel is available: aetheryte travel plus Navex/vnavmesh navigation."));
            }
            if(EntranceTravel.SelectionError(_configuration,false) is { } issue)
                WrapColor(WarningText,issue);
            else if(EntranceTravel.QuickTravelFallbackMessage(_configuration) is { } fallback)
                WrapColor(WarningText,fallback);
            else
                WrapColor(MutedText,EntranceHintText);
        }
        WrapColor(MutedText,L10n.Text("固定队请每人启动探索。队长会等待全员在同一分区的入口集合。关闭自动前往后请自行到场。",
            "Start DDH on each party member. The leader waits for everyone at the same entrance and instance. Travel there manually if disabled."));
        if(enabled && !EntranceTravel.UseSmartDiveTp(_configuration))
            WrapColor(MutedText,L10n.Text("超过 75 米时尝试上坐骑飞行，无法飞行时步行。丧灵钟附近优先找伯内尔前往八剑士前庭。副本内接手不触发。",
                "Beyond 75 m, DDH tries to mount and fly, then walks if necessary. Near Revenant's Toll, it uses Burnel's transfer. In-duty takeovers skip travel."));
    }

    private string? TravelTooltip()
    {
        if(!ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) || !_configuration.AutoTravelToEntrance ||
            Service.LocalPlayer is not { } player || !EntranceRoute.TryGet(_configuration.Farming.DungeonId,out var route))
            return null;
        if(EntranceTravel.SelectionError(_configuration,false) is { } issue)return issue;
        if(EntranceTravel.QuickTravelFallbackMessage(_configuration) is { } fallback)return fallback;
        bool quick=EntranceTravel.UseSmartDiveTp(_configuration);
        if(Service.ClientState.TerritoryType!=route.Zone)
            return quick
                ? (L10n.English?$"Teleport to {route.CrystalName}, then use Smart Dive TP toward the entrance; navigate on foot within 75 m or fly beyond 75 m. Fees may apply.":
                    L10n.Chinese($"将传送至「{route.CrystalName}」，抵达后先用野外智能潜水TP前往入口；剩余距离超过75米时飞行导航，否则步行。可能产生传送费用。"))
                : (L10n.English?$"Teleport to {route.CrystalName}, then walk within 75 m or fly beyond 75 m to the NPC. Fees may apply.":
                    L10n.Chinese($"将传送至「{route.CrystalName}」，再按距离选择步行或飞行前往入口 NPC，可能产生传送费用。"));
        if(EntranceRoute.Near(player.Position,route.Origin))return null;
        return quick
            ? L10n.Text("将先用野外智能潜水TP前往入口 NPC；剩余距离超过75米时飞行导航，否则步行。",
                "Use Smart Dive TP toward the entrance NPC first; fly if more than 75 m remain, otherwise walk.")
            : L10n.Text("将在当前地图按距离选择步行或飞行前往入口 NPC，无需水晶传送。","Walk within 75 m or fly beyond 75 m to the entrance NPC. No aetheryte teleport needed.");
    }
}
