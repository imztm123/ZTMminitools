using DeepDungeon.Fsd.Core;
using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using MasterPlayer.MechanicRuntime;
using DeepDungeon.Fsd.Dalamud.GameState;
using Xunit;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using PT = DeepDungeon.Fsd.Dalamud.GameState.PilgrimsTraverseAvailability;

namespace FsdInteractionChecks;

public class TwPortChecks
{
    // The offline suite exercises all four dungeons without loading a game client.
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void SupplyRows() => PT.OfflineFixture = PT.Availability.Available;

    [Fact]
    public void PartialOrPlaceholderSheetsDoNotUnlockContent()
    {
        Assert.Equal(PT.Availability.Absent, PT.Evaluate(null, "last", "grip"));
        Assert.Equal(PT.Availability.Absent, PT.Evaluate("first", "  ", "grip"));
        Assert.Equal(PT.Availability.Absent, PT.Evaluate("first", "last", "dummy"));
        Assert.Equal(PT.Availability.Absent, PT.Evaluate("first", "first", "grip"));
        Assert.Equal(PT.Availability.Available, PT.Evaluate("first", "last", "grip"));
    }

    [Fact]
    public void TraditionalGripChecksMenuIdentityAndExactPrice()
    {
        var vendor = GripVendor.For(3)!.Value;
        Assert.True(vendor.MatchesMenu(["a", "b", "製作正統聚魔柄"]));
        Assert.False(vendor.MatchesMenu(["a", "製作正統聚魔柄", "製作正統聚魔柄"]));
        const string text = "確定要製作正統聚魔柄嗎？※聚魔裝備（武器・盾）和聚魔裝備（防具）的強化值都會減少10";
        Assert.True(vendor.MatchesPrompt(text));
        Assert.False(vendor.MatchesPrompt(text.Replace("10", "100")));
        Assert.False(vendor.MatchesPrompt(text.Replace("正統", "光耀")));
    }

    [Fact]
    public void LocalizedExclusionsAlsoHandleMissingNpcId()
    {
        Assert.False(MobPullPolicy.CanInitiate(FarmingMode.Hoard, 3, 1, 0, "拉米亞女王"));
        Assert.False(MobPullPolicy.CanInitiate(FarmingMode.DeepProgression, 3, 1, 0, "美拉西迪亞複製體"));
        Assert.False(MobPullPolicy.CanInitiate(FarmingMode.SpeedLeveling, 3, 1, 0, "亞靈智慧之靈"));
    }

    [Theory]
    [InlineData(12322)]
    [InlineData(12323)]
    [InlineData(12324)]
    public void LocalizedExclusionsUseNpcNameId(int id)
    {
        Assert.False(MobPullPolicy.CanInitiate(FarmingMode.Hoard, 3, 1, (uint)id, "localized"));
        Assert.True(MobPullPolicy.CanInitiate(FarmingMode.Hoard, 1, 1, (uint)id, "localized"));
    }
}
