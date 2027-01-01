#nullable enable
using System;
using System.Numerics;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

internal enum EntranceContact { Align, Wait, Interact, SelectionMiss, Walk, Exhausted, FacingMiss }

// An entry can span many ticks. Only a window or queue is evidence of a reply.
// Never retain a pointer, issue multiple walks, or carry a turn across actors.
internal sealed class EntranceNpcRetry
{
    private const long MaxWalkMs = 5000;
    private const float CloseEnough = 2.75f;
    private long _lastSend, _started;
    private float _startDistance;
    private bool _used;
    private float? _approachYaw;
    private Vector3 _approachStart;
    private long? _aimAt;
    private long _nextTurn;
    internal static bool Facing(float? angle) => angle is >=0 and <=40;
    private const int MaxAttempts = 6;
    private const int TurnMs = 200;
    private const int LastReplyMs = 5000;
    internal int TotalAttempts { get; private set; }
    internal ulong Npc { get; private set; }
    internal int Attempts { get; private set; }
    internal bool Walking { get; private set; }

    internal static bool Eligible(EntryUiKind kind, bool queue, bool verifyOnly,
        bool bound, bool saveRequest, bool pending) =>
        kind == EntryUiKind.None && !queue && !verifyOnly && !bound && !saveRequest && !pending;

    internal void ClearAttempts()
    {
        Npc = 0;
        Attempts = TotalAttempts = 0;
        _aimAt = null;
    }

    // A coincident target needs no turn. Keep this independent of camera yaw.
    internal static float? Angle(Vector3 player, Vector3 target, float rotation)
    {
        var delta = target - player;
        if (!float.IsFinite(delta.LengthSquared()) || !float.IsFinite(rotation)) return null;
        if (delta.X * delta.X + delta.Z * delta.Z < .01f) return 0;
        float yaw = MathF.Atan2(delta.X, delta.Z);
        return MathF.Abs(MathF.IEEERemainder(yaw - rotation, 2 * MathF.PI)) * (180 / MathF.PI);
    }

    internal EntranceContact Next(ulong npc, long now, float distance, bool selected, float? angle, bool canWalk, bool? onScreen = null)
    {
        if (npc == 0 || !float.IsFinite(distance) || distance < 0 ||
            distance > NpcInteractionGuard.InteractionRange.StoppingRadius) return EntranceContact.Wait;
        if (npc != Npc)
        {
            ClearAttempts();
            Npc = npc;
        }
        if (Walking) return EntranceContact.Wait;
        if (TotalAttempts >= MaxAttempts)
            return now - _lastSend < LastReplyMs ? EntranceContact.Wait : EntranceContact.Exhausted;
        if (TotalAttempts != 0 && now - _lastSend < InteractionTiming.GetRetryMilliseconds())
            return EntranceContact.Wait;
        if (Begin(npc, now, distance, canWalk)) return EntranceContact.Walk;
        if (_aimAt.HasValue)
        {
            long elapsed = now - _aimAt.Value;
            if (elapsed < TurnMs || now < _nextTurn || (Facing(angle) && onScreen == false && elapsed < NpcViewTarget.TurnBudget))
                return EntranceContact.Wait;
            if (!selected) return EntranceContact.SelectionMiss;
            if (Facing(angle)) return EntranceContact.Interact;
            // Visibility is not character rotation. Re-aim without extending
            // this attempt or charging each framework tick as an interaction.
            if (elapsed >= NpcViewTarget.TurnBudget) return EntranceContact.FacingMiss;
            _nextTurn=now+TurnMs;
            return EntranceContact.Align;
        }
        if (selected && Facing(angle) && onScreen != false) return EntranceContact.Interact;
        _aimAt = now;
        _nextTurn = now+TurnMs;
        return EntranceContact.Align;
    }

    // Charge a failed selection too. Otherwise a denied target change spins forever.
    internal void Sent(ulong npc, long now)
    {
        if (npc == 0) return;
        if (npc != Npc) ClearAttempts();
        Npc = npc;
        Attempts++;
        TotalAttempts++;
        _aimAt = null;
        _lastSend = now;
    }

    internal bool Begin(ulong npc, long now, float distance, bool eligible)
    {
        if (!eligible || _used || Attempts < 2 || npc == 0 || npc != Npc ||
            now - _lastSend < InteractionTiming.GetRetryMilliseconds() ||
            !float.IsFinite(distance) || distance < 0 || distance > NpcInteractionGuard.InteractionRange.StoppingRadius ||
            (distance <= CloseEnough && Attempts < 3)) return false;
        _aimAt = null;
        _approachYaw = null;
        _startDistance = distance;
        _started = now;
        _used = Walking = true;
        return true;
    }

    // The caller owns the mesh operation and cancels it on every terminal result.
    internal string? Advance(long now, ulong npc, Vector3 player, Vector3 target, float yaw,
        in EntranceRoute route, EntranceNavigation navigation, bool groupReady)
    {
        if (!Walking || !groupReady) return "regroup";
        if (npc != Npc || !route.MatchesNpc(route.Npc, target) || !EntranceRoute.Near(player, target))
            return "target-changed";
        float distance = Vector3.Distance(player, target);
        if (now - _started >= MaxWalkMs) return "timeout";
        if (_startDistance <= CloseEnough)
        {
            // Already near the NPC, possibly on the wrong side of a counter.
            // Aim for the front. If already there, try a different bearing once.
            if (!_approachYaw.HasValue)
            {
                float facing = float.IsFinite(yaw) ? yaw : route.Facing;
                _approachStart = player;
                _approachYaw = Vector3.Distance(player, route.ApproachPoint(target, facing)) <= .5f
                    ? facing + MathF.PI / 3 : facing;
            }
            yaw = _approachYaw.Value;
            var goal = navigation.Target ?? route.ApproachPoint(target, yaw);
            // Palace incident: 2.676 m from the NPC. A .65 m tolerance on the
            // 1.9 m approach point allowed a 13 cm shuffle to end the walk.
            if (Vector3.Distance(player, goal) <= .30f &&
                (Vector3.Distance(player, _approachStart) >= .4f ||
                 Vector3.Distance(player, route.ApproachPoint(target, yaw)) <= .1f))
                return "repositioned";
        }
        else if (distance <= CloseEnough || _startDistance - distance >= 0.8f) return "closer";
        return navigation.Tick(now, route, player, target, yaw) == EntrancePath.Failed ? navigation.Reason : null;
    }

    internal void Finish()
    {
        Walking = false;
        Attempts = 0;
        _aimAt = null;
        // Retain the total until a response or object change, even on mesh failure.
    }
}
