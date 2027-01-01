#nullable enable
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal readonly record struct FloorWorkPolicy(bool SearchHoard, bool DiscoveryOnly, bool HarvestChests, bool OpenGold, bool OpenSilver, bool OpenBronze, bool AllowBandedOnHarvest = true, int MemberIndex = 0, int MemberCount = 0, bool TreasureLeader = false)
{
    // Incidental hoards never enable Intuition, probing or a hunt for hidden points.
    internal bool CollectRevealed { get; init; }
    internal bool ResumeGold { get; init; }

    // Keep the item pipeline active even when hidden-point scouting is off.
    // A positive result survives the buff disappearing before the marker loads.
    internal FloorWorkPolicy WithIntuition(FarmingPlan? plan,bool enabled,FloorKnowledge? floor)
    {
        if (!enabled || plan is not { Mode:FarmingMode.Hoard, TeamMember:false } || DiscoveryOnly)
            return this;
        bool signal=floor is { } f && (f.NativeIntuitionActive || f.HasCurrentFloorIntuitionUse || f.ChatSaysHoard);
        return this with { SearchHoard=signal, CollectRevealed=true, AllowBandedOnHarvest=true };
    }

    internal bool IncludeBanded(bool noSearch, bool pending, bool finished) =>
        !DiscoveryOnly && (CollectRevealed ? !finished :
            (SearchHoard || (HarvestChests && AllowBandedOnHarvest)) && (!noSearch || pending));

    internal bool ScoutForHoard(bool passageOpen, bool blindSearch, bool hasPoints) =>
		TreasureLeader && !passageOpen && blindSearch && !hasPoints;

	internal bool LeaderCanClear(bool acquired, bool passageOpen) =>
        TreasureLeader && acquired && !passageOpen;

    internal bool ClearFirst(bool passageOpen, bool quotaFailed) =>
		MemberCount > 1 && MemberIndex == 0 && !passageOpen && !quotaFailed;
}
