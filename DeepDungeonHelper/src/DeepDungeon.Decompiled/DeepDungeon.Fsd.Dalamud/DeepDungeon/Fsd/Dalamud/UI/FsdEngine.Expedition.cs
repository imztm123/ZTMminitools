#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Enums;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Runtime;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;
internal partial class FsdEngine
{
    private void ObserveTrap(IChatMessage message)
    {
        if (_ddHost?.FsdActive != true || _ddHost.Context is not { Duty.IsInDuty: true } context) return;
        _ddHost.ActiveFarming?.ObserveDutyTimeout(message);
        if (context.Metrics is not { } stats || !string.IsNullOrEmpty(message.Sender?.TextValue)) return;
        stats.Trap(message.Message?.TextValue ?? "", Environment.TickCount64);
    }

    private static string JobLabel(uint job) => job switch
    {
        19=>"PLD",20=>"MNK",21=>"WAR",22=>"DRG",23=>"BRD",24=>"WHM",25=>"BLM",27=>"SMN",28=>"SCH",
        30=>"NIN",31=>"MCH",32=>"DRK",33=>"AST",34=>"SAM",35=>"RDM",36=>"BLU",37=>"GNB",38=>"DNC",
        39=>"RPR",40=>"SGE",41=>"VPR",42=>"PCT",0=>"—",_=>"#"+job
    };
    private static string Elapsed(TimeSpan? span) => span is { } t ? $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}" : "—";
    private IEnumerable<ClimbAttempt> PastAttempts(uint dungeon, int mode) =>
        _history.Rows.Where(r=>r.Dungeon == dungeon && r.Climb?.Mode == mode).SelectMany(r=>r.Climb!.Attempts);
    private static string Fastest(IEnumerable<ClimbAttempt> attempts)
    {
        var ticks = attempts.Where(a=>a.Summit && a.Ticks>0).Select(a=>a.Ticks).DefaultIfEmpty().Min();
        return ticks>0 ? Elapsed(TimeSpan.FromTicks(ticks)) : "—";
    }

    private static string EtaCaption(ClimbRecord c, HarvestRecord record)
    {
        return (c.Mode is 4 or 6 or 8 && c.Target == (record.Dungeon == 1 ? 200 : 100)
            ? L10n.Text("预计登顶还需 ","Time to summit ")
            : L10n.Text("预计剩余 ","Remaining ")) + Elapsed(c.Estimate(record.Ticks));
    }

    private void DrawClimbStats(FarmingMode mode)
    {
        var settings = _configuration;
        var farm = settings.Farming;
        int key = StrategyBook.ModeKey(mode, farm.PartyFor(mode).Enabled, farm.IsRush(mode));
        var active = _ddHost?.FsdActive == true;
        HarvestRecord? record = active ? _ddHost?.HarvestSnapshot("探索中") :
            _history.Rows.FirstOrDefault(r=>r.Dungeon == farm.DungeonId && r.Climb?.Mode == key);
        if (record?.Climb is { } c)
        {
            Section(active ? L10n.Text("本次探索战绩","Current run") : L10n.Text("最近探索战绩","Last run"));
            WrapColor(Gold, $"{record.Area}   {c.Floor} / {c.Target}    ·    {record.Clock}    ·    {JobLabel(c.Attempts.LastOrDefault()?.Job ?? 0)}");
            if (settings.ShowRunSummary)
            {
            InlineIfFits(Em*6);
            if (ImGui.SmallButton(L10n.Text("查看结算","Summary"))) OpenHarvest(record);
            }
            ImGui.TextWrapped(L10n.English ? $"Kills {c.Kills}    Coffers {c.Chests}    Items {c.Items}    Potions {c.Potions}    Traps {c.Traps}    Raises {c.Raises}" :
                L10n.Chinese($"击杀 {c.Kills}　开箱 {c.Chests}　魔陶器 {c.Items}　恢复药 {c.Potions}　陷阱 {c.Traps}　重生 {c.Raises}"));
            if (active) ImGui.TextWrapped(L10n.Text("平均每层 ","Per floor ")+Elapsed(c.Average(record.Ticks))+"     "+EtaCaption(c,record));
        }
        if (!ImGui.CollapsingHeader(L10n.Text("职业战绩与层段死亡率","Job and floor statistics"))) return;
        var groups = PastAttempts(farm.DungeonId,key).GroupBy(a=>a.Job).OrderBy(g=>g.Key).ToList();
        ImGui.TextWrapped(L10n.Text("当前迷宫与模式。通关率按尝试次数，死亡率按到过该层段且发生死亡的尝试占比。仅统计有记录的场次。","Current dungeon and mode. Death rate counts attempts with a KO among attempts visiting each segment. Recorded runs only."));
        if (groups.Count==0) ImGui.TextDisabled(L10n.Text("完成探索后在此显示。","Finish a run to see records."));
        foreach (var group in groups)
        {
            ImGui.Separator();
            ImGui.TextColored(Gold,$"{JobLabel(group.Key)}    {L10n.Text("最佳楼层","Best floor")} {group.Max(a=>a.Best)}    {L10n.Text("通关率","Clear")} {group.Count(a=>a.Cleared)*100.0/group.Count():0.#}%  ({group.Count(a=>a.Cleared)}/{group.Count()})");
            ImGui.TextUnformatted(L10n.Text("最快登顶  ","Fastest summit  ")+Fastest(group));
            ImGui.TextWrapped(string.Join("     ",group.SelectMany(a=>a.Segments).Distinct().OrderBy(i=>i).Select(i=>
                $"{i*10+1}–{i*10+10}  {100.0*group.Count(a=>a.FatalSegments.Contains(i))/group.Count(a=>a.Segments.Contains(i)):0.#}%")));
        }
    }

    private static string? KnownPartyStatus(IPlayerCharacter? pc)
    {
        if (pc == null) return null;
        // An absent game object by itself is not evidence of disconnection.
        var label = pc.OnlineStatus.ValueNullable?.Name.ToString();
        return label switch
        {
            "Viewing Cutscene" or "过场动画中" or "正在观看过场动画" => L10n.Text("过场动画","Cutscene"),
            "Offline" or "离线" => L10n.Text("离线","Offline"),
            "Disconnecting" or "连接中断" => L10n.Text("连接中断","Disconnecting"),
            "Between Areas" or "切换区域中" => L10n.Text("加载中","Loading"),
            _ => null
        };
    }

    private void DrawPartyMonitor()
    {
        if (!_configuration.PartyMonitor || _ddHost?.FsdActive != true ||
            _ddHost.Context is not { FarmingPlan.FixedParty.Enabled: true } ctx) return;
        using var colors = new GuideTheme.ColorScope();
        using var theme = new GuideTheme.Scope();
        var party = Service.PartyList;
        int count = party.Length;
        ImGui.SetNextWindowSize(new Vector2(Math.Min(Em*31,ImGui.GetMainViewport().WorkSize.X-2*Em),0),ImGuiCond.Always);
        bool open = true;
        try
        {
            if (!ImGui.Begin(L10n.Text("固定队状态###DDHParty","Party status###DDHParty"), ref open,
                ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoResize)) return;
            bool ready = ctx.Duty.IsInDuty && !ctx.Duty.IsTransitioning && !ctx.Duty.StateReadFailed;
            var lamp = ready && ctx.Duty.PassageOpen ? ctx.Metrics?.Passage : null;
            int gathered = 0, unknown = 0;
            ImGui.TextColored(Gold,$"{L10n.Text("队伍","Party")}  {count}/4     ·     "+(!ready ? L10n.Text("传送点未知","Passage unknown") :
                ctx.Duty.PassageOpen ? L10n.Text("传送点已开启","Passage open") : L10n.Text("传送点未开启","Passage closed")));
            if (ImGui.BeginTable("##partyRoster",4,ImGuiTableFlags.RowBg|ImGuiTableFlags.BordersInnerH))
            {
                try
                {
                    ImGui.TableSetupColumn(L10n.Text("职责","Role"));
                    ImGui.TableSetupColumn(L10n.Text("职业","Job"));
                    ImGui.TableSetupColumn("HP");
                    ImGui.TableSetupColumn(L10n.Text("当前动作","Action"),ImGuiTableColumnFlags.WidthStretch,2.5f);
                    ImGui.TableHeadersRow();
                    for(int i=0;i<count;i++)
                    {
                        var member=party[i];
                        var pc=member == null || member.EntityId==0 ? null : Service.GameObjects.SearchByEntityId(member.EntityId) as IPlayerCharacter;
                        bool self = member != null && member.EntityId==Service.LocalPlayer?.EntityId;
                        bool fighting = pc != null && (pc.StatusFlags & StatusFlags.InCombat)!=0;
                        string? status = KnownPartyStatus(pc);
                    bool near = status == null && pc != null && !pc.IsDead && !fighting && lamp is { } pos &&
                            Vector2.DistanceSquared(new(pc.Position.X,pc.Position.Z),new(pos.X,pos.Z))<=2.25f;
                        if (near) gathered++;
                        if (pc==null) unknown++;
                        string action = self && (Service.Condition[ConditionFlag.BetweenAreas] || Service.Condition[ConditionFlag.BetweenAreas51]) ? L10n.Text("加载中","Loading") :
                            self && (Service.Condition[ConditionFlag.WatchingCutscene78] || Service.Condition[ConditionFlag.OccupiedInCutSceneEvent]) ? L10n.Text("过场动画","Cutscene") :
                            status != null ? status : pc==null ? L10n.Text("未知","Unknown") : pc.IsDead ? L10n.Text("倒地","KO") :
                            self && CurrentActivitySnapshot is { Kind: FsdActivityKind.Replanning, WaitSeconds: >= 30 } ? L10n.Text("疑似卡住 · 重规划","Stalled? Replanning") :
                        fighting ? L10n.Text("战斗中","In combat") : near ? L10n.Text("已集合","Gathered") :
                            pc.IsCasting ? L10n.Text("读条中","Casting") : self ? FsdActivityPresenter.Label(CurrentActivitySnapshot) : L10n.Text("未知","Unknown");
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(((uint)party.PartyLeaderIndex >= (uint)count ? L10n.Text("未知","Unknown") : i == (int)party.PartyLeaderIndex ? L10n.Text("队长","Lead") : L10n.Text("队员","Member")) + (self ? " *" : $" {i+1}"));
                        ImGui.TableNextColumn(); ImGui.TextUnformatted(JobLabel(pc?.ClassJob.RowId ?? member?.ClassJob.RowId ?? 0));
                        ImGui.TableNextColumn();
                    if (pc is { MaxHp: >0 })
                    {
                        float hp=Math.Clamp((float)pc.CurrentHp/pc.MaxHp,0,1);
                        ImGui.PushStyleColor(ImGuiCol.PlotHistogram,hp<=.35f ? Rgb(Light?0xe19884:0x883f50) : Rgb(Light?0x9fbc87:0x285a4b));
                        try { ImGui.ProgressBar(hp,new Vector2(-1,Em*1.18f),$"{hp*100:0}%"); }
                        finally { ImGui.PopStyleColor(); }
                    }
                    else ImGui.TextDisabled("—");
                        ImGui.TableNextColumn(); ImGui.TextWrapped(action);
                    }
                } finally { ImGui.EndTable(); }
            }
            ImGui.TextUnformatted(L10n.Text("已集合  ","Gathered  ")+(lamp == null || count==0 ? "—" : $"{gathered}/{count}")+
                (unknown>0 ? L10n.Text($"    未知 {unknown}",$"    Unknown {unknown}") : ""));
        }
        finally
        {
            ImGui.End();
            if (!open) { _configuration.PartyMonitor=false; _configuration.Save(); }
        }
    }
}
