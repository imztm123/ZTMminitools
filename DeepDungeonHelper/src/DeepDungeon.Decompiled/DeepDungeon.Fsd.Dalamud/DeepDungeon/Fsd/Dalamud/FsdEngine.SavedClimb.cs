#nullable enable
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Runtime;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    // This dialog starts at one climb. Never persist a guessed slot or replace the
    // normal start action, emergency takeover setting or repetition count.
    private int _savedClimbSet, _savedClimbSlot;
    private int _savedRuns=1;
    private bool _savedUnlimited;
    private bool _savedClimbInside;
    private string? _savedClimbError;

    private void DrawSavedClimbButton(bool besideEmergency,float width=0,string? caption=null)
    {
        const string popup = "##ddhSavedClimb";
        bool partyClimb=_configuration.Farming.TeamEnabled && _configuration.Farming.Mode==FarmingMode.DeepProgression;
        string title = partyClimb ? L10n.Text("原队接手登顶","Resume party") : _currentInDeepDungeon ? L10n.Text("从当前层接手登顶", "Climb from here")
            : L10n.Text("从指定层接手登顶", "Climb from save");
        if (besideEmergency && ImGui.GetItemRectMax().X + ImGui.GetStyle().ItemSpacing.X +
            ImGui.CalcTextSize(title).X + 2 * ImGui.GetStyle().FramePadding.X <=
            ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X)
            ImGui.SameLine();
        if (width>0 ? Bevel("##ddhSavedClimbButton",caption??title,width,_currentInDeepDungeon)
            : ImGui.Button(title + "###ddhSavedClimbButton"))
        {
            _savedClimbSet = _savedClimbSlot = 0;
            _savedRuns=1;
            _savedUnlimited=false;
            _savedClimbInside = _currentInDeepDungeon;
            _savedClimbError = null;
            ImGui.OpenPopup(popup);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(L10n.Text("沿用当前登顶策略，打完本组后继续下一组，直至登顶。保留原档。",
                "Keep climbing across sets with the selected strategy. Keep the save at the summit."));
        if (!ImGui.IsPopupOpen(popup)) return;
        float available=MathF.Min(ImGui.GetWindowSize().X,ImGui.GetMainViewport().WorkSize.X);
        float dialogWidth=Math.Clamp(available-2*Em,Math.Min(available,14*Em),30*Em);
        {
            // Anchor the dialog over the launch row, independent of mouse
            // position or which side of the window the button occupies.
            var low=ImGui.GetItemRectMin();
            var high=ImGui.GetItemRectMax();
            var vp=ImGui.GetMainViewport();
            float center=ImGui.GetWindowPos().X+ImGui.GetWindowSize().X*.5f;
            float left=Math.Clamp(center-dialogWidth*.5f,vp.WorkPos.X+Em,
                Math.Max(vp.WorkPos.X+Em,vp.WorkPos.X+vp.WorkSize.X-dialogWidth-Em));
            float halfHeight=MathF.Min(12*Em,vp.WorkSize.Y*.5f);
            float y=Math.Clamp((low.Y+high.Y)*.5f,vp.WorkPos.Y+halfHeight,vp.WorkPos.Y+vp.WorkSize.Y-halfHeight);
            ImGui.SetNextWindowPos(new Vector2(left,y),ImGuiCond.Appearing,new Vector2(0,.5f));
        }
        ImGui.SetNextWindowSizeConstraints(new Vector2(dialogWidth,0),
            new Vector2(dialogWidth,Math.Max(Em*6,ImGui.GetMainViewport().WorkSize.Y-2*Em)));
        ImGui.SetNextWindowSize(new Vector2(dialogWidth,0),ImGuiCond.Always);
        if (!ImGui.BeginPopup(popup)) return;
        try
        {
            var farming = _configuration.Farming;
            var dungeon = farming.DungeonId;
            int top = EmergencyTakeoverPolicy.GetMaxFloor(dungeon);
            string mode = partyClimb ? (farming.SummitRush ? L10n.Text("组队快速登顶","Party summit rush") :
            L10n.Text("组队登顶","Party climb")) : farming.SummitRush ? L10n.Text("登顶速刷", "Summit Rush") : L10n.Text("死灵术士", "Necromancer");
            var ids = FarmingDungeonIds;
            int selected = Array.IndexOf(ids, dungeon);
            if (selected < 0 || _savedClimbInside != _currentInDeepDungeon)
            {
                ImGui.CloseCurrentPopup();
                return;
            }
            string name = DungeonLabelsFor(ids.Length == 4)[selected];
            string heading=partyClimb ? $"{name}  ·  {mode}  ·  "+(farming.SummitRole==FixedPartyRole.Leader
                ? L10n.Text("队长","Leader") : L10n.Text("队员","Member")) : $"{name}  ·  {mode}";
            WrapColor(Gold,heading);
            if (partyClimb)
                WrapColor(MutedText,L10n.Text("保持原队伍、队长和职业。全员选择同一模式并确认。",
                    "Keep the same party, leader and jobs. Everyone confirms the same mode."));
            ImGui.Separator();
            int floor = _savedClimbInside ? _currentDeepDungeonState.Floor :
                _savedClimbSet == 0 ? 0 : 1 + (_savedClimbSet - 1) * 10;
            if (_savedClimbInside)
            {
                ImGui.TextWrapped(L10n.Text($"接手当前第 {floor} 层，连续攻略至第 {top} 层。", $"Take over floor {floor} and climb to floor {top}."));
            }
            else
            {
                string[] choices = new string[top / 10 + 1];
                choices[0] = partyClimb ? L10n.Text("自动 · 全队共同的最高层段","Auto · highest shared floor") : L10n.Text("选择存档显示的起始层", "Select the saved starting floor");
                for (int i = 1; i < choices.Length; i++)
                    choices[i] = L10n.Text($"第 {i * 10 - 9} 层", $"Floor {i * 10 - 9}");
                ImGui.TextUnformatted(partyClimb ? L10n.Text("全队起始层","Party starting floor") : L10n.Text("存档起始层", "Starting floor"));
                ImGui.SetNextItemWidth(-1);
                if (ImGui.Combo("##savedClimbFloor", ref _savedClimbSet, choices, choices.Length))
                {
                    floor = _savedClimbSet == 0 ? 0 : 1 + (_savedClimbSet - 1) * 10;
                    _savedClimbError = null;
                }
            }
            ImGui.TextUnformatted(partyClimb ? (_savedClimbInside ? L10n.Text("本组通关后读取","After this set") : L10n.Text("我的存档","My save slot")) : L10n.Text("存档槽位", "Save slot"));
            string[] slots = [L10n.Text("自动匹配层数", "Match by floor"), L10n.Text("存档 1", "Save 1"), L10n.Text("存档 2", "Save 2")];
            ImGui.SetNextItemWidth(-1);
            if (ImGui.Combo("##savedClimbSlot", ref _savedClimbSlot, slots, slots.Length)) _savedClimbError = null;
            ImGui.Spacing();
            if (partyClimb)
            {
                WrapColor(MutedText,L10n.Text("同层有两份存档时，请指定自己那一份。队员的槽位可以不同。",
                    "If both saves start at the same floor, choose yours. Players can use different slots."));
            }
            else ImGui.TextWrapped(L10n.Text($"沿用原档至第 {top} 层。同层双档请指定槽位。",
                $"Use the current save through F{top}. Choose a slot if both saves start on the same floor."));
            ImGui.Spacing();
            Section(L10n.Text("接手后的计划","Climb plan"));
            DrawRepeatLimit("carryRepeat",ref _savedRuns,ref _savedUnlimited);
            if (_savedUnlimited || _savedRuns>1)
            {
                int fresh=farming.SummitRush ? FarmingPlan.SummitEntry(dungeon) : 1;
                WrapColor(Gold,L10n.Text($"接手计入第1轮，保留原档。之后从第{fresh}层新建，无空槽即停。仅在已领奖且还要继续时重置新档。",
                    $"This is climb 1. Keep the original. Further climbs start at F{fresh} in a free slot or stop. Reset a new save only after verified rewards and only to repeat."));
                if(partyClimb) WrapColor(MutedText,L10n.Text("全员选择相同次数，每人另留一个空槽。","Match limits and leave one extra free slot each."));
            }
            else WrapColor(SuccessText,L10n.Text("只接手这一次，不新建、不删档。","One climb. No saves created or deleted."));
            if (!string.IsNullOrEmpty(_savedClimbError)) ImGui.TextWrapped(_savedClimbError);
            ImGui.Spacing();
            bool valid = (floor>0 || partyClimb && !_savedClimbInside) && _savedClimbInside == _currentInDeepDungeon;
            float half = (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X) * .5f;
            ImGui.BeginDisabled(!valid);
            bool start = Bevel("##startSavedClimb", partyClimb ? L10n.Text("确认接手","Take over") : valid ? L10n.Text($"从 {floor} 层登顶", $"Climb from F{floor}")
                : L10n.Text("接手登顶", "Start climb"), half, true);
            ImGui.EndDisabled();
            ImGui.SameLine();
            if (Bevel("##cancelSavedClimb", L10n.Text("取消", "Cancel"), half)) ImGui.CloseCurrentPopup();
            if (valid && start)
            {
                try
                {
                    var result = StartSavedClimb(floor, _savedClimbSlot - 1);
                    _savedClimbError = result.Error;
                    if (result.Ok) ImGui.CloseCurrentPopup();
                }
                catch (Exception ex)
                {
                    Service.Log.Error(ex, "[SavedClimb] Start failed");
                    _savedClimbError = L10n.Text("接手登顶启动失败，请检查日志。", "Climb failed to start. Check the log.");
                }
            }
        }
        finally { ImGui.EndPopup(); }
    }

    private FsdControlResult StartSavedClimb(int floor, int slot)
    {
        RequestStartupReport();
        if (ProgressionPauseLocked)
            return new(false, L10n.Text("请先处理已有暂停记录。", "Resume or clear the paused run first."));
        if (_configuration.Farming.DungeonId == 4 && !PilgrimsTraverseAvailability.IsAvailable)
            return new(false, PtUnavailable);
        var duty = _dutyState;
        if (duty == null || duty.IsInDuty != _savedClimbInside || duty.IsInDuty && duty.Floor != floor ||
            Service.LocalPlayer is not { IsDead: false } player)
            return new(false, L10n.Text("当前状态已变更，请重新选择起点。", "State changed. Select your starting floor again."));
        var facts = new FarmingEntryFacts(!duty.StateReadFailed && !duty.IsTransitioning && !DutyState.IsClientTransitioning,
            duty.IsInDuty, duty.DungeonId, duty.Floor);
        FarmingSession? session;
        string error;
        var config=_configuration.Farming;
        if (config.TeamEnabled && config.Mode==FarmingMode.DeepProgression)
        {
            if (!TeamRoster.TryRead(config.Mode,config.PartyFor(config.Mode).Role,out var team,out error,
                allowUnloadedJobs:!facts.InDuty)) return new(false,error);
            if (!SavedClimbPolicy.TryParty(_configuration,facts,floor,slot,Service.PlayerState.ContentId,
                player.ClassJob.RowId,team.Key,team.Index,team.Count,out session,out error)) return new(false,error);
        }
        else if (!SavedClimbPolicy.TryCreate(_configuration, floor, slot, facts, Service.PlayerState.ContentId,
            player.ClassJob.RowId, Service.PartyList.Length > 1, out session, out error))
            return new(false, error);
        if(session==null || !session.SetSavedRepeat(_savedRuns,_savedUnlimited) ||
                !session.CheckOwner((Service.PlayerState.ContentId,player.ClassJob.RowId)))
                return new(false,L10n.Text("无法核对接手计划，请重新确认。","Check the takeover plan and try again."));
            if (!TryStartOutsideDutyFsd(() => new FarmingScenario(session), session.Plan.TargetCycles, session.Plan.Infinite, null, out error))
            return new(false, error);
        Service.Log.Info($"[SavedClimb] dungeon={session!.Plan.DungeonId} floor={floor} entry={session.NextFloor} slot={slot} inDuty={facts.InDuty} rush={session.Plan.SummitRush}");
        return new(true);
    }
}
