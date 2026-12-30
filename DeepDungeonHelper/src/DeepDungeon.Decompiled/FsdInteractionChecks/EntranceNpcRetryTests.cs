using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using Xunit;

namespace FsdInteractionChecks;

public sealed class EntranceNpcRetryTests
{
    [Theory]
    [InlineData(1u)]
    [InlineData(2u)]
    [InlineData(3u)]
    [InlineData(4u)]
    public void Next_set_walks_through_the_old_arrival_gap_before_interacting(uint area)
    {
        Assert.True(EntranceRoute.TryGet(area, out var route));
        var npc = route.Origin;
        foreach (float x in new[] { 5.41f, 5.45f, 5.49f, 5.5f, 5.55f })
        {
            var s = new EntranceRouteState();
            EntranceStep Step(long t, float distance) =>
                s.Next(t, route, route.Zone, true, false, false, false, false,
                    npc + Vector3.UnitX * distance, npc, false, false);

            Assert.False(NpcInteractionGuard.InteractionRange.HasArrived(npc + Vector3.UnitX*x, npc));
            Step(0, x);
            for (int t = 1200; t <= 3200; t += 125)
            {
                Assert.Equal(EntranceStep.Navigate, Step(t, x));
                Assert.False(s.HandedOff);
            }
            Assert.Equal(EntranceStep.Verify, Step(3400, x - 0.2f));
            Assert.Equal(EntranceStep.Ready, Step(3800, x - 0.2f));
            Assert.True(NpcInteractionGuard.InteractionRange.HasArrived(npc + Vector3.UnitX*(x-0.2f), npc));
            s.Recheck();
            Assert.Equal(EntranceStep.Navigate, Step(4000, x));
        }
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(2u)]
    [InlineData(3u)]
    [InlineData(4u)]
    public void Local_margin_never_shrinks_the_gathering_radius_or_skips_the_stable_wait(uint area)
    {
        Assert.True(EntranceRoute.TryGet(area, out var r));
        var n = r.Origin;
        var peer = n + Vector3.UnitX * 5.45f;
        Assert.True(EntranceRoute.MemberPresent(r.Zone, r.Zone, true, true, peer, n));
        var s = new EntranceRouteState();
        EntranceStep At(long t, Vector3 p, bool ready) =>
            s.Next(t, r, r.Zone, true, false, false, false, false, p, n, true, ready);
        At(0, peer, true);
        Assert.Equal(EntranceStep.Navigate, At(1200, peer, true));
        Assert.Equal(EntranceStep.Verify, At(1400, n, true));
        Assert.Equal(EntranceStep.Gather, At(1800, n, true));
        Assert.Equal(EntranceStep.Gather, At(2400, n, false));
        Assert.Equal(EntranceStep.Gather, At(2500, n, true));
        Assert.Equal(EntranceStep.Gather, At(3149, n, true));
        Assert.Equal(EntranceStep.Ready, At(3150, n, true));

        // Party members who never interact and manual gathering still use Near.
        foreach (bool auto in new[] { false, true })
        {
            var member = new EntranceRouteState();
            EntranceStep Member(long t) => member.Next(t, r, r.Zone, auto, false,
                false, false, false, peer, n, false, false, interacts: !auto);
            Assert.Equal(EntranceStep.Verify, Member(0));
            Assert.Equal(EntranceStep.Ready, Member(400));
        }
    }

    [Fact]
    public void Standing_distance_is_spatial_and_requires_the_same_level()
    {
        var n = Vector3.Zero;
        Assert.True(EntranceRoute.AtInteractionDistance(new(5.4f, 0, 0), n));
        Assert.False(EntranceRoute.AtInteractionDistance(new(5.401f, 0, 0), n));
        Assert.False(EntranceRoute.AtInteractionDistance(new(5.3f, 1.25f, 0), n));
        Assert.False(EntranceRoute.AtInteractionDistance(new(0, 2.51f, 0), n));
        Assert.False(EntranceRoute.AtInteractionDistance(new(float.NaN, 0, 0), n));
        for (int cm = 0; cm <= 600; cm++)
        for (int dy = 0; dy <= 30; dy++)
        {
            Vector3 p = new(cm * .01f, dy * .1f, 0);
            bool canStand = NpcInteractionGuard.InteractionRange.HasArrived(p, n);
            Assert.Equal(canStand && dy <= 25, EntranceRoute.AtInteractionDistance(p, n));
        }
    }

    [Fact]
    public void No_recovery_with_an_open_or_loading_window_save_receipt_or_queue()
    {
        foreach (var ui in Enum.GetValues<EntryUiKind>())
        for (int mask = 0; mask < 32; ++mask)
            Assert.Equal(ui == EntryUiKind.None && mask == 0,
                EntranceNpcRetry.Eligible(ui, (mask & 1) != 0, (mask & 2) != 0,
                    (mask & 4) != 0, (mask & 8) != 0, (mask & 16) != 0));
    }

    [Fact]
    public void Walk_only_once_after_two_unanswered_sends_and_a_full_response_interval()
    {
        var retry = new EntranceNpcRetry();
        retry.Sent(17, 0);
        Assert.False(retry.Begin(17, 1500, 5, true));
        retry.Sent(18, 1500);
        Assert.Equal(1, retry.Attempts);
        retry.Sent(18, 2500);
        Assert.False(retry.Begin(18, 3499, 5, true));
        Assert.False(retry.Begin(18, 3500, 5, false));
        Assert.False(retry.Begin(18, 3500, 2, true));
        Assert.False(retry.Begin(18, 3500, 5.45f, true));
        Assert.False(retry.Begin(17, 3500, 5, true));
        retry.ClearAttempts(); // A late menu interrupts consecutive unanswered sends.
        Assert.False(retry.Begin(18, 3500, 5, true));
        retry.Sent(18, 3600);
        retry.Sent(18, 4600);
        Assert.True(retry.Begin(18, 5600, 5, true));
        Assert.True(retry.Walking);
        retry.Finish();
        Assert.False(retry.Walking);
        retry.Sent(18, 7000);
        retry.Sent(18, 8000);
        Assert.False(retry.Begin(18, 9000, 5, true));
    }
}
