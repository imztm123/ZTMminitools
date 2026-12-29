using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using Xunit;
using Layer = DeepDungeon.Fsd.Dalamud.Runtime.Entry.GripDialogLayer;
using Step = DeepDungeon.Fsd.Dalamud.Runtime.Entry.GripCleanupStep;

namespace FsdInteractionChecks;

public class GripDialogCleanupTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReceiptRequiresFreshQuietTimeAndHandoffCatchesALateVendorPage(bool earlyClose)
    {
        var batch = new GripBatch(new(60, 60), 50, 22);
        var cleanup = new GripDialogCleanup();
        batch.RecordMenuSelection();
        if (!earlyClose)
        {
            Assert.True(batch.BeginConfirmation(50, 22));
            Assert.Equal(Step.Wait, cleanup.PollReceipt(0, 15000, Layer.None, batch.Pending));
            Assert.Equal(Step.Wait, cleanup.PollReceipt(850, 15000, Layer.None, batch.Pending));
        }
        Assert.Equal(GripReceipt.Received, batch.ObserveCount(23, vendorClosed: earlyClose));
        Assert.Equal(Step.Wait, cleanup.PollReceipt(1000, 15000, Layer.None, batch.Pending));
        Assert.Equal(Step.Wait, cleanup.PollReceipt(1499, 15000, Layer.None, batch.Pending));
        Assert.Equal(Step.Return, cleanup.PollReceipt(1500, 15000, Layer.None, batch.Pending));
        Assert.Equal(Step.Inspect, cleanup.PollHandoff(2100, 1500, 26500, Layer.Menu));
        Assert.True(cleanup.TryDispatch(Layer.Menu, 2100, out _));
        Assert.Equal(Step.Wait, cleanup.PollHandoff(2200, 1500, 26500, Layer.Talk));
        Assert.Equal(Step.Inspect, cleanup.PollHandoff(2600, 1500, 26500, Layer.Talk));
        Assert.True(cleanup.TryDispatch(Layer.Talk, 2600, out _));
        Assert.Equal(Step.Wait, cleanup.PollHandoff(2700, 1500, 26500, Layer.None));
        Assert.Equal(Step.Return, cleanup.PollHandoff(3200, 1500, 26500, Layer.None));
        Assert.Equal(1, batch.Received);
        Assert.Equal(0, batch.Remaining(50));
        Assert.False(batch.BeginConfirmation(50, 23));
    }

    [Fact]
    public void LateDialogCannotAuthorizePromptForeignWindowOrFreshDispatchBudget()
    {
        var cleanup = new GripDialogCleanup();
        Assert.Equal(Step.Wait, cleanup.PollHandoff(1000, 0, 25000, Layer.Prompt));
        Assert.Equal(Step.Wait, cleanup.PollHandoff(1500, 0, 25000, Layer.Blocked));
        Assert.Equal(Step.Inspect, cleanup.PollHandoff(1600, 0, 25000, Layer.EventTalk));
        for (int i = 0; i < 3; i++) Assert.True(cleanup.TryDispatch(Layer.EventTalk, 1600 + i * 500, out _));
        Assert.False(cleanup.TryDispatch(Layer.Talk, 3100, out _));
        Assert.Equal(Step.Wait, cleanup.PollHandoff(6000, 0, 25000, Layer.Menu));
        Assert.Equal(Step.Fail, cleanup.PollHandoff(25000, 0, 25000, Layer.Menu));
    }

    [Fact]
    public void HandoffRequiresTheSameLiveVendorAndMatchingSpeakerInRange()
    {
        const uint vendor = 1017338;
        Assert.True(GripRecovery.SameVendor(17, 17, vendor, vendor, 3, "Vendor", "Vendor"));
        Assert.False(GripRecovery.SameVendor(0, 0, vendor, vendor, 3, "Vendor", "Vendor"));
        Assert.False(GripRecovery.SameVendor(17, 18, vendor, vendor, 3, "Vendor", "Vendor"));
        Assert.False(GripRecovery.SameVendor(17, 17, vendor, vendor + 1, 3, "Vendor", "Vendor"));
        Assert.False(GripRecovery.SameVendor(17, 17, vendor, vendor, 10, "Vendor", "Vendor"));
        Assert.False(GripRecovery.SameVendor(17, 17, vendor, vendor, 3, "Vendor", "Other"));
    }

    [Fact]
    public void PalaceRestartReportsTheEnterableSaveWithoutInferringOwnership()
    {
        var plan = new FarmingPlan(FarmingMode.DeepProgression, SaveUse.Create, 51, 1, false, false, true, false, false)
            { DungeonId = 1, SummitRush = true };
        SaveSlotSnapshot[] slots = [new(0, false, 111, ""), new(1, false, 200, "", Enterable: false)];
        var reason = DungeonEntryController.NoFreeSlotReason(plan, 51, slots);
        Assert.Contains("111", reason);
        Assert.DoesNotContain("200", reason);
        Assert.DoesNotContain("111", DungeonEntryController.NoFreeSlotReason(plan with { Mode = FarmingMode.Hoard }, 51, slots));
        slots[1] = new(1, false, 121, "");
        Assert.DoesNotContain("111", DungeonEntryController.NoFreeSlotReason(plan, 51, slots));
        slots[0] = slots[0] with { Enterable = false };
        slots[1] = slots[1] with { Enterable = false };
        Assert.DoesNotContain("111", DungeonEntryController.NoFreeSlotReason(plan, 51, slots));
    }

    [Fact]
    public void OverlappingDialogsAreUnwoundFromTheTopOneAtATime()
    {
        var cleanup = new GripDialogCleanup();
        var prompt = GripDialogCleanup.Top(true, true, true, false, false, true);
        Assert.Equal(Layer.Prompt, prompt);
        Assert.Equal(Step.Inspect, cleanup.Poll(0, 6000, prompt));
        Assert.True(cleanup.TryDispatch(prompt, 0, out _));

        var menu = GripDialogCleanup.Top(false, true, true, false, false, true);
        Assert.Equal(Layer.Menu, menu);
        Assert.Equal(Step.Wait, cleanup.Poll(100, 6000, menu));
        Assert.False(cleanup.TryDispatch(menu, 100, out _));
        Assert.True(cleanup.TryDispatch(menu, 500, out _));

        var talk = GripDialogCleanup.Top(false, false, true, false, false, true);
        Assert.Equal(Layer.Talk, talk);
        Assert.True(cleanup.TryDispatch(talk, 1000, out _));
        Assert.Equal(Step.Wait, cleanup.Poll(1300, 6000, Layer.None));
        var last = GripDialogCleanup.Top(false, false, false, true, false, true);
        Assert.Equal(Layer.EventTalk, last);
        Assert.Equal(Step.Inspect, cleanup.Poll(1500, 6000, last));
        Assert.True(cleanup.TryDispatch(last, 1500, out _));
        Assert.Equal(Step.Wait, cleanup.Poll(1600, 6000, Layer.None));
        Assert.Equal(Step.Wait, cleanup.Poll(2099, 6000, Layer.None));
        Assert.Equal(Step.Return, cleanup.Poll(2100, 6000, Layer.None));
    }

    [Fact]
    public void ReadingAnUnreadyWindowDoesNotConsumeRetriesAndEachLayerHasABudget()
    {
        var cleanup = new GripDialogCleanup();
        for (long i = 0; i < 1500; i += 16)
            Assert.Equal(Step.Inspect, cleanup.Poll(i, 6000, Layer.Prompt));
        for (int i = 1; i <= 3; ++i)
        {
            Assert.True(cleanup.TryDispatch(Layer.Prompt, 1000 + i * 500, out int attempt));
            Assert.Equal(i, attempt);
        }
        Assert.False(cleanup.TryDispatch(Layer.Prompt, 3000, out _));
        Assert.True(cleanup.TryDispatch(Layer.Menu, 3000, out int menuAttempt));
        Assert.Equal(1, menuAttempt);
        Assert.True(cleanup.TryDispatch(Layer.Talk, 3500, out _));
        Assert.True(cleanup.TryDispatch(Layer.EventTalk, 4000, out _));
        Assert.True(cleanup.TryDispatch(Layer.Talk, 4500, out _));
        Assert.False(cleanup.TryDispatch(Layer.EventTalk, 5000, out _));
        Assert.Equal(Step.Fail, cleanup.Poll(6000, 6000, Layer.EventTalk));
        cleanup.Reset();
        Assert.True(cleanup.TryDispatch(Layer.Prompt, 6001, out int first));
        Assert.Equal(1, first);
    }

    [Fact]
    public void VendorClosingJustBeforeDeadlineStillGetsTheQuietPeriod()
    {
        var cleanup = new GripDialogCleanup();
        Assert.Equal(Step.Wait, cleanup.Poll(5999, 6000, Layer.None));
        Assert.Equal(Step.Wait, cleanup.Poll(6000, 6000, Layer.None));
        Assert.Equal(Step.Return, cleanup.Poll(6499, 6000, Layer.None));
        cleanup.Reset();
        Assert.Equal(Step.Wait, cleanup.Poll(11999, 12000, Layer.None));
        Assert.Equal(Step.Fail, cleanup.Poll(12001, 12000, Layer.Menu));
    }

    [Fact]
    public void OccupiedWithoutDialogOrForeignWindowDoesNotAuthorizeActionsOrHandoff()
    {
        var cleanup = new GripDialogCleanup();
        Assert.Equal(Layer.Blocked, GripDialogCleanup.Top(true, true, true, true, true, true));
        Assert.Equal(Layer.Blocked, GripDialogCleanup.Top(false, false, false, false, false, true));
        Assert.False(cleanup.TryDispatch(Layer.Blocked, 0, out _));
        Assert.Equal(Step.Wait, cleanup.Poll(0, 6000, Layer.Blocked));
        Assert.Equal(Step.Fail, cleanup.Poll(6000, 6000, Layer.Blocked));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MismatchedCostCanOnlyBeDeclinedOnTheObservedCraftingWindow(bool english)
    {
        var vendor = GripVendor.For(2).Value;
        var wrong = vendor.ExpectedPrompt(english).Replace("10", "100");
        Assert.False(vendor.MatchesPrompt(wrong, english));
        Assert.True(GripDialogCleanup.CanDecline(vendor, english, 23, wrong, 23, wrong));
        Assert.False(GripDialogCleanup.CanDecline(vendor, english, 23, wrong, 24, wrong));
        Assert.False(GripDialogCleanup.CanDecline(vendor, english, 23, wrong, 23, vendor.ExpectedPrompt(english)));
        Assert.False(GripDialogCleanup.CanDecline(vendor, english, 23, null, 23, wrong));
        var foreign = english ? "Delete this save?" : "确定删除存档吗？";
        Assert.False(GripDialogCleanup.CanDecline(vendor, english, 23, foreign, 23, foreign));
        var batch = new GripBatch(new(30, 23), 10, 0);
        batch.RecordMenuSelection();
        Assert.False(GripRecovery.Authorize(batch, 10, 0, vendor.MatchesPrompt(wrong, english), true));
        Assert.False(batch.Pending);
    }

    [Fact]
    public void VendorTalkRequiresTheSpeakerFromTheInteraction()
    {
        Assert.True(GripDialogCleanup.MatchesSpeaker("海贼众的资材负责人", "海贼众的资材负责人"));
        Assert.True(GripDialogCleanup.MatchesSpeaker("Vendor", "vendor"));
        Assert.False(GripDialogCleanup.MatchesSpeaker(null, "Vendor"));
        Assert.False(GripDialogCleanup.MatchesSpeaker("", ""));
        Assert.False(GripDialogCleanup.MatchesSpeaker("Vendor", "AnotherVendor"));
    }

    [Fact]
    public void PostConfirmationTalkDoesNotResubmitOrCountAsAReceipt()
    {
        var batch = new GripBatch(new(99, 99), 10, 146);
        batch.RecordMenuSelection();
        Assert.True(GripRecovery.Authorize(batch, 10, 146, true, true));
        Assert.True(GripDialogCleanup.CanDismissDuringReceipt(Layer.Talk, batch.Pending));
        Assert.True(GripDialogCleanup.CanDismissDuringReceipt(Layer.EventTalk, batch.Pending));
        Assert.False(GripDialogCleanup.CanDismissDuringReceipt(Layer.Menu, batch.Pending));
        Assert.False(GripDialogCleanup.CanDismissDuringReceipt(Layer.Prompt, batch.Pending));
        Assert.Equal(GripReceipt.Waiting, batch.ObserveCount(146));
        Assert.False(GripRecovery.Authorize(batch, 10, 146, true, true));
        Assert.Equal(GripReceipt.Received, batch.ObserveCount(147));
        Assert.True(GripDialogCleanup.CanDismissDuringReceipt(Layer.Menu, batch.Pending));
        Assert.False(GripDialogCleanup.CanDismissDuringReceipt(Layer.Prompt, batch.Pending));
        Assert.Equal(1, batch.Received);
    }
}
