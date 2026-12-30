using System.Text.Json;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public class GripExchangeTests
{
	[Theory]
	[InlineData(99,99,50,4,59,59)]
	[InlineData(99,80,50,3,69,50)]
	[InlineData(75,65,50,1,65,55)]
	[InlineData(60,60,50,1,50,50)]
	[InlineData(59,61,50,0,59,61)]
	[InlineData(61,59,50,0,61,59)]
	[InlineData(99,49,50,0,99,49)]
	[InlineData(99,99,89,1,89,89)]
	[InlineData(99,99,90,0,99,99)]
	[InlineData(10,10,0,1,0,0)]
	[InlineData(99,99,0,9,9,9)]
	[InlineData(255,99,0,0,255,99)]
	public void BothStatsKeepReserve(int weapon, int armor, int floor, int expected, int w, int a)
	{
		var levels = new GripLevels(weapon, armor);
		Assert.Equal(expected, levels.Available(floor));
		Assert.Equal(new GripLevels(w,a), levels.After(expected));
	}

	[Theory]
	[InlineData(1,1017338,2,23165,"聚魔柄")]
	[InlineData(2,1025848,2,23166,"天之聚魔柄")]
	[InlineData(3,1044503,2,38943,"正统聚魔柄")]
	[InlineData(4,1054944,3,47098,"光耀聚魔柄")]
	public void MenuAndCostMustBothMatch(int dungeon, int npc, int index, int item, string name)
	{
		var v = GripVendor.For((uint)dungeon).Value;
		Assert.Equal(new GripVendor((uint)npc, index, (uint)item, name), v);
		string[] labels = ["道具交换","将聚魔装备带出迷宫","听取说明","听取说明","取消"];
		Assert.False(v.MatchesMenu(labels));
		labels[index] = $"制作“{name}”";
		Assert.True(v.MatchesMenu(labels));
		Assert.False(v.MatchesMenu(labels[..index]));
		labels[0] = labels[index];
		Assert.False(v.MatchesMenu(labels));
		labels[index] = "听取说明";
        // The recipe is now unique at index zero. Never click the old catalog hint.
        Assert.Equal(0,v.FindMenuIndex(labels));
        labels[0]="制作其他聚魔柄";
		Assert.False(v.MatchesMenu(labels));
		string prompt = $"确定要制作“{name}”吗？\n※“聚魔装备（武器·盾）”和“聚魔装备（防具）”的强化值都会减少10。";
		Assert.True(v.MatchesPrompt(prompt));
		Assert.False(v.MatchesPrompt(prompt.Replace("10", "100")));
		Assert.False(v.MatchesPrompt(prompt.Replace(name, "其他聚魔柄")));
		Assert.False(v.MatchesPrompt("确定删除这份存档吗？"));
	}

	[Fact]
	public void ReceiptRequiredForEachSeparateConfirmation()
	{
		var batch = new GripBatch(new(99,99), 50, 7);
		for (int i = 0; i < 4; ++i)
		{
			Assert.Equal(4 - i, batch.Remaining(50));
			Assert.True(batch.BeginConfirmation(50, 7 + i));
			Assert.False(batch.BeginConfirmation(50, 7 + i));
			Assert.Equal(GripReceipt.Waiting, batch.ObserveCount(7 + i));
			Assert.Equal(i, batch.Received);
			Assert.Equal(GripReceipt.Received, batch.ObserveCount(8 + i));
			Assert.Equal(GripReceipt.Waiting, batch.ObserveCount(8 + i));
		}
		Assert.Equal(new GripLevels(59,59), batch.Levels);
		Assert.False(batch.BeginConfirmation(50, 11));
		Assert.False(batch.BeginConfirmation(0, 11));
	}

	[Fact]
	public void PotdEarlyReceiptUsesOneBudgetUnitAndContinuesUntilReserve()
	{
		var batch = new GripBatch(new(99, 99), 10, 137);
		for (int i = 0; i < 8; i++)
		{
			batch.RecordMenuSelection();
			Assert.Equal(GripReceipt.Waiting, batch.ObserveCount(137 + i, vendorClosed: true));
			Assert.Equal(GripReceipt.Received, batch.ObserveCount(138 + i, vendorClosed: true));
			Assert.Equal(GripReceipt.Waiting, batch.ObserveCount(138 + i, vendorClosed: true));
			Assert.Equal(i + 1, batch.Received);
			Assert.Equal(7 - i, batch.Remaining(10));
			Assert.False(batch.Pending);
		}
		Assert.Equal(new GripLevels(19,19), batch.Levels);
		Assert.False(batch.BeginConfirmation(10, 145));
	}

	[Fact]
	public void EarlyReceiptRequiresOneVerifiedMenuCloseAndExactlyOneItem()
	{
		var batch = new GripBatch(new(99,99), 10, 137);
		Assert.Equal(GripReceipt.Unexpected, batch.ObserveCount(138, vendorClosed: true));
		batch.RecordMenuSelection();
		Assert.Equal(GripReceipt.Unexpected, batch.ObserveCount(138, vendorClosed: false));
		Assert.Equal(GripReceipt.Unexpected, batch.ObserveCount(139, vendorClosed: true));
		Assert.Equal(GripReceipt.Unexpected, batch.ObserveCount(136, vendorClosed: true));
		Assert.Equal(0, batch.Received);
		Assert.Equal(GripReceipt.Received, batch.ObserveCount(138, vendorClosed: true));
		Assert.Equal(GripReceipt.Unexpected, batch.ObserveCount(139, vendorClosed: true));
		Assert.Equal(0, batch.Remaining(80));
		Assert.Equal(1, batch.Received);
	}

	[Fact]
	public void NormalReceiptConsumesTheSameMenuSelection()
	{
		var batch = new GripBatch(new(99, 99), 10, 137);
		batch.RecordMenuSelection();
		Assert.True(batch.BeginConfirmation(10, 137));
		Assert.Equal(GripReceipt.Received, batch.ObserveCount(138));
		Assert.Equal(GripReceipt.Unexpected, batch.ObserveCount(139, vendorClosed: true));
		Assert.Equal(1, batch.Received);
	}

	[Fact]
	public void UnrelatedInventoryChangesCannotConfirm()
	{
		var batch = new GripBatch(new(60,60), 50, 2);
		Assert.Equal(GripReceipt.Unexpected, batch.ObserveCount(3));
		Assert.False(batch.BeginConfirmation(50, 1));
		Assert.True(batch.BeginConfirmation(50, 2));
		Assert.Equal(GripReceipt.Unexpected, batch.ObserveCount(1));
		Assert.Equal(GripReceipt.Unexpected, batch.ObserveCount(4));
		Assert.True(batch.Pending);
		Assert.Equal(0, batch.Received);
	}

	[Fact]
	public void RaisingReserveImmediatelyBlocksAnotherConfirmation()
	{
		var batch = new GripBatch(new(99,99), 50, 0);
		Assert.True(batch.BeginConfirmation(50, 0));
		Assert.Equal(GripReceipt.Received, batch.ObserveCount(1));
		Assert.False(batch.BeginConfirmation(80, 1));
		Assert.True(batch.BeginConfirmation(79, 1));
	}

	[Fact]
	public void NoStaleOrWrongDungeonSamples()
	{
		var levels = new GripLevels(99,99);
		Assert.True(levels.CanStart(50, 3, 3, 3000, true, 1, 1));
		Assert.False(levels.CanStart(50, 3, 4, 3000, true, 1, 1));
		Assert.False(levels.CanStart(50, 0, 0, 3000, true, 1, 1));
		Assert.False(levels.CanStart(50, 1, 1, 120001, false, 1, 1));
		Assert.False(levels.CanStart(50, 1, 1, -1, true, 1, 1));
		Assert.False(levels.CanStart(-1, 1, 1, 100, true, 1, 1));
		Assert.False(levels.CanStart(100, 1, 1, 100, true, 1, 1));
	}

	[Fact]
	public void FullBagAllowsOnlyExistingPartialStack()
	{
		Assert.False(GripBatch.HasBagSpace(0, 0));
		Assert.False(GripBatch.HasBagSpace(999, 0));
		Assert.True(GripBatch.HasBagSpace(998, 0));
		Assert.True(GripBatch.HasBagSpace(999, 1));
		Assert.False(GripBatch.HasBagSpace(-1, 1));
	}

	[Fact]
	public void OffByDefaultAndIndependentOfMode()
	{
		var settings = JsonSerializer.Deserialize<FsdSettings>("{}");
		Assert.False(settings.AutoExchangeGrips);
		Assert.Equal(50, settings.GripReserve);
		settings.GripReserve = 111;
		Assert.Equal(99, settings.GripReserve);
		settings.GripReserve = -1;
		Assert.Equal(0, settings.GripReserve);
		settings.GripReserve = 67;
		settings.AutoExchangeGrips = true;
		foreach (var mode in Enum.GetValues<FarmingMode>())
		{
			settings.Farming.Mode = mode;
			var restored = JsonSerializer.Deserialize<FsdSettings>(JsonSerializer.Serialize(settings));
			Assert.True(restored.AutoExchangeGrips);
			Assert.Equal(67, restored.GripReserve);
			FsdSettingsValidator.ValidateOrThrow(restored);
		}
	}

	[Theory]
	[InlineData(1, "Forge an aetherpool grip", "")]
	[InlineData(2, "Forge an empyrean aetherpool grip", "empyrean ")]
	[InlineData(3, "Synthesize an Orthos aetherpool grip", "")]
	[InlineData(4, "Forge an illumed aetherpool grip", "illumed ")]
	public void EnglishDialogueRequiresUniqueMenuItemAndExactCost(int dungeon, string action, string gear)
	{
		var vendor = GripVendor.For((uint)dungeon)!.Value;
		string[] labels = ["Shop", "Info", "Other", "Exit"];
		labels[vendor.MenuIndex] = action + ".";
		string text = $"{action}?\n※The strength of your {gear}aetherpool arm and armor will be reduced by 10.";
		Assert.True(vendor.MatchesMenu(labels, true));
		Assert.True(vendor.MatchesPrompt(text, true));
		Assert.False(vendor.MatchesMenu(labels));
		Assert.False(vendor.MatchesPrompt(text.Replace("10.", "100."), true));
		Assert.False(vendor.MatchesPrompt(text.Replace("grip", "weapon"), true));
		labels[0] = action + ".";
		Assert.False(vendor.MatchesMenu(labels, true));
	}
    [Theory]
    [InlineData(121000)]
    [InlineData(130000)]
    [InlineData(900000)]
    public void Settlement_uses_only_current_attempt_and_character(long elapsed)
    {
        var levels = new GripLevels(86,75);
        Assert.Equal(6,levels.Available(10));
        Assert.True(levels.CanStart(10,3,3,elapsed,true,11,11));
        Assert.Equal(1,new GripLevels(20,20).Available(10));
        Assert.True(new GripLevels(20,20).CanStart(10,3,3,elapsed,true,11,11));
        Assert.False(levels.CanStart(10,3,3,1,false,11,11));
        Assert.False(levels.CanStart(10,3,3,elapsed,true,11,22));
        Assert.False(levels.CanStart(10,3,3,elapsed,true,0,0));
        Assert.False(new GripLevels(100,75).CanStart(10,3,3,elapsed,true,11,11));
    }
}
