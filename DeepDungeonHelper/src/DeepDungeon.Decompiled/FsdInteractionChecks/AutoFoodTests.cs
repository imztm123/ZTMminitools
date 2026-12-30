using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using Xunit;

public class AutoFoodTests
{
	[Fact]
	public void MatchesOnlyFoodGrantingWellFed()
	{
		Assert.True(AutoFoodHelper.IsFood(844, 48));
		Assert.True(AutoFoodHelper.IsFood(845, 48));
		Assert.False(AutoFoodHelper.IsFood(853, 48));
		Assert.False(AutoFoodHelper.IsFood(844, 0));
	}

	[Fact]
	public void FirstCheckWithoutWellFedCanEatOnlySelectedQualityAndMustWaitForConfirmation()
	{
		var food = new AutoFoodHelper();
		Assert.True(food.CanEat(0, false));
		Assert.True(AutoFoodHelper.Matches(49240, true, 49240, true, 1));
		Assert.False(AutoFoodHelper.Matches(49240, true, 49240, false, 2));
		Assert.False(AutoFoodHelper.Matches(49240, true, 49241, true, 2));
		Assert.False(AutoFoodHelper.Matches(49240, true, 49240, true, 0));
		food.Dispatched(0);
		Assert.False(food.CanEat(14999, false));
		Assert.True(food.CanEat(15000, false));
		Assert.False(food.CanEat(15000, true));
	}

	[Fact]
	public void ChestRouteLeavesSprintAndFoodAvailableUntilInteraction()
	{
		var op = new OpenChestOp(new ChestInteractionTarget(new Vector3(54.7f, 0, 0), FloorChestKind.Banded));
		Assert.NotNull(op.ActiveChestAttempt);
		Assert.False(SprintPriorityEvaluator.HasFloorPriority(new FloorItemUseSession(), new PendingIntuitionState(),
			null, op, false, 1, false, DateTime.UtcNow));
		Assert.Empty(AutoFoodHelper.DelayReason(false, false, op.ProtectsCommit));
		op.ActiveChestAttempt!.InteractionStartedAtUtc = DateTime.UtcNow;
		Assert.True(SprintPriorityEvaluator.HasFloorPriority(new FloorItemUseSession(), new PendingIntuitionState(),
			null, op, false, 1, false, DateTime.UtcNow));
		Assert.NotEmpty(AutoFoodHelper.DelayReason(false, false, op.ProtectsCommit));
		Assert.NotEmpty(AutoFoodHelper.DelayReason(false, true, false));
		Assert.NotEmpty(AutoFoodHelper.DelayReason(true, false, false));
	}

	[Fact]
	public void WaitsForStatusAndRearmsAfterItExpires()
	{
		var food = new AutoFoodHelper();
		Assert.True(food.CanEat(100, false));
		food.Dispatched(100);
		Assert.False(food.CanEat(2100, false));
		Assert.False(food.CanEat(3100, true));
		Assert.False(food.CanEat(20000, true));
		Assert.True(food.CanEat(21000, false));
	}
}
