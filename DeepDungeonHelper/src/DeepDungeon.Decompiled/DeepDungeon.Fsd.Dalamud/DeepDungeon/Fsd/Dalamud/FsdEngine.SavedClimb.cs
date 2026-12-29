#nullable enable
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;
using DeepDungeon.Fsd.Runtime;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    // One-shot dialog. Never persist a guessed save slot or replace the
    // normal start action, emergency takeover setting or repetition count.
    private int _savedClimbSet, _savedClimbSlot;
    private bool _savedClimbInside;
    private string? _savedClimbError;

    private void DrawSavedClimbButton(bool besideEmergency)
    {
        const string popup = "##ddhSavedClimb";
        string title = _currentInDeepDungeon ? L10n.Text("从当前层接手登顶", "Climb from here")
            : L10n.Text("从指定层接手登顶", "Climb from save");
        if (besideEmergency && ImGui.GetItemRectMax().X + ImGui.GetStyle().ItemSpacing.X +
            ImGui.CalcTextSize(title).X + 2 * ImGui.GetStyle().FramePadding.X <=
            ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X)
            ImGui.SameLine();
        if (ImGui.Button(title + "###ddhSavedClimbButton"))
        {
            _savedClimbSet = _savedClimbSlot = 0;
            _savedClimbInside = _currentInDeepDungeon;
            _savedClimbError = null;
            ImGui.OpenPopup(popup);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(L10n.Text("沿用当前登顶策略，打完本组后继续下一组，直至登顶。保留原档。",
                "Keep climbing across sets with the selected strategy. Keep the save at the summit."));
        if (!ImGui.IsPopupOpen(popup)) return;
        ImGui.SetNextWindowSize(new Vector2(Math.Min(28 * Em, ImGui.GetMainViewport().WorkSize.X - 2 * Em), 0), ImGuiCond.Always);
        if (!ImGui.BeginPopup(popup)) return;
        try
        {
            var farming = _configuration.Farming;
            var dungeon = farming.DungeonId;
            int top = EmergencyTakeoverPolicy.GetMaxFloor(dungeon);
            string mode = farming.SummitRush ? L10n.Text("登顶速刷", "Summit Rush") : L10n.Text("死灵术士", "Necromancer");
            var ids = FarmingDungeonIds;
            int selected = Array.IndexOf(ids, dungeon);
            if (selected < 0 || _savedClimbInside != _currentInDeepDungeon)
            {
                ImGui.CloseCurrentPopup();
                return;
            }
            string name = DungeonLabelsFor(ids.Length == 4)[selected];
            ImGui.TextColored(Gold, $"{name}  ·  {mode}");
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
                choices[0] = L10n.Text("选择存档显示的起始层", "Select the saved starting floor");
                for (int i = 1; i < choices.Length; i++)
                    choices[i] = L10n.Text($"第 {i * 10 - 9} 层", $"Floor {i * 10 - 9}");
                ImGui.TextUnformatted(L10n.Text("存档起始层", "Starting floor"));
                ImGui.SetNextItemWidth(-1);
                if (ImGui.Combo("##savedClimbFloor", ref _savedClimbSet, choices, choices.Length))
                {
                    floor = _savedClimbSet == 0 ? 0 : 1 + (_savedClimbSet - 1) * 10;
                    _savedClimbError = null;
                }
            }
            ImGui.TextUnformatted(L10n.Text("存档槽位", "Save slot"));
            string[] slots = [L10n.Text("自动匹配层数", "Match by floor"), L10n.Text("存档 1", "Save 1"), L10n.Text("存档 2", "Save 2")];
            ImGui.SetNextItemWidth(-1);
            if (ImGui.Combo("##savedClimbSlot", ref _savedClimbSlot, slots, slots.Length)) _savedClimbError = null;
            ImGui.Spacing();
            ImGui.TextWrapped(L10n.Text($"每组出本后续用同一存档，直至第 {top} 层。只跑一次，不新建、不删档。两份存档同层时请指定槽位。",
                $"Continue on the same save through floor {top}. One climb only. No save creation or deletion. Choose a slot if both saves start on the same floor."));
            if (!string.IsNullOrEmpty(_savedClimbError)) ImGui.TextWrapped(_savedClimbError);
            ImGui.Spacing();
            bool valid = floor > 0 && _savedClimbInside == _currentInDeepDungeon;
            float half = (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X) * .5f;
            ImGui.BeginDisabled(!valid);
            bool start = Bevel("##startSavedClimb", valid ? L10n.Text($"从 {floor} 层登顶", $"Climb from F{floor}")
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
        if (!SavedClimbPolicy.TryCreate(_configuration, floor, slot, facts, Service.PlayerState.ContentId,
                player.ClassJob.RowId, Service.PartyList.Length > 1, out var session, out string error))
            return new(false, error);
        if (!TryStartOutsideDutyFsd(() => new FarmingScenario(session!), 1, false, null, out error))
            return new(false, error);
        Service.Log.Info($"[SavedClimb] dungeon={session!.Plan.DungeonId} floor={floor} entry={session.NextFloor} slot={slot} inDuty={facts.InDuty} rush={session.Plan.SummitRush}");
        return new(true);
    }
}
