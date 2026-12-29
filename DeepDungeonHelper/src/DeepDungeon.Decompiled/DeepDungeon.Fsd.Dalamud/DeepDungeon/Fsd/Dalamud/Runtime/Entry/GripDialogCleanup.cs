#nullable enable
using System;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

// Only the top visible layer can receive an action. Visibility and readiness
// are separate: an unreadable prompt still blocks the menu and Talk underneath.
internal enum GripDialogLayer { None, Blocked, Prompt, Menu, Talk, EventTalk }
internal enum GripCleanupStep { Wait, Inspect, Return, Fail }

internal sealed class GripDialogCleanup
{
    private const int RetryMs = 500;
    private const int MaxAttempts = 3;
    private long? _clearSince;
    private long _nextDispatch;
    internal int PromptAttempts { get; private set; }
    internal int MenuAttempts { get; private set; }
    internal int TalkAttempts { get; private set; }

    internal static GripDialogLayer Top(bool prompt, bool menu, bool talk, bool eventTalk, bool foreign, bool occupied)
        => foreign ? GripDialogLayer.Blocked
         : prompt ? GripDialogLayer.Prompt
         : menu ? GripDialogLayer.Menu
         : talk ? GripDialogLayer.Talk
         : eventTalk ? GripDialogLayer.EventTalk
         : occupied ? GripDialogLayer.Blocked : GripDialogLayer.None;

    internal static bool CanDismissDuringReceipt(GripDialogLayer layer, bool pending)
        => layer is GripDialogLayer.Talk or GripDialogLayer.EventTalk || (layer == GripDialogLayer.Menu && !pending);

    internal static bool MatchesSpeaker(string? vendorSpeaker, string text)
        => !string.IsNullOrEmpty(vendorSpeaker) && string.Equals(vendorSpeaker, text, StringComparison.OrdinalIgnoreCase);

    internal void Reset()
    {
        _clearSince = null;
        _nextDispatch = 0;
        PromptAttempts = MenuAttempts = TalkAttempts = 0;
    }

    // A quiet frame before the item arrives is not evidence the NPC is done.
    internal GripCleanupStep PollReceipt(long now, long deadline, GripDialogLayer layer, bool pending)
    {
        if (pending && layer == GripDialogLayer.None)
        {
            _clearSince = null;
            return GripCleanupStep.Wait;
        }
        return Poll(now, deadline, layer);
    }

    // A late vendor page can reopen after the receipt quiet period, while
    // returning or approaching for another purchase. Never restart the phase
    // timer, renew click budgets, or act on a new Yes/No during this handoff.
    internal GripCleanupStep PollHandoff(long now, long since, long deadline, GripDialogLayer layer)
    {
        var step = Poll(now, deadline, layer);
        if (step != GripCleanupStep.Inspect) return step;
        return now - since is >= 0 and < 6000 && CanDismissDuringReceipt(layer, pending: false)
            ? GripCleanupStep.Inspect : GripCleanupStep.Wait;
    }

    internal GripCleanupStep Poll(long now, long deadline, GripDialogLayer layer)
    {
        if (layer == GripDialogLayer.None)
        {
            // Even when the dialog disappears on the last tick, give it a
            // full quiet interval. Reopening it does not extend the deadline.
            _clearSince ??= now;
            return now - _clearSince >= RetryMs ? GripCleanupStep.Return : GripCleanupStep.Wait;
        }
        _clearSince = null;
        if (now >= deadline) return GripCleanupStep.Fail;
        return layer == GripDialogLayer.Blocked || now < _nextDispatch
            ? GripCleanupStep.Wait : GripCleanupStep.Inspect;
    }

    // Called only after identifying the current vendor window and checking
    // readiness. Failed dispatches count too, but waiting for UI data does not.
    internal bool TryDispatch(GripDialogLayer layer, long now, out int attempt)
    {
        attempt = 0;
        if (now < _nextDispatch) return false;
        switch (layer)
        {
            case GripDialogLayer.Prompt when PromptAttempts < MaxAttempts:
                attempt = ++PromptAttempts;
                break;
            case GripDialogLayer.Menu when MenuAttempts < MaxAttempts:
                attempt = ++MenuAttempts;
                break;
            case GripDialogLayer.Talk or GripDialogLayer.EventTalk when TalkAttempts < MaxAttempts:
                attempt = ++TalkAttempts;
                break;
            default:
                return false;
        }
        _nextDispatch = now + RetryMs;
        return true;
    }

    // A failed cost check can still be declined. Merely caching the text
    // of an unrelated Yes/No (e.g. a save deletion) never grants ownership.
    internal static bool CanDecline(GripVendor vendor, bool english, ushort savedId, string? savedText,
        ushort currentId, string currentText)
    {
        if (savedText == null || savedId != currentId || savedText != currentText) return false;
        string expected = GripVendor.Normalize(vendor.ExpectedPrompt(english));
        int end = expected.IndexOf('?');
        return end > 0 && GripVendor.Normalize(currentText).StartsWith(expected[..(end + 1)], StringComparison.Ordinal);
    }
}
