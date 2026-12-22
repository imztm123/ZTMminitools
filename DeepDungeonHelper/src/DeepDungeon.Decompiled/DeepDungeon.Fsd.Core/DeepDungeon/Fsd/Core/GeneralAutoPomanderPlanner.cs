namespace DeepDungeon.Fsd.Core;

public static class GeneralAutoPomanderPlanner
{
	public static GeneralAutoPomanderDecision Decide(in GeneralAutoPomanderSnapshot snapshot)
	{
		if (!snapshot.CanAttemptPomanderUse)
		{
			return default;
		}
		if (ShouldUseSlot(in snapshot, 7u))
		{
			return new GeneralAutoPomanderDecision
			{
				SlotIndex = 7u,
				Reason = "auto purity"
			};
		}
		if (ShouldUseSlot(in snapshot, 10u))
		{
			return new GeneralAutoPomanderDecision
			{
				SlotIndex = 10u,
				Reason = "auto serenity"
			};
		}
		if (ShouldUseSlot(in snapshot, 4u))
		{
			return new GeneralAutoPomanderDecision
			{
				SlotIndex = 4u,
				Reason = "auto affluence"
			};
		}
		if (ShouldUseSlot(in snapshot, 2u))
		{
			return new GeneralAutoPomanderDecision
			{
				SlotIndex = 2u,
				Reason = "auto strength"
			};
		}
		if (ShouldUseSlot(in snapshot, 3u))
		{
			return new GeneralAutoPomanderDecision
			{
				SlotIndex = 3u,
				Reason = "auto steel"
			};
		}
		if (ShouldUseSlot(in snapshot, 14u))
		{
			return new GeneralAutoPomanderDecision
			{
				SlotIndex = 14u,
				Reason = "auto raising"
			};
		}
		if (ShouldUseSlot(in snapshot, 11u))
		{
			return new GeneralAutoPomanderDecision
			{
				SlotIndex = 11u,
				Reason = "auto haste"
			};
		}
		if (ShouldUseSlot(in snapshot, 5u))
		{
			return new GeneralAutoPomanderDecision
			{
				SlotIndex = 5u,
				Reason = "auto flight"
			};
		}
		if (ShouldUseSlot(in snapshot, 8u))
		{
			return new GeneralAutoPomanderDecision
			{
				SlotIndex = 8u,
				Reason = "auto fortune"
			};
		}
		return default;
	}

	public static bool ShouldUseSlot(in GeneralAutoPomanderSnapshot snapshot, uint slotIndex)
	{
		if (!DeepDungeonFloorItemUsePolicy.AllowsNextFloorEffect(slotIndex, snapshot.NextFloorIsMob))
		{
			return false;
		}
		return slotIndex switch
		{
			7u => snapshot.PurityUsable && snapshot.HasCurseStatus, 
			10u => snapshot.SerenityUsable && snapshot.HasHarmfulFloorEffect, 
			4u => snapshot.AffluenceUsable && !snapshot.AffluenceActive, 
			2u => snapshot.StrengthUsable && (snapshot.AllowStatusOverlap || !snapshot.HasStrengthStatus), 
			3u => snapshot.SteelUsable && (snapshot.AllowStatusOverlap || !snapshot.HasSteelStatus), 
			14u => snapshot.RaisingUsable && !snapshot.RaisingActive, 
			11u => snapshot.HasteUsable && (snapshot.AllowStatusOverlap || !snapshot.HasHasteStatus), 
			5u => snapshot.FlightUsable && !snapshot.FlightActive && snapshot.NextFloorIsMob, 
			8u => snapshot.FortuneUsable && !snapshot.FortuneActive && !snapshot.PassageOpen, 
			_ => false, 
		};
	}
}
