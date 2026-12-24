#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-24.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
namespace DeepDungeon.Fsd.Core;

public static class FloorInitPlanner
{
	public const uint SightPomanderSlotIndex = 1u;

	public const uint StrengthPomanderSlotIndex = 2u;

	public const uint SteelPomanderSlotIndex = 3u;

	public const uint AffluencePomanderSlotIndex = 4u;

	public const uint FlightPomanderSlotIndex = 5u;

	public const uint AlterationPomanderSlotIndex = 6u;

	public const uint PurityPomanderSlotIndex = 7u;

	public const uint FortunePomanderSlotIndex = 8u;

	public const uint SerenityPomanderSlotIndex = 10u;

	public const uint HastePomanderSlotIndex = 11u;

	public const uint IntuitionPomanderSlotIndex = 13u;

	public const uint RaisingPomanderSlotIndex = 14u;

	public static FloorInitDecision Decide(in FloorInitSnapshot snapshot)
	{
		if (!snapshot.CanAttemptPomanderUse)
		{
			return default;
		}
		if (snapshot.SpeedLeveling)
		{
			if (snapshot.SafetyUsable && !snapshot.SafetyActive && DeepDungeonFloorItemUsePolicy.AllowsNextFloorEffect(0u, snapshot.NextFloorIsMob))
			{
				return new FloorInitDecision
				{
					SlotIndex = 0u,
					Reason = "speed safety"
				};
			}
			if (!snapshot.SightUseBlocked && !snapshot.SightActive && snapshot.SightUsable && DeepDungeonFloorItemUsePolicy.AllowsNextFloorEffect(1u, snapshot.NextFloorIsMob))
			{
				return new FloorInitDecision
				{
					SlotIndex = 1u,
					Reason = "speed sight"
				};
			}
		}
		if (snapshot.BandedEnabled && !snapshot.HasOpenedHoardThisFloor && FloorsetHoardDistributionPolicy.AllowsHoardPomander(snapshot.HoardOpportunity) && !snapshot.IntuitionActive && !snapshot.UsedIntuitionThisFloor)
		{
			if (snapshot.IntuitionUsable)
			{
				return new FloorInitDecision
				{
					SlotIndex = 13u,
					Reason = "S1 intuition"
				};
			}
			if (!snapshot.SightUseBlocked && !snapshot.SightActive && snapshot.SightUsable)
			{
				return new FloorInitDecision
				{
					SlotIndex = 1u,
					Reason = "S1 sight"
				};
			}
		}
		if (snapshot.HasCurseStatus && snapshot.PurityUsable)
		{
			return new FloorInitDecision
			{
				SlotIndex = 7u,
				Reason = "auto purity"
			};
		}
		if (snapshot.HasHarmfulFloorEffect && snapshot.SerenityUsable)
		{
			return new FloorInitDecision
			{
				SlotIndex = 10u,
				Reason = "auto serenity"
			};
		}
		if (snapshot.AffluenceUsable && !snapshot.AffluenceActive && DeepDungeonFloorItemUsePolicy.AllowsNextFloorEffect(4u, snapshot.NextFloorIsMob))
		{
			return new FloorInitDecision
			{
				SlotIndex = 4u,
				Reason = "auto affluence"
			};
		}
		if (snapshot.StrengthUsable && !snapshot.HasStrengthStatus)
		{
			return new FloorInitDecision
			{
				SlotIndex = 2u,
				Reason = "auto strength"
			};
		}
		if (snapshot.SteelUsable && !snapshot.HasSteelStatus)
		{
			return new FloorInitDecision
			{
				SlotIndex = 3u,
				Reason = "auto steel"
			};
		}
		if (snapshot.RaisingUsable && !snapshot.RaisingActive)
		{
			return new FloorInitDecision
			{
				SlotIndex = 14u,
				Reason = "auto raising"
			};
		}
		if (snapshot.SpeedLeveling)
		{
			if (snapshot.HasteUsable && !snapshot.HasHasteStatus && DeepDungeonFloorItemUsePolicy.AllowsNextFloorEffect(11u, snapshot.NextFloorIsMob))
			{
				return new FloorInitDecision
				{
					SlotIndex = 11u,
					Reason = "speed haste"
				};
			}
			if (snapshot.FlightUsable && !snapshot.FlightActive && DeepDungeonFloorItemUsePolicy.AllowsNextFloorEffect(5u, snapshot.NextFloorIsMob))
			{
				return new FloorInitDecision
				{
					SlotIndex = 5u,
					Reason = "speed flight"
				};
			}
			if (snapshot.FortuneUsable && !snapshot.FortuneActive && DeepDungeonFloorItemUsePolicy.AllowsNextFloorEffect(8u, snapshot.NextFloorIsMob))
			{
				return new FloorInitDecision
				{
					SlotIndex = 8u,
					Reason = "speed fortune"
				};
			}
		}
		return default;
	}
}
