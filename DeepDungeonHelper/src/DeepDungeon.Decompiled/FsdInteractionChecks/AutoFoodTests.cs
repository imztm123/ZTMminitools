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
