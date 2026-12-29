#nullable enable
using System;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Dalamud.Utilities;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal interface IRewardWalk
{
    bool Active { get; }
    bool Manual { get; }
    bool TryStart(TerminalTarget target, Vector3 player, int attempt, out Vector3 point, out string reason);
    void Refresh();
    void Stop();
}

// Only the final reward object can authorize a step. A terrain probe does
// not grant arrival, permission to interact, or permission to leave the duty.
internal sealed class TerminalRewardWalk(RunContext ctx) : IRewardWalk
{
    private DirectMovementController? _move;
    private TerminalTarget _target;
    private Vector3 _start, _end;
    private long _until;
    public bool Active => _move != null;
    public bool Manual { get; private set; }

    internal static bool IsReward(in TerminalTarget target) =>
        (target.Leg == TerminalLeg.Altar && ResultAltarPolicy.TryGet(target.DungeonId, target.Floor, out var profile)
            && target.BaseId == profile.BaseId) ||
        (target.Leg == TerminalLeg.PotdReward && Potd200RewardPolicy.IsTerminal(target.DungeonId, target.Floor)
            && Potd200RewardPolicy.TryGet(target.BaseId, out var reward) && target.ItemId == reward.ItemId);

    internal static bool TryPoint(Vector3 player, Vector3 actor, int attempt, Func<Vector3, Vector3?> ground,
        Func<Vector3, Vector3, bool> clear, out Vector3 result)
    {
        result = default;
        if (!CombatPositionPolicy.IsFinite(player) || !CombatPositionPolicy.IsFinite(actor)) return false;
        Vector3 direction = actor - player;
        float height = Math.Abs(direction.Y);
        direction.Y = 0;
        float length = direction.Length();
        // A high platform directly overhead is not a walking target.
        if (height > .55f * length + .5f) return false;
        direction = length < .1f ? Vector3.UnitZ : direction / length;
        var side = new Vector3(-direction.Z, 0, direction.X);
        float sign = (attempt & 1) == 0 ? 1 : -1;
        // The final stride may need to change the interaction angle even
        // after a failed native range test at less than two metres.
        bool close = length <= 2.05f;
        float stride = close ? .95f : Math.Min(3f, length - 1.3f);
        for (int i = 0; i < 6; ++i)
        {
            float scale = i < 3 ? 1f : .65f;
            float lateral = i % 3 == 0 ? 0 : (i % 3 == 1 ? sign : -sign);
            Vector3 heading = close ? side * (lateral == 0 ? sign : lateral) + direction * .2f
                : direction + side * (.55f * lateral);
            var seed = player + Vector3.Normalize(heading) * (stride * scale);
            var projected = ground(seed);
            if (projected is not Vector3 dest || !CombatPositionPolicy.IsFinite(dest) ||
                MathF.Abs(dest.Y-player.Y) > .55f * stride * scale ||
                DirectDistance(dest,seed) > .15f || DirectDistance(dest,player) < .55f ||
                (!close && DirectDistance(dest,actor) >= length - .25f) || !clear(player,dest)) continue;
            result = dest;
            return true;
        }
        return false;
    }

    private static float DirectDistance(Vector3 a, Vector3 b) =>
        Vector2.Distance(new(a.X,a.Z),new(b.X,b.Z));

    private static Vector3? Ground(Vector3 point) =>
        DirectMovementCollision.Floor(point, out var floor, 1.7f, 1.7f) ? floor : null;

    private static bool Clear(Vector3 from, Vector3 to)
    {
        // WalkConnector samples feet and both edges every 15 cm. Also
        // check the torso and head, rejecting unknown collision data.
        var lift = Vector3.UnitY * .85f;
        return CombatPositionNavigation.SightBetween(from+lift,to+lift,out _, .22f) == CombatSight.Clear &&
            CombatPositionNavigation.Sight(from,to,0,out _) == CombatSight.Clear &&
            DirectMovementCollision.WalkConnector(from,to,.35f);
    }

    private bool Allowed()
    {
        if (ctx.StatusIsError || ctx.Token.IsCancellationRequested || ctx.DutyFailureObserved ||
            ctx.TerminalRewardVerified || !ctx.Duty.IsInDuty || ctx.Duty.IsTransitioning ||
            ctx.Duty.StateReadFailed || DutyState.IsClientTransitioning ||
            ctx.Duty.DungeonId != _target.DungeonId || ctx.Duty.Floor != _target.Floor ||
            CombatPositionNavigation.HasYOffset(CombatPositionNavigation.CurrentYOffset) ||
            MechanicExecutionState.MovementBlocked ||
            Service.LocalPlayer is not { IsDead: false, IsCasting: false } ||
            Service.Condition[ConditionFlag.InCombat] || Service.Condition[ConditionFlag.Jumping] ||
            Service.Condition[ConditionFlag.Jumping61] || Service.Condition[ConditionFlag.OccupiedInEvent] ||
            Service.Condition[ConditionFlag.OccupiedInQuestEvent] || Service.Condition[ConditionFlag.OccupiedInCutSceneEvent])
            return false;
        var obj = Service.GameObjects.SearchById(_target.ObjectId);
        return obj is { IsTargetable: true } && obj.BaseId == _target.BaseId &&
            obj.GameObjectId == _target.ObjectId && _target.Position is Vector3 actor &&
            Vector3.DistanceSquared(actor,obj.Position) < .25f;
    }

    public bool TryStart(TerminalTarget target, Vector3 player, int attempt, out Vector3 point, out string reason)
    {
        reason = "unsafe-state";
        point = default;
        if (Manual || Active || !IsReward(target) || target.Targetable != true || target.ObjectId == 0 ||
            target.Position is not Vector3 actor || DirectMovementController.ActiveOwner != null) return false;
        _target = target;
        try
        {
            if (!Allowed()) return false;
            reason = "no-continuous-ground";
            if (!TryPoint(player,actor,attempt,Ground,Clear,out point)) return false;
            _start = player;
            _end = point;
            _until = Environment.TickCount64 + 1800;
            _move = new DirectMovementController("DDH reward step")
            {
                Precision = .12f, CancelOnManualInput = true, ClampFinalStep = true,
                InputScale = .6f, DesiredPosition = point
            };
            _move.Enabled = true;
            reason = "verified-step";
            return true;
        }
        catch (Exception e) { reason = e.GetType().Name; Stop(); return false; }
    }

    public void Refresh()
    {
        if (_move == null) return;
        try
        {
            if (_move.WasCancelledByUser || !_move.Enabled || Environment.TickCount64 >= _until ||
                !Allowed() || Service.LocalPlayer is not { } player ||
                DirectDistance(player.Position,_end) < .18f || !InCorridor(_start,_end,player.Position))
            {
                Stop();
                return;
            }
            _move.Refresh();
        }
        catch (Exception) { Stop(); }
    }

    internal static bool InCorridor(Vector3 from, Vector3 to, Vector3 p)
    {
        var segment = to - from;
        float t = Vector3.Dot(p - from,segment) / segment.LengthSquared();
        return t >= -.05f && t <= 1 && Vector3.DistanceSquared(p,from+t*segment) <= .35f*.35f;
    }

    public void Stop()
    {
        if (_move == null) return;
        Manual |= _move.WasCancelledByUser;
        _move.Dispose();
        _move = null;
    }
}
