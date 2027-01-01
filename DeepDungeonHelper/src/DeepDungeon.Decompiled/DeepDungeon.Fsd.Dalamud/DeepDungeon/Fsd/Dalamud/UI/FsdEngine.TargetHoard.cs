#nullable enable
using System;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Runtime;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private static readonly string[] HuntZh=["固定层段","定向挖宝"], HuntEn=["Fixed set","Target hoard"];
    private static readonly string[] EndZh=["指定轮数","无限循环","按实收数量"], EndEn=["Full routes","Unlimited","Sacks received"];
    private string[] _sackLabels=[];
    private (uint Area, UiLanguage Language) _sackLabelKey;

    private bool DrawHoardMethod(FarmingSettings farming)
    {
        int style=farming.DirectedHoard?1:0;
        DrawField(L10n.Text("挖宝方式","Hoard method"),GuideIcons.Hoard);
        if (ImGui.Combo("##ddhHoardMethod",ref style,L10n.Labels(HuntZh,HuntEn),2))
        {
            farming.DirectedHoard=style==1;
            _configuration.Save();
            ClearStalePauseFeedback();
        }
        if (!farming.DirectedHoard) return false;
        if (_ddHost is { FsdActive:true,ActiveFarming:{ Directed:true } }) return true;
        bool follow=farming.TeamEnabled && farming.TreasureRole==FixedPartyRole.Member;
        if (follow)
        {
            WrapColor(MutedText,L10n.Text("自动跟随队长的宝藏种类与停止条件。保留一个空槽，按全员共同入口出发。",
                "Follow the leader’s target and stop condition. Keep a free slot for a shared starting floor."));
            return true;
        }
        var bands=HoardBand.For(farming.DungeonId);
        if (bands.Count==0) return true;
        if (_sackLabelKey!=(farming.DungeonId,DdhLanguage.Current))
        {
            _sackLabelKey=(farming.DungeonId,DdhLanguage.Current);
            _sackLabels=new string[bands.Count];
            for (int i=0;i<bands.Count;i++)
            {
                var option=bands[i];
                _sackLabels[i]=L10n.Text($"{option.Zh} · {option.First}–{option.Last} 层",
                    $"{option.En} · F{option.First}–{option.Last}");
            }
        }
        int index=-1;
        var selected=farming.SelectedSack();
        for (int i=0;i<bands.Count;i++) if (selected==bands[i]) index=i;
        ImGui.TextColored(Gold,L10n.Text("目标宝藏","Target sack"));
        float e=Em,gap=ImGui.GetStyle().ItemSpacing.X,w=ImGui.GetContentRegionAvail().X;
        float need=e*8;
        foreach(var b in bands)need=Math.Max(need,TextW(L10n.Text(b.Zh,b.En))+e*3.55f);
        int cols=w>=need*bands.Count+(bands.Count-1)*gap ? bands.Count : w>=2*need+gap?2:1;
        float cw=MathF.Floor((w-(cols-1)*gap)/cols);
        for(int i=0;i<bands.Count;i++)
        {
            if(i%cols!=0)ImGui.SameLine();
            var option=bands[i];
            var p=ImGui.GetCursorScreenPos();
            var size=new System.Numerics.Vector2(cw,e*3.25f);
            bool click=ImGui.InvisibleButton("##targetSack"+i,size);
            if(click && i!=index)
            {
                index=i;
                selected=option;
                (farming.TargetSacks??=new())[farming.DungeonId]=option.Item;
                _configuration.Save();
            }
            PanelSurface(p,p+size,i==index,ImGui.IsItemHovered());
            var at=p+new System.Numerics.Vector2(.3f,.57f)*e;
            if(GuideArt.Sack(option.Item) is not { } glyph || !GuideArt.Draw(glyph,at,2.1f*e))
                PaintIcon(GuideIcons.Hoard,at,2*e);
            CardText(p+new System.Numerics.Vector2(2.63f,.43f)*e,L10n.Text(option.Zh,option.En),
                i==index?Gold:Ivory,cw-2.82f*e);
            LabelAt(p+new System.Numerics.Vector2(2.63f,1.76f)*e,
                L10n.Text($"{option.First}–{option.Last} 层",$"F{option.First}–{option.Last}"),MutedText);
            if(ImGui.IsItemHovered()) ImGui.SetTooltip(_sackLabels[i]);
        }
        if (selected==null)
        {
            WrapColor(WarningText,L10n.Text("请重新选择本地宫的宝藏。","Select a sack for this dungeon."));
            return true;
        }
        DrawHoardDifficulty(selected.Dungeon,selected.First,farming.TeamEnabled);
        int start=selected.FirstEntry;
        string fast=start<selected.First ? L10n.Text($"{start}–{selected.First-1} 层速刷 > ",$"Rush F{start}–{selected.First-1} > ") : "";
        WrapColor(SuccessText,L10n.Text($"预计路线　{fast}{Math.Max(start,selected.First)}–{selected.Last} 层挖宝",
            $"Plan   {fast}Hunt F{Math.Max(start,selected.First)}–{selected.Last}"));
        WrapColor(MutedText,L10n.Text("自动选择目标范围内或之前的最高可用入口。每 10 层原档接续，目标层段结束后重置本轮新档。",
            "Uses the highest eligible entrance. Continue the same save every 10 floors. Reset only the new save at the end of the tier."));
        return true;
    }

    private void DrawHoardStop(FarmingSettings farming)
    {
        if (farming.TeamEnabled && farming.TreasureRole==FixedPartyRole.Member)
        {
            Section(L10n.Text("循环探索","Repeat"));
            WrapColor(MutedText,L10n.Text("自动同步队长的指定轮数、无限循环或实收数量。就绪后显示本次计划。",
                "Follows the leader's route count, unlimited runs or sack target. Shown after the ready check."));
            return;
        }
        Section(L10n.Text("循环探索","Repeat"));
        int stop=farming.TargetHoardStop;
        DrawField(L10n.Text("停止条件","Stop after"),GuideIcons.Status);
        if (ImGui.Combo("##targetHoardLimit",ref stop,L10n.Labels(EndZh,EndEn),3))
        {
            farming.TargetHoardStop=stop;
            _configuration.Save();
        }
        if (stop==1) return;
        bool count=stop==2;
        int value=Math.Clamp(count ? farming.TargetHoardQuantity : farming.TargetHoardRounds,1,TargetHoard.Max);
        ImGui.SetNextItemWidth(Em*10);
        if (ImGui.InputInt(count?L10n.Text("目标数量","Sacks"):L10n.Text("完整轮数","Routes"),ref value))
        {
            value=Math.Clamp(value,1,TargetHoard.Max);
            if(count) farming.TargetHoardQuantity=value; else farming.TargetHoardRounds=value;
            _configuration.Save();
        }
        WrapColor(MutedText,count
            ? L10n.Text("每组出本核对新增实收，不计原库存，可能超过目标。组队按每人实收核对，不相加。达标后不再进本，未到层段末尾时留档。",
                "Only new sacks count. Checking after a set can exceed the target. Party totals must agree and are never summed. Stop after the set and keep an unfinished route’s save.")
            : L10n.Text("从入口到目标层段结束计 1 轮。","One route runs from the chosen entrance to the end of the tier."));
    }

    private static void DrawTargetProgress(FarmingSession active)
    {
        if(!active.PlanConfirmed || active.Plan.TargetBand is not { } b || active.Plan.Target is not { } goal)
        {
            WrapColor(MutedText,L10n.Text("定向挖宝 · 等待队长同步循环计划","Target hoard · Waiting for the leader's repeat plan"));
            return;
        }
        int floor=active.NextFloor;
        string stage=b.Collects(floor)?L10n.Text("挖宝","Hunt"):L10n.Text("速刷","Rush");
        string amount=goal.Quantity>0 ? $"{active.SacksReceived}/{goal.Quantity}" : active.SacksReceived.ToString();
        string rounds=goal.Rounds>0 ? $"{active.DirectedRounds}/{goal.Rounds}" : active.DirectedRounds.ToString();
        if(goal.Rounds==0 && goal.Quantity==0) rounds+=" · "+L10n.Text("无限循环","Unlimited");
        WrapColor(SuccessText,L10n.Text($"{b.Zh} · {floor}–{floor+9} 层{stage} · 实收 {amount} · 已完成 {rounds} 轮",
            $"{b.En} · {stage} F{floor}–{floor+9} · Received {amount} · Routes {rounds}"));
    }

    internal static bool WarnSoloHoard(uint dungeon,int first,bool team) =>
        !team && (dungeon==1 ? first is >=101 and <=200 : dungeon is 2 or 3 or 4 && first is >=31 and <=100);

    private static void DrawHoardDifficulty(uint dungeon,int first,bool team)
    {
        if (WarnSoloHoard(dungeon,first,team))
            WrapColor(WarningText,L10n.Text("此宝藏难度较高，推荐组队挖掘。",
                "This hoard is more difficult to reach. A party is recommended."));
    }

}
