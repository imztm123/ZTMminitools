#nullable enable
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud;

internal static class TwRoomMovement
{
    // The floor snapshot is available before a spin strategy, target or
    // combat flag exists. Keep Sprint's original combat-based path independent.
    internal static bool PauseBonus(in DeepDungeonStateSnapshot state,bool running) =>
        running && state is { IsValid:true,IsInDeepDungeonTerritory:true,IsInDuty:true,
            DungeonId:1 or 2,FloorKind:DeepDungeonFloorKind.Boss,IsTransitioning:false } &&
        DeepDungeonFloorClassifier.Classify(state.DungeonId,state.Floor)==DeepDungeonFloorKind.Boss;

    internal static string PermissionResult(long calls,long eligible,long applied) =>
        calls<=0 ? "no-calls" : eligible<=0 ? "no-matching-call" : applied<=0 ? "protected" : "returned-allow";
}

internal partial class FsdEngine
{
    private bool _twSpeedPaused;
    private long _twSampleAt, _twReportAt;
    private (uint Dungeon,byte Floor,bool Running,bool Suppress,bool Orbit,bool Force,bool Enabled,float Amount) _twMovementKey;
    private (long Calls,long Eligible,long Applied) _twPrevCounts;
    private Vector3? _twPreviousPosition;
    private float _twMaxSampleSpeed;
    private int _twMotionSamples;

    partial void ApplyBossRoomSpeedPolicy(ref bool suppress)
    {
        suppress |= TwRoomMovement.PauseBonus(in _currentDeepDungeonState,_ddHost?.FsdActive==true);
        _twSpeedPaused=suppress;
    }

    partial void ObserveRoomMovement(bool orbitCombat,bool suppress)
    {
        try
        {
            var state=_currentDeepDungeonState;
            var (_,forced,settings)=_configuration.InspectMovement();
            var key=(state.DungeonId,state.Floor,_ddHost?.FsdActive==true,suppress,orbitCombat,
                forced || settings.ForceMovementEnabled,settings.MovementSpeedEnabled,settings.MovementSpeedIncrease);
            var now=Environment.TickCount64;
            bool changed=key!=_twMovementKey;
            if(!changed && now-_twSampleAt<125)return;
            var current=Service.LocalPlayer?.Position;
            if(!changed && current is { } next && _twPreviousPosition is { } prev && now-_twSampleAt is >=100 and <=350)
            {
                float distance=new Vector2(next.X-prev.X,next.Z-prev.Z).Length();
                float speed=distance*1000/(now-_twSampleAt);
                if(float.IsFinite(speed) && speed<=40)
                {
                    _twMotionSamples++;
                    _twMaxSampleSpeed=Math.Max(_twMaxSampleSpeed,speed);
                }
            }
            _twPreviousPosition=current;
            _twSampleAt=now;
            if(!changed && (now<_twReportAt || !state.IsInDuty))return;
            var force=_forceMovement;
            var counts=force?.ForceCounts ?? default;
            long calls=counts.Calls-_twPrevCounts.Calls;
            long eligible=counts.Eligible-_twPrevCounts.Eligible;
            long applied=counts.Applied-_twPrevCounts.Applied;
            bool newFloor=(_twMovementKey.Dungeon,_twMovementKey.Floor)!=(state.DungeonId,state.Floor) || calls<0;
            if(newFloor){calls=eligible=applied=0;_twMotionSamples=0;_twMaxSampleSpeed=0;}
            _twPrevCounts=counts;
            _twMovementKey=key;
            _twReportAt=now+(state.FloorKind==DeepDungeonFloorKind.Boss ? 5000 : 12000);
            // Measured XZ displacement includes all game effects and other plugins.
            // It cannot establish the result of a particular movement permission.
            TwTrace.Emit("tw-room-movement",new {
                area=state.DungeonId,floor=state.Floor,kind=state.FloorKind.ToString(),
                active=_ddHost?.FsdActive==true,orbitCombat,suppressBonus=suppress,
                configured=settings.MovementSpeedEnabled,bonus=settings.MovementSpeedIncrease,
                ready=_movementSpeed?.IsReady,speedScope=_movementSpeed?.IsScopeAllowed,
                leased=BossKiteSpeedPauseBridge.IsPaused, samples=_twMotionSamples,
                peakXZ=_twMotionSamples==0?(float?)null:MathF.Round(_twMaxSampleSpeed,2),
                forceRequested=settings.ForceMovementEnabled || forced,forceReady=force?.IsReady,
                forceScope=force?.IsScopeAllowed,safe=force?.IsSafetyAllowed,guard=force?.LastGuard,
                calls,eligible,applied,permission=TwRoomMovement.PermissionResult(calls,eligible,applied),
                lastCheck=eligible>0?force?.LastPermission:null,
                eligibleId=eligible>0?force?.RecentIds.EligibleId:null,
                lastOther=calls>eligible?force?.RecentIds.OtherId:null
            },"movement-sample",$"{state.DungeonId}/{state.Floor}/{suppress}/{orbitCombat}/{now/3000}",true);
            _twMotionSamples=0;
            _twMaxSampleSpeed=0;
        }
        catch(Exception ex)
        {
            TwTrace.Emit("tw-room-movement",new {error=ex.GetType().Name},"movement-error","read");
        }
    }

    private readonly TwAssistJournal _twAssist = new();

    // Sample after DDH item dispatch and the sprint update. A guard sampled before
    // dispatch may still reflect the previous frame; keep that separate.
    partial void ObserveAssistFrame(bool priority)
    {
        try
        {
            var floor = _ddHost?.FloorController;
            _twAssist.Observe(_configuration, _currentDeepDungeonState, floor?.PendingMovementItem,
                priority, floor?.ForceMovementInteractionProtected == true, _autoSprint?.CurrentSprintStage,
                _forceMovement, Environment.TickCount64);
        }
        catch (Exception ex)
        {
            TwTrace.Emit("tw-assist-error",new { error=ex.GetType().Name },"assist-error","sample");
        }
    }

    partial void DrawAssistEvidence(bool selected)
    {
        if(!selected)return;
        if(_twSpeedPaused && _configuration.ActiveMovement().MovementSpeedEnabled)
            ImGui.TextWrapped(L10n.Traditional?"首領房已暫停額外移速，保留原本設定。":
                L10n.Text("首领房已暂停额外移速，保留原设置。","Bonus speed paused for this boss. Settings retained."));
        if(_forceMovement is not {IsReady:true,IsScopeAllowed:true} force || !_configuration.UseForceMovement())return;
        // Reserve one line even when the protection state changes mid-cast.
        ImGui.TextDisabled(force.IsSafetyAllowed
            ? (L10n.Traditional?"強制移動待命，實際觸發請查看日誌。":
                L10n.Text("强制移动待命，实际触发请查看日志。","Forced movement ready. See log for actual calls."))
            : (L10n.Traditional?"強制移動暫停中（施法、動畫、互動或機制保護）":
                L10n.Text("强制移动暂停中（读条、动画、交互或机制保护）",
                    "Paused during casts, locks, interactions or mechanics.")));
    }
}

// Value-only snapshots; never retain a game pointer or pending item.
internal sealed class TwAssistJournal
{
    private (uint Area,byte Floor,uint Profile,bool Separate,bool Sprint,bool Force,bool Temporary)? _last;
    private (FloorItemUseKey Key,DateTime At)? _item;
    private long _reviewAt;

    internal void Observe(FsdSettings config, DeepDungeonStateSnapshot state, PendingFloorItemUse? pending,
        bool priority, bool interaction, string? sprintStage, Runtime.Helpers.ForceMovementController? force, long now)
    {
        var (profile,temporary,settings)=config.InspectMovement();
        var key=(state.DungeonId,state.Floor,profile,config.SeparateMovement,settings.AutoSprint,settings.ForceMovementEnabled,temporary);
        if (_last != key)
        {
            if (_last?.Area != state.DungeonId || _last?.Floor != state.Floor)
            {
                _item=null;
                _reviewAt=0;
            }
            _last=key;
            TwTrace.Emit("tw-assist-profile",new {
                area=state.DungeonId,floor=state.Floor,profile,separate=config.SeparateMovement,
                sharedSprint=config.AutoSprint,sharedForce=config.ForceMovementEnabled,
                sprint=settings.AutoSprint,force=settings.ForceMovementEnabled,temporary,
                effectiveForce=settings.ForceMovementEnabled||temporary
            },"assist-profile",key.ToString());
        }
        if (!state.IsValid || !state.IsInDuty || state.IsTransitioning) return;
        string stage;
        uint? item=null;
        if (pending!=null)
        {
            if (_item == (pending.Key,pending.DispatchedAtUtc)) return;
            _item=(pending.Key,pending.DispatchedAtUtc);
            item=pending.Key.ItemId;
            _reviewAt=0;
            stage="pending";
        }
        else if (_item is { } previous)
        {
            item=previous.Key.ItemId;
            _item=null;
            _reviewAt=now+1000;
            stage="pending-ended";
        }
        else if (_reviewAt!=0 && now>=_reviewAt)
        {
            _reviewAt=0;
            stage="follow-up";
        }
        else return;
        var counts=force?.ForceCounts ?? default;
        TwTrace.Emit("tw-assist-item",new {
            stage,area=state.DungeonId,floor=state.Floor,item,kind=pending?.Key.Kind.ToString(),
            priority,interaction,sprint=settings.AutoSprint,sprintStage,
            force=settings.ForceMovementEnabled||temporary,ready=force?.IsReady,scope=force?.IsScopeAllowed,
            safeBeforeHost=force?.IsSafetyAllowed,guardBeforeHost=force?.LastGuard,
            lastPermission=force?.LastPermission,calls=counts.Calls,eligible=counts.Eligible,applied=counts.Applied
        },"assist-item",stage);
    }
}
