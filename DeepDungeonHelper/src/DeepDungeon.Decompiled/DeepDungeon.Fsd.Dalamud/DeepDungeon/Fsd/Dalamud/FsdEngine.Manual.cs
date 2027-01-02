#nullable enable
using System;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Runtime;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    internal bool ManualInterventionActive => _ddHost?.Context?.Manual.Active==true;
    internal bool ObserveOnly => ManualInterventionActive || _ddHost?.Context is
        { EntryReadyForDuty:false, FarmingPlan: { IsTeam:true, IsSavedClimb:true }, Duty.IsInDuty:true };

    private bool ManualAvailable => _ddHost is { FsdActive:true, IsLeavingDuty:false, Context: { } ctx }
        && ctx is { EntryReadyForDuty:true, StatusIsError:false, AttemptAborted:false,
            TerminalRoomObserved:false, DutyCompletionObserved:false, DutyFailureObserved:false,
            FarmingPlan:not null, Duty: { IsInDuty:true, IsTransitioning:false, StateReadFailed:false } }
        && !ctx.Token.IsCancellationRequested && !DutyState.IsClientTransitioning &&
        ManualIdentity.Eligible(ctx.Duty.DungeonId,ctx.Duty.Floor);

    private void ReleaseRunControls(RunContext ctx)
    {
        ctx.Rescue.Reset();
        _fixedPartyDuty.Update(null);
        _ddHost?.FloorController.InterruptForManual();
        ctx.Navigator.CancelAll();
        ctx.CombatAssist.Suspend();
        ctx.ForgetPreparation();
        ClearPendingPassageFollowup();
        Utilities.DirectMovementController.StopOffsetSyncPulse();
        _camera.Update(false,null,DateTime.UtcNow,false);
    }

    private long _nextResumeCheck;
    private bool _resumeAllowed;
    private bool _outputUncertain;
    private string ManualLabel => ManualInterventionActive ?
        L10n.Text("继续自动探索","Resume auto") : L10n.Text("临时手动接管","Take control");

    private void BeginManual(bool rescue)
    {
        if (!ManualAvailable || _ddHost?.Context is not { FarmingPlan:{ } plan } ctx ||
            ctx.Manual.Active) return;
        if (!PartyPresence.Snapshot(plan,ctx.Duty,out var identity,out _,pausing:true) ||
            !ctx.Manual.Start(identity,rescue))
        {
            _farmingError=L10n.Text("暂时无法确认角色或队伍，未暂停。请稍后重试。","Character or party unavailable. Still running. Try again shortly.");
            return;
        }
        _resumeAllowed=false;
        _nextResumeCheck=0;
        _farmingError=null;
        ReleaseRunControls(ctx);
        _ddHost.FloorController.SessionStats.Observe(DateTime.UtcNow,false);
        _outputUncertain=false;
        if (_rotationControl.DesiredEnabled)
        {
            try { _outputUncertain=!SetRotationEnabled(_configuration.Rotation.Provider,false,
                _configuration.Rotation.CustomDisableCommand??""); }
            catch { _outputUncertain=true; }
        }
        _rotationControl.Reset();
        ctx.StatusLine=rescue ?
            L10n.Text("救援已 90 秒无进展，等待人工救援。","No rescue progress for 90 seconds. Waiting for help.") :
            L10n.Text("手动接管中，原探索任务已保留。","Manual control. Run retained.");
        ctx.RecordDiagnostic?.Invoke("manual-takeover",new {stage="paused",area=identity.Dungeon,
            floor=identity.Floor,party=plan.FixedParty.Enabled,rescue,_outputUncertain});
        if (rescue)
        {
            string message=L10n.Text($"第 {identity.Floor} 层队友倒地，救援 90 秒无进展。已暂缓探索，请手动救人。原任务和存档已保留。",
                $"F{identity.Floor}: party revival stalled for 90 seconds. Automation paused. Raise the party manually. Run and save retained.");
            string remote=SendDutyAlert(L10n.Text("组队救援需要接管","Party rescue needs help"),message);
            ctx.RecordDiagnostic?.Invoke("party-rescue-alert",new {floor=identity.Floor,remote});
            Service.Chat.Print("[DDH] "+message);
        }
        PublishActivitySnapshot();
    }

    private void CheckRescueTimeout()
    {
        if (_ddHost?.Context is not { } ctx || ctx.Manual.Active) return;
        var rescue=ctx.Rescue;
        var watch=ctx.Manual.Watch;
        if (!rescue.Active) { watch.Reset(); return; }
        if (!ManualAvailable || Service.LocalPlayer is not { IsDead:false }) return;
        ulong target=ctx.CombatAssist.SelectedId;
        var mob=target==0 ? null : Service.GameObjects.SearchById(target) as IBattleChara;
        long now=Environment.TickCount64;
        bool weakWait=rescue.RecoveryWait(ctx.Duty.ReturnProgress>=11,ctx.PartyRecovery && ctx.Revival.Weak,now);
        if (watch.Due(now,ctx.Duty.Floor,rescue.Down,ctx.Duty.ReturnProgress,
                _ddHost.FloorController.RescueRoom,mob?.GameObjectId??0,mob?.CurrentHp??0,weakWait) &&
            !Service.Condition[ConditionFlag.InCombat] && !Service.Condition[ConditionFlag.Casting] &&
            !Service.Condition[ConditionFlag.OccupiedInEvent] && !Service.Condition[ConditionFlag.OccupiedInQuestEvent] &&
            !_ddHost.FloorController.IsRescueUnsafe)
            BeginManual(true);
    }

    private void PollManual(bool requested=false)
    {
        if (_ddHost?.Context is not { FarmingPlan:{ } plan } ctx || !ctx.Manual.Active) return;
        long now=Environment.TickCount64;
        if (!requested && now<_nextResumeCheck) return;
        _nextResumeCheck=now+100;
        _resumeAllowed=false;
        bool outside=!ctx.Duty.IsInDuty && !ctx.Duty.StateReadFailed && !ctx.Duty.IsTransitioning &&
            !DutyState.IsClientTransitioning && Service.LocalPlayer!=null;
        if (ctx.Manual.LeftDuty(outside,now))
        {
            string notice=L10n.Text("手动接管期间已出本，原任务已结束并保留存档。登顶请从原档接手。",
                "Left during manual control. Stopped and kept the save. Use climb from save to continue.");
            ctx.RecordDiagnostic?.Invoke("manual-takeover",new {stage="outside-kept"});
            ctx.StatusLine=_farmingError=notice;
            StopFullSelfDelving();
            return;
        }
        bool matched=PartyPresence.Snapshot(plan,ctx.Duty,out var identity,out bool alive);
        bool safe=matched && ManualAvailable && !Service.Condition[ConditionFlag.OccupiedInEvent] &&
            !Service.Condition[ConditionFlag.OccupiedInQuestEvent] && !Service.Condition[ConditionFlag.OccupiedInCutSceneEvent] &&
            !Service.Condition[ConditionFlag.Casting] && !Movement.UserMovementInput.IsActive;
        _resumeAllowed=ctx.Manual.Ready(identity,safe,alive,now,requested);
        ctx.StatusLine= !matched || !ctx.Manual.Same(identity)
            ? L10n.Text("请确认原角色、职业、队伍和当前层段。","Check character, job, party and set.")
            : !alive ? L10n.Text("等待全员复活。","Waiting for all players to revive.")
            : ctx.DutyFailureObserved || ctx.DutyCompletionObserved ?
                L10n.Text("本组已结算，请手动出本。原档保留。","The set has ended. Leave manually. Save retained.")
            : ctx.Manual.Rescue ? L10n.Text("全员存活并稳定 3 秒后自动继续。","Resuming after the whole party is alive and ready for 3 s.")
            : L10n.Text("确认角色站稳、交互结束后即可继续。","Finish any interaction and stand still to resume.");
        if (!_resumeAllowed || !ctx.Manual.ResumeRequested && !ctx.Manual.Rescue) return;
        ReleaseRunControls(ctx);
        ctx.RecordDiagnostic?.Invoke("manual-takeover",new {stage="resumed",from=ctx.Manual.FromFloor,
            floor=identity.Floor,rescue=ctx.Manual.Rescue});
        ctx.Manual.Reset();
        _rotationControl.Reset();
        _resumeAllowed=_outputUncertain=false;
        ctx.StatusLine=L10n.Text("已恢复原任务，正在重新观察本层。","Resumed. Refreshing floor information.");
    }

    internal Action? DrawManualBinding;
    internal bool CanToggleManual => ManualAvailable;
    internal bool ManualResumePending => _ddHost?.Context?.Manual.ResumeRequested==true;

    internal void ToggleManualControl()
    {
        if (!ManualAvailable || _ddHost?.Context is not { } ctx) return;
        if (ctx.Manual.Rescue || ctx.Manual.ResumeRequested)
        {
            ctx.Manual.KeepManual();
            _resumeAllowed=false;
            return;
        }
        if(ctx.Manual.Active) PollManual(true);
        else BeginManual(false);
    }

    private void DrawManualControl(float width,bool mini=false)
    {
        bool held=ManualInterventionActive;
        if (held && _ddHost?.Context is { Manual.Rescue:true } rescuing)
        {
            if (mini ? ImGui.SmallButton(L10n.Text("保持手动##keepManual","Stay manual##keepManual")) :
                Bevel("##keepManual",L10n.Text("保持手动","Stay manual"),width,true))
                rescuing.Manual.KeepManual();
            return;
        }
        ImGui.BeginDisabled(held ? !_resumeAllowed : !ManualAvailable);
        string label=mini ? (held ? L10n.Text("继续","Resume") : L10n.Text("接管","Manual")) : ManualLabel;
        bool pressed=mini ? ImGui.SmallButton(label+"###ddhManualMini") :
            Bevel("##ddhManual",label,width,!held||_resumeAllowed);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(held ? _ddHost?.CurrentStatus??"" : L10n.Text(
                "立即暂停本机自动操作，保留任务。同一十层组内可继续。游戏倒计时不会暂停。",
                "Pause automation on this client and keep the run. Resume in this set. The duty timer keeps running."));
        if (pressed)
        {
            ToggleManualControl();
        }
    }
    private void DrawPartyStart(bool inside,float space,string? blocked)
    {
        var f=_configuration.Farming;
        int first=f.SummitRush ? FarmingPlan.SummitEntry(f.DungeonId) : 1;
        Section(inside ? L10n.Text("接回当前队伍","Continue in this duty") :
            L10n.Text("选择起点","Choose a starting point"));
        WrapColor(MutedText,inside ?
            L10n.Text("手动救人后，等全员复活，再一起接手当前层。","After a rescue, wait for everyone to revive. Then each player takes over here.") :
            L10n.Text("新建需要每人一个空槽。已有进度时，全员选「原队接手登顶」。",
                "New runs need a free slot per player. To continue a save, everyone chooses Resume party."));
        float gap=ImGui.GetStyle().ItemSpacing.X;
        string fresh=L10n.Text($"新建存档 · 第 {first} 层",$"New save · F{first}");
        string carry=inside ? L10n.Text("原队接手 · 从当前层继续","Resume party from this floor") :
            L10n.Text("原队接手登顶","Resume party");
        float need=Math.Max(ImGui.CalcTextSize(fresh).X,ImGui.CalcTextSize(carry).X)+Em*2;
        bool stack=inside || space<2*need+gap;
        float width=stack ? space : (space-gap)/2;
        ImGui.BeginDisabled(blocked!=null || _bridgeLeaveDutyContext!=null ||
            _bridgeDeleteSaveContext!=null || _bridgeDeleteSaveFlow!=null);
        if (!inside)
        {
            if (Bevel("##partyNew",fresh,width,true))
            {
                try
                {
                    var result=StartSelectedFarming(new FsdStartRequest());
                    _farmingError=result.Ok?null:result.Error;
                }
                catch(Exception ex)
                {
                    Service.Log.Error(ex,"[DDH] Party start failed");
                    _farmingError=L10n.Text("组队启动失败，请检查日志。","Party start failed. Check the log.");
                }
            }
            DrawClimbReminder(f.Mode,TravelTooltip());
            if (!stack) ImGui.SameLine();
        }
        DrawSavedClimbButton(false,width,carry);
        ImGui.EndDisabled();
    }

    private void DrawControlState()
    {
        if (_ddHost?.Context is not { } ctx) return;
        if (!ctx.Manual.Active)
        {
            if (ctx.FarmingPlan?.IsSavedClimb==true && ctx.FarmingPlan.IsTeam)
            {
                WrapColor(SuccessText,L10n.Text("原队接手中 · 保留各自存档","Party takeover · saves protected"));
                if (!ctx.EntryReadyForDuty && !string.IsNullOrWhiteSpace(ctx.StatusLine))
                    WrapColor(MutedText,ctx.StatusLine);
            }
            if (ctx.Duty.IsBossFloor && ctx.PartyBoss.Holding && ctx.PartyBoss.Applies(ctx.Duty.DungeonId,ctx.Duty.Floor))
                WrapColor(MutedText,ctx.PartyBoss.Status);
            else if (ctx.PartyRecovery && ctx.Revival.Weak)
                WrapColor(MutedText,ctx.Revival.PartyStatus());
            else if (ctx.Revival is {Weak:true,PauseOutput:true} && ctx.Revival.Applies(ctx.Duty.DungeonId,ctx.Duty.Floor))
                WrapColor(MutedText,L10n.Text("衰弱期间只收取可开的宝箱。没有宝箱时原地等待，恢复后自动继续。",
                    "While weakened, loot eligible chests or wait in place. Combat resumes after recovery."));
            else if (ManualAvailable)
                WrapColor(MutedText,L10n.Text("临时接管只暂停本机，可在本组继续。停止探索会结束任务。",
                    "Take control to pause this run. Stop ends the task."));
            return;
        }
        Section(ctx.Manual.Rescue ? L10n.Text("救援暂停 · 90 秒无进展","Rescue paused · 90 s without progress") :
            L10n.Text("手动接管中","Manual control"));
        if (ctx.Manual.Rescue)
            WrapColor(WarningText,L10n.Text("请先救起队友。全员复活并稳定 3 秒后自动继续，需要更多时间可选「保持手动」。",
                "Revive the party. Automation resumes after everyone is ready for 3 s. Select Stay manual for more time."));
        else
            WrapColor(MutedText,L10n.Text("原任务已保留，副本倒计时仍在继续。","Run retained. The duty timer is still running."));
        if (!_resumeAllowed && (!ctx.Manual.Rescue || ctx.DutyFailureObserved || ctx.DutyCompletionObserved))
            WrapColor(WarningText,ctx.StatusLine);
        if (_outputUncertain) WrapColor(WarningText,L10n.Text("请确认自动输出已关闭。","Check that your rotation plugin is off."));
    }

}
