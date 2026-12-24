#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-24.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
namespace DeepDungeon.Fsd.Core;

public readonly record struct FloorInitSnapshot
{
	public bool CanAttemptPomanderUse { get; init; }

	public bool BandedEnabled { get; init; }

	public bool HasOpenedHoardThisFloor { get; init; }

	public FloorsetHoardOpportunity HoardOpportunity { get; init; }

	public bool IntuitionActive { get; init; }

	public bool UsedIntuitionThisFloor { get; init; }

	public bool SightUseBlocked { get; init; }

	public bool IntuitionUsable { get; init; }

	public bool SightUsable { get; init; }

	public bool SightActive { get; init; }

	public bool AffluenceUsable { get; init; }

	public bool StrengthUsable { get; init; }

	public bool SteelUsable { get; init; }

	public bool PurityUsable { get; init; }

	public bool SerenityUsable { get; init; }

	public bool RaisingUsable { get; init; }

	public bool AffluenceActive { get; init; }

	public bool RaisingActive { get; init; }

	public bool HasStrengthStatus { get; init; }

	public bool HasSteelStatus { get; init; }

	public bool HasCurseStatus { get; init; }

	public bool HasHarmfulFloorEffect { get; init; }

	public bool NextFloorIsMob { get; init; }

	public bool SpeedLeveling { get; init; }

	public bool SafetyUsable { get; init; }

	public bool SafetyActive { get; init; }

	public bool FlightUsable { get; init; }

	public bool FortuneUsable { get; init; }

	public bool HasteUsable { get; init; }

	public bool FlightActive { get; init; }

	public bool FortuneActive { get; init; }

	public bool HasHasteStatus { get; init; }
}
