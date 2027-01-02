#nullable enable
using System;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Dalamud.Movement;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

// A short-lived hint for the normal camera controller. Never keep a game object
// pointer, change target identity, or treat a visible NPC as an open dialogue.
internal sealed class NpcViewTarget
{
    internal const int TurnBudget = 900;
    private ulong _id;
    private uint _baseId, _zone;
    private long _until;
    private long _began, _lastAlign;
    private string? _stage;

    // A camera hint may expire between two cleanup ticks (900 ms vs ~1 s on TW).
    // Its expiry must not start a fresh facing attempt for the same NPC.
    internal bool CameraActive(long now) => _id!=0 && now<_until;
    internal EntranceContact AlignForInteraction(ulong actor,uint expected,uint zone,string stage,
        long now,bool selected,float? angle,bool? visible)
    {
        bool same=actor==_id && _baseId==expected && _zone==zone && _stage==stage &&
            now>=_began && now-_began<4500;
        if (Ready(selected,angle,visible,same?now-_began:0,same?now-_lastAlign:200))
        {
            Clear();
            return EntranceContact.Interact;
        }
        if (same && now-_lastAlign<200) return EntranceContact.Wait;
        Aim(actor,expected,zone,now);
        if (!same) _began=now;
        _stage=stage;
        _lastAlign=now;
        return EntranceContact.Align;
    }

    // These callers have independent receipts and timeouts. Never borrow
    // normal-entry movement or retry state for a save, delete or exchange.
    internal static bool Ready(bool selected,float? angle,bool? visible,long elapsed,long sinceTurn) =>
        selected && EntranceNpcRetry.Facing(angle) && sinceTurn>=200 &&
        (visible!=false || elapsed>=TurnBudget);

    internal bool Prepare(RunContext ctx,IGameObject npc,uint expected,uint zone,string stage)
    {
        if (expected==0 || expected!=npc.BaseId || npc.GameObjectId==0 || npc.Address==0 ||
            !npc.IsTargetable || npc.IsDead || Service.ClientState.TerritoryType!=zone ||
            ctx.Duty.IsInDuty || ctx.Duty.IsTransitioning || ctx.Duty.StateReadFailed ||
            ctx.Token.IsCancellationRequested || ctx.StatusIsError || DutyState.IsClientTransitioning ||
            Service.LocalPlayer is not {IsDead:false} player || !EntranceRoute.AtInteractionDistance(player.Position,npc.Position) ||
            EntranceTravel.BlockReason()!=null || EntryUiReader.HasWindowOrQueue() ||
            UserMovementInput.IsActive || CameraInputCompat.GetCameraInputSource()!=0) return false;
        long now=Environment.TickCount64;
        var actor=npc.GameObjectId;
        bool selected=NpcInteractionGuard.Selected(npc);
        var angle=EntranceNpcRetry.Angle(player.Position,npc.Position,player.Rotation);
        var visible=OnScreen(npc.Position);
        var step=AlignForInteraction(actor,expected,zone,stage,now,selected,angle,visible);
        if(step!=EntranceContact.Align) return step==EntranceContact.Interact;
        bool called=NpcInteractionGuard.PrepareEntrance(npc,!EntranceNpcRetry.Facing(angle));
        ctx.RecordDiagnostic?.Invoke("entrance-facing",new { stage,expected,actor,selected,angle,visible,called,elapsed=now-_began,
            distance=Vector3.Distance(player.Position,npc.Position),
            current=EntranceNpcRetry.Angle(player.Position,npc.Position,player.Rotation) });
        return false;
    }

    internal static bool? OnScreen(Vector3 position)
    {
        try
        {
            if (!float.IsFinite(position.LengthSquared()) || Service.GameGui == null) return null;
            return Service.GameGui.WorldToScreen(position + Vector3.UnitY, out var p) &&
                float.IsFinite(p.X) && float.IsFinite(p.Y);
        }
        catch { return null; } // Optional diagnostic. Never suppress the native LOS check.
    }

    internal void Aim(ulong id, uint baseId, uint zone, long now)
    {
        if (_id!=id || _baseId!=baseId || _zone!=zone) Clear();
        _id = id;
        _baseId = baseId;
        _zone = zone;
        _until = now + TurnBudget;
    }

    internal void Clear() { _id=0; _until=_began=_lastAlign=0; _stage=null; }
    internal bool Matches(ulong id, uint baseId, uint zone, long now) =>
        id != 0 && id == _id && baseId == _baseId && zone != 0 && zone == _zone && now < _until;

    internal Vector3? Current(RunContext ctx)
    {
        long now = Environment.TickCount64;
        if (!CameraActive(now)) return null;
        if (!ctx.StatusIsError && !ctx.Token.IsCancellationRequested &&
            !ctx.Duty.IsInDuty && !ctx.Duty.IsTransitioning && !ctx.Duty.StateReadFailed &&
            !DutyState.IsClientTransitioning && Service.ClientState.TerritoryType == _zone &&
            Service.LocalPlayer is { IsDead: false } player && !Service.Condition[ConditionFlag.Mounted] &&
            CameraInputCompat.GetCameraInputSource() == 0 && EntranceTravel.BlockReason() == null &&
            !EntryUiReader.HasWindowOrQueue() &&
            Service.GameObjects.SearchById(_id) is { IsTargetable:true, IsDead:false, Address:not 0 } obj &&
            Matches(obj.GameObjectId, obj.BaseId, Service.ClientState.TerritoryType, now) &&
            EntranceRoute.Near(player.Position, obj.Position))
            return obj.Position;
        Clear();
        return null;
    }
}
