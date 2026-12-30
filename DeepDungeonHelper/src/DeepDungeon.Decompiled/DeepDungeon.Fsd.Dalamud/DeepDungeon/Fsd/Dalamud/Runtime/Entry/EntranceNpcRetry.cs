#nullable enable
using System.Numerics;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

// Native interaction only confirms dispatch. Count consecutive sends to the same
// actor while no window, selection or queue has been seen. One walk per entry.
internal sealed class EntranceNpcRetry
{
    private const long MaxWalkMs = 5000;
    private const float CloseEnough = 2.75f;
    private long _lastSend, _started;
    private float _startDistance;
    private bool _used;
    internal ulong Npc { get; private set; }
    internal int Attempts { get; private set; }
    internal bool Walking { get; private set; }

    internal static bool Eligible(EntryUiKind kind, bool queue, bool verifyOnly,
        bool bound, bool saveRequest, bool pending) =>
        kind == EntryUiKind.None && !queue && !verifyOnly && !bound && !saveRequest && !pending;

    internal void ClearAttempts()
    {
        Npc = 0;
        Attempts = 0;
    }

    internal void Sent(ulong npc, long now)
    {
        if (npc == 0) return;
        Attempts = npc == Npc ? Attempts + 1 : 1;
        Npc = npc;
        _lastSend = now;
    }

    internal bool Begin(ulong npc, long now, float distance, bool eligible)
    {
        if (!eligible || _used || Attempts < 2 || npc == 0 || npc != Npc ||
            now - _lastSend < InteractionTiming.GetRetryMilliseconds() ||
            !float.IsFinite(distance) || distance <= CloseEnough ||
            distance > NpcInteractionGuard.InteractionRange.StoppingRadius) return false;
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
        if (distance <= CloseEnough || _startDistance - distance >= 0.8f) return "closer";
        if (now - _started >= MaxWalkMs) return "timeout";
        return navigation.Tick(now, route, player, target, yaw) == EntrancePath.Failed ? navigation.Reason : null;
    }

    internal void Finish()
    {
        Walking = false;
        ClearAttempts();
    }
}
