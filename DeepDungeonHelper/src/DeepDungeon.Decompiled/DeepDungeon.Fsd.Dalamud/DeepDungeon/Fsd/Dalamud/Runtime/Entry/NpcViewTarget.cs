#nullable enable
using System;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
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
        _id = id;
        _baseId = baseId;
        _zone = zone;
        _until = now + TurnBudget;
    }

    internal void Clear() => _id = 0;
    internal bool Matches(ulong id, uint baseId, uint zone, long now) =>
        id != 0 && id == _id && baseId == _baseId && zone != 0 && zone == _zone && now < _until;

    internal Vector3? Current(RunContext ctx)
    {
        if (_id == 0) return null;
        long now = Environment.TickCount64;
        if (now < _until && !ctx.StatusIsError && !ctx.Token.IsCancellationRequested &&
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
