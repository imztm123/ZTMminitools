namespace DeepDungeon.Fsd.Core;

public static class SilverChestOvercapPolicy
{
	// Sheet rows are not inventory indexes. Traverse uses both sheets.
	public static uint NoticeDungeon(uint messageId, uint row) => (messageId, row) switch
	{
		(9208, >= 1 and <= 4) => 2, // DeepDungeonMagicStone
		(9208, 5) => 4,             // Poisonfruit incense
		(10287, >= 1 and <= 3) => 3, // DeepDungeonDemiclone
		(10287, 4 or 5) => 4,        // Mazeroot and Barkbalm
		_ => 0
	};

	// Missing/ambiguous receipts can stop repeated interactions, never authorize a spend.
	public static bool DeferWithoutReceipt(uint dungeon, int capacity, int dispatched,
		bool reopening, bool accepted) => dungeon is 2 or 3 or 4 && capacity == 3 &&
		dispatched >= 2 && !reopening && !accepted;

	public static SilverChestOvercapDecision Decide(int sharedIncenseCount, bool serenityAvailable, bool incenseAllowed)
	{
		if (sharedIncenseCount < 3)
		{
			return SilverChestOvercapDecision.RetryChest;
		}
		if (!(serenityAvailable & incenseAllowed))
		{
			return SilverChestOvercapDecision.SkipChest;
		}
		return SilverChestOvercapDecision.UseSerenityIncense;
	}
}
