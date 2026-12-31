using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Runtime;

namespace FsdInteractionChecks;

public sealed class FloorPullGuardTests
{
    private static readonly DateTime Start = DateTime.UnixEpoch;
    private static DateTime At(int ms) => Start.AddMilliseconds(ms);

    [Fact]
    public void HoH37_tiger_for_85ms_does_not_replace_first_pull_on_way_to_chest()
    {
        const ulong kiyofusa = 1073744964, tiger = 1073744963;
        var guard = new FloorPullGuard();
        guard.Observe(ChestSprintStage.Approach, 42, false, false, 0, Start);
        Assert.Equal(PullDecision.Allow, guard.Decide(kiyofusa, Start));
        guard.Prepared(kiyofusa, Start); // 15:27:27.596
        guard.Observe(ChestSprintStage.Approach, 35.7f, false, false, 0, At(349));
        Assert.Equal(PullDecision.KeepFirst, guard.Decide(tiger, At(349)));
        Assert.Equal(kiyofusa, guard.Pending(At(349)));
        Assert.Equal(PullDecision.Allow, guard.Decide(kiyofusa, At(434)));
        Assert.Equal(PullDecision.Allow, guard.Decide(kiyofusa, At(812), engaged:true));
        Assert.Equal(0UL, guard.Pending(At(812)));
    }

    [Fact]
    public void HoH32_overcap_then_next_chest_cannot_prepare_bird_before_the_first_hit()
    {
        var guard = new FloorPullGuard();
        guard.Prepared(1073744668, Start);
        guard.Observe(ChestSprintStage.WaitingReply, 1, true, false, 0, At(1473));
        Assert.Equal(PullDecision.WaitForChest, guard.Decide(1073744669, At(1473)));
        guard.Observe(null, FloorObjectiveKind.OpenVisibleBandedChest, null, At(1540));
        Assert.Equal(PullDecision.WaitForChest, guard.Decide(1073744669, At(1540)));
        guard.Observe(ChestSprintStage.Approach, 38, false, false, 0, At(1555));
        Assert.Equal(PullDecision.WaitForChest, guard.Decide(1073744669, At(1625)));
        Assert.Equal(PullDecision.Allow, guard.Decide(1073744668, At(2441), engaged:true));
        Assert.Equal(PullDecision.Allow, guard.Decide(1073744669, At(3500)));
    }

    [Fact]
    public void HoH34_pending_pull_delays_open_but_a_mimic_is_fought_immediately()
    {
        var guard = new FloorPullGuard();
        guard.Prepared(1073744763, Start);
        guard.Observe(ChestSprintStage.Preparing, 1, false, false, 0, At(1433));
        Assert.False(guard.CanStartChest(At(1433)));
        Assert.Equal(PullDecision.WaitForChest, guard.Decide(1073744763, At(1433)));
        Assert.Equal(PullDecision.Allow, guard.Decide(1073744763, At(1475), engaged:true));
        Assert.True(guard.CanStartChest(At(1476)));
        guard.Observe(null, FloorObjectiveKind.OpenVisibleBandedChest, null, At(1503));
        Assert.Equal(PullDecision.WaitForChest, guard.Decide(1073744763, At(1710)));
        Assert.Equal(PullDecision.Allow, guard.Decide(1073744775, At(1812), engaged:true));
    }

    [Fact]
    public void No_feedback_cannot_deadlock_open_or_latch_a_different_floor()
    {
        var guard = new FloorPullGuard();
        guard.Prepared(1, Start);
        for (int i=1; i<2000; i+=16)
        {
            Assert.Equal(PullDecision.KeepFirst, guard.Decide(2, At(i)));
            Assert.False(guard.CanStartChest(At(i)));
        }
        Assert.Equal(PullDecision.Allow, new FloorPullGuard().Decide(2, At(5)));
        Assert.True(guard.CanStartChest(At(2000)));
        Assert.Equal(PullDecision.Allow, guard.Decide(2, At(2000)));
    }

    [Theory]
    [InlineData("Reapproach")]
    [InlineData("Preparing")]
    [InlineData("WaitingReply")]
    [InlineData("Capacity")]
    [InlineData("Adjusting")]
    [InlineData("Interrupted")]
    public void All_chest_stages_protect_against_new_pulls_but_not_aggro(string name)
    {
        var guard = new FloorPullGuard();
        guard.Observe(Enum.Parse<ChestSprintStage>(name), 46, false, false, 0, Start);
        Assert.Equal(PullDecision.WaitForChest, guard.Decide(42, Start));
        Assert.Equal(PullDecision.Allow, guard.Decide(42, Start, engaged:true));
        guard.Observe(null, FloorObjectiveKind.FinishCombatBeforePassage, null, At(1));
        Assert.Equal(PullDecision.WaitForChest, guard.Decide(42, At(1)));
        guard.Observe(null, FloorObjectiveKind.FinishCombatBeforePassage, null, At(500));
        Assert.Equal(PullDecision.Allow, guard.Decide(42, At(751)));
    }

    [Fact]
    public void Only_a_confirmed_blocker_may_be_pulled_and_never_over_an_inflight_attack()
    {
        var guard = new FloorPullGuard();
        guard.Observe(ChestSprintStage.Interrupted, 1, true, false, 72, Start);
        Assert.Equal(PullDecision.WaitForChest, guard.Decide(71, Start));
        Assert.Equal(PullDecision.Allow, guard.Decide(72, Start));
        guard.Prepared(72, Start);
        guard.Observe(ChestSprintStage.Interrupted, 1, true, false, 73, At(10));
        Assert.Equal(PullDecision.WaitForContact, guard.Decide(73, At(10)));
        Assert.Equal(PullDecision.Allow, guard.Decide(73, At(2000)));
    }

    [Fact]
    public void Approach_may_pull_only_on_a_fresh_distant_leg()
    {
        var guard = new FloorPullGuard();
        foreach (float? distance in new float?[]{null, float.NaN, float.PositiveInfinity, 2f, 16f})
        {
            guard.Observe(ChestSprintStage.Approach, distance, false, false, 0, Start);
            Assert.Equal(PullDecision.WaitForChest, guard.Decide(1, Start));
        }
        guard.Observe(ChestSprintStage.Approach, 34, true, false, 0, Start);
        Assert.Equal(PullDecision.WaitForChest, guard.Decide(1, Start));
        guard.Observe(ChestSprintStage.Approach, 34, false, false, 0, Start);
        Assert.Equal(PullDecision.Allow, guard.Decide(1, Start));
    }

    [Fact]
    public void Production_boundary_waits_without_sending_and_preserves_silver_health_gate()
    {
        var guard = new FloorPullGuard();
        var hp = 0.5f;
        var chest = new FsdChestInteraction(new FsdSettings(), null,
            new FsdChestInteraction.Env { PlayerState = () => (Vector3.Zero,false,hp,true) });
        var native = new RealNativeBoundary(null,null,()=>chest,null,null,null,null,pulls:guard);
        var silver = new ChestInteractionAttempt(new(Vector3.Zero, FloorChestKind.Silver));
        Assert.False(native.CanStartChest(silver));
        hp = 1;
        Assert.True(native.CanStartChest(silver));
        guard.Prepared(42, DateTime.UtcNow);
        foreach (var kind in Enum.GetValues<FloorChestKind>())
        {
            var attempt = new ChestInteractionAttempt(new(Vector3.Zero, kind));
            Assert.False(native.CanStartChest(attempt));
            Assert.Equal(0, attempt.NativeDispatchCount);
        }
        guard.Engaged();
        Assert.True(native.CanStartChest(silver));
        hp = 0.5f;
        Assert.False(native.CanStartChest(silver));
    }
}
