#nullable enable
using System;
using System.Text.Json;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;
using Xunit;

namespace FsdInteractionChecks;

public sealed class SavedClimbTests
{
    private static readonly FarmingEntryFacts Outside = new(true, false, 0, 0);
    private static SaveSlotSnapshot Save(int slot, int floor, bool enterable = true, string identity = "player") =>
        new(slot, false, floor, $"Floor {floor}", identity, enterable) { RowFingerprint = new string('A', 64) };

    private static FsdSettings Settings(uint dungeon, bool rush = false) => new()
    {
        Farming = new() { Mode = FarmingMode.DeepProgression, DungeonId = dungeon, SummitRush = rush,
            DeepProgressionEmergencyTakeoverEnabled = true }
    };

    private static FarmingSession Start(FsdSettings cfg, int floor, int slot = -1, bool inside = false)
    {
        var facts = inside ? new FarmingEntryFacts(true, true, cfg.Farming.DungeonId, floor) : Outside;
        Assert.True(SavedClimbPolicy.TryCreate(cfg, floor, slot, facts, 12, 31, false, out var session, out var error), error);
        return session!;
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    [InlineData(3, true)]
    [InlineData(4, false)]
    [InlineData(4, true)]
    public void EverySetAdvancesToTheSummitWithoutRestartingOrDeleting(uint dungeon, bool rush)
    {
        int top = dungeon == 1 ? 200 : 100;
        var cfg = Settings(dungeon, rush);
        var prefs = cfg.Farming.GetPreferences(cfg);
        prefs.Cycles = 7;
        prefs.Infinite = true;
        for (int first = 1; first < top; first += 10)
        {
            var session = Start(cfg, first);
            var plan = session.Plan;
            Assert.True(plan.ValidSavedClimb());
            Assert.Equal(first, plan.StartFloor);
            Assert.Equal(rush ? 6 : 4, StrategyBook.ModeKey(plan.Mode, plan.IsTeam, plan.SummitRush));
            Assert.Equal(dungeon != 1, plan.OpenSilver);
            Assert.False(plan.EmergencyTakeover);
            Assert.False(plan.StopsForTerminalReview);
            Assert.False(plan.ReusesSave);
            Assert.False(session.BindCreatedSave(1));
            Assert.Throws<InvalidOperationException>(() => session.ConfirmOwnedSaveDeleted());
            for (int floor = first; floor < top; floor += 10)
            {
                Assert.Equal(floor, session.NextFloor);
                Assert.Equal(FarmingEntryAction.Enter, session.DecideEntry(Outside, dungeon).Action);
                var source = session.PrepareSource();
                // The second slot can be completed or independently reach the same floor later.
                var other = floor == first ? Save(1, top, false) : Save(1, floor);
                Assert.True(source.Observe([Save(0, floor), other], out var row, out var error), error);
                Assert.False(session.AcceptClimbSlot(1));
                Assert.True(session.AcceptClimbSlot(row.Index));
                Assert.Equal(0, session.OwnedSlot);
                Assert.Equal(FarmingEntryAction.Conflict,
                    session.DecideEntry(new(true, true, dungeon, floor), dungeon).Action);
                var result = new FarmingAttemptResult(floor, true, false, false, false);
                Assert.False(FarmingSessionPolicy.ReachedStopBoundary(plan, result));
                var decision = FarmingSessionPolicy.Decide(plan, result);
                Assert.False(decision.DeleteOwnedSave || decision.RecoverFailure);
                Assert.Empty(decision.Error);
                Assert.Equal(floor == top - 9, decision.CountCycle);
                session.CompleteAttempt(result, decision, 0);
            }
        }
        Assert.True(cfg.Farming.DeepProgressionEmergencyTakeoverEnabled);
        Assert.Equal(7, prefs.Cycles);
        Assert.True(prefs.Infinite);
    }

    [Fact]
    public void InDutyClimbUsesTheCurrentSetOnlyForInitialAttach()
    {
        var session = Start(Settings(1), 116, inside: true);
        Assert.Equal(111, session.NextFloor);
        Assert.Equal(FarmingEntryAction.Attach, session.DecideEntry(new(true, true, 1, 116), 1).Action);
        Assert.Equal(FarmingEntryAction.Wait, session.DecideEntry(new(false, true, 1, 116), 1).Action);
        Assert.Equal(FarmingEntryAction.Conflict, session.DecideEntry(Outside, 1).Action);
        Assert.Equal(FarmingEntryAction.Conflict, session.DecideEntry(new(true, true, 1, 121), 1).Action);
        Assert.Equal(FarmingEntryAction.Conflict, session.DecideEntry(new(true, true, 3, 116), 1).Action);
        using var scenario = new FarmingScenario(session);
        Assert.True(scenario.ShouldLoop);
        var clear = new FarmingAttemptResult(111, true, false, false, false);
        session.CompleteAttempt(clear, FarmingSessionPolicy.Decide(session.Plan, clear), 0);
        Assert.Equal(121, session.NextFloor);
        Assert.Equal(FarmingEntryAction.Conflict, session.DecideEntry(new(true, true, 1, 121), 1).Action);
        Assert.Equal(FarmingEntryAction.Enter, session.DecideEntry(Outside, 1).Action);
        Assert.True(session.PrepareSource().Observe([Save(0, 200, false), Save(1, 121)], out _, out _));
        Assert.True(session.AcceptClimbSlot(1));
        Assert.True(EmergencyTakeoverPolicy.TryCreatePlan(1, 116, true, false, false, out var emergency, out _));
        Assert.True(FarmingSessionPolicy.ReachedStopBoundary(emergency!, clear));
        using var oneSet = new FarmingScenario(new FarmingSession(emergency!));
        Assert.False(oneSet.ShouldLoop);
    }

    [Fact]
    public void TwoMatchingSavesRequireExplicitChoiceAndChangesNeverFallBack()
    {
        var cfg = Settings(1);
        var both = new[] { Save(0, 111), Save(1, 111) };
        Assert.False(Start(cfg, 111).PrepareSource().Observe(both, out _, out _));
        var session = Start(cfg, 111, 1);
        Assert.True(session.PrepareSource().Observe(both, out var chosen, out _));
        Assert.Equal(1, chosen.Index);
        Assert.False(session.Source.Observe([both[0], chosen with { RowFingerprint = new string('B', 64) }], out _, out _));
        Assert.True(session.AcceptClimbSlot(1));
        var next = session.PrepareSource(121);
        Assert.False(next.Observe([Save(0, 121), Save(1, 111)], out _, out _));
        Assert.False(next.Observe([Save(0, 121), Save(1, 121, false)], out _, out _));
        Assert.False(next.Observe([Save(0, 121), Save(1, 121, true, "other")], out _, out _));
        Assert.False(next.Observe([Save(1, 121)], out _, out _));
        Assert.False(next.Observe([Save(1, 121), Save(1, 121)], out _, out _));
        Assert.False(next.Observe([Save(0, 121), new(1, true, 0, "empty")], out _, out _));
        Assert.True(next.Observe([Save(1, 121), Save(0, 121)], out chosen, out _));
        Assert.Equal(1, chosen.Index);
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    public void FailureAbortAndUnknownOutcomeAreNonDestructive(bool clear, bool failed, bool aborted)
    {
        var session = Start(Settings(3), 91);
        var result = new FarmingAttemptResult(91, clear, failed, false, aborted);
        var decision = FarmingSessionPolicy.Decide(session.Plan, result);
        Assert.False(decision.CountCycle || decision.DeleteOwnedSave || decision.RecoverFailure);
        Assert.NotEmpty(decision.Error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PauseAfterInDutyTakeoverPinsTheNextRowAndRetainsCharacter(bool rush)
    {
        var cfg = Settings(1, rush);
        var session = Start(cfg, 116, inside: true);
        var slots = new[] { Save(0, 121), Save(1, 200, false) };
        Assert.True(session.PrepareSource(121).Observe(slots, out var pinned, out _));
        var restored = JsonSerializer.Deserialize<FarmingPlan>(JsonSerializer.Serialize(session.Plan))!;
        Assert.True(restored.ValidSavedClimb());
        Assert.True(ProgressionPauseResumePolicy.Validate(restored, cfg).IsCompatible);
        var resumed = new FarmingSession(restored);
        resumed.RestoreCheckpoint(pinned, 0, 12, () => null, _ => { });
        var binding = resumed.PrepareSource();
        Assert.False(binding.Observe([slots[0] with { RowFingerprint = new string('B', 64) }, slots[1]], out _, out _));
        Assert.True(binding.Observe(slots, out _, out _));
        Assert.True(resumed.AcceptClimbSlot(0));
        resumed.MarkResumed();
        Assert.Equal(12UL, resumed.ResumeCharacter);
        Assert.Equal(121, resumed.NextFloor);
        cfg.Farming.SummitRush = !rush;
        Assert.False(ProgressionPauseResumePolicy.Validate(restored, cfg).IsCompatible);
    }

    [Fact]
    public void GuardInvalidRequestsAndKeepOrdinaryModesSeparate()
    {
        var cfg = Settings(1);
        foreach (int f in new[] { -1, 0, 2, 10, 116, 200, 201 })
            Assert.False(SavedClimbPolicy.TryCreate(cfg, f, -1, Outside, 12, 31, false, out _, out _));
        Assert.False(SavedClimbPolicy.TryCreate(cfg, 111, 2, Outside, 12, 31, false, out _, out _));
        Assert.False(SavedClimbPolicy.TryCreate(cfg, 111, 1, Outside, 12, 25, false, out _, out _));
        Assert.False(SavedClimbPolicy.TryCreate(cfg, 111, 1, Outside, 12, 31, true, out _, out _));
        Assert.False(SavedClimbPolicy.TryCreate(cfg, 111, 1, Outside, 0, 31, false, out _, out _));
        Assert.False(SavedClimbPolicy.TryCreate(cfg, 111, 1, new(true, true, 2, 11), 12, 31, false, out _, out _));
        Assert.False(SavedClimbPolicy.TryCreate(Settings(4), 111, 1, Outside, 12, 31, false, out _, out _));
        Assert.True(SavedClimbPolicy.TryCreate(Settings(3), 99, -1, new(true, true, 3, 99), 12, 25, false, out var eo, out _));
        Assert.Equal(91, eo!.NextFloor);
        cfg.Farming.TeamEnabled = true;
        Assert.False(SavedClimbPolicy.TryCreate(cfg, 111, 1, Outside, 12, 31, false, out _, out _));
        Assert.False(FarmingPlan.TryCreate(FarmingMode.DeepProgression, SaveUse.SavedClimb, 1, 1,
            false, false, true, false, false, out _, out _, 1));
        Assert.True(FarmingPlan.TryCreateForRun(FarmingMode.DeepProgression, SaveUse.Create, 51, 3, true,
            false, true, false, false, out var normal, out _, 1, true));
        var failure = FarmingSessionPolicy.Decide(normal!, new(51, false, true, false, false));
        Assert.True(failure.RecoverFailure && failure.DeleteOwnedSave);
    }
}
