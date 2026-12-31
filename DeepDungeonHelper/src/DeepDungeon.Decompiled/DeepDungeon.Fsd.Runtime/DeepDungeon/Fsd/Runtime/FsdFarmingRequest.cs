#nullable enable
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Runtime;

public sealed record FsdFarmingRequest(FarmingMode Mode, SaveUse SaveUse, int StartFloor, int Cycles, bool Infinite, FarmingTargets Targets, FsdStartRequest? Checkpoint = null, uint DungeonId = 4u)
{
	public bool SummitRush { get; init; }
    public TargetHoard? Target { get; init; }
	public FixedPartyOptions FixedParty { get; init; } = FixedPartyOptions.Disabled;
}
