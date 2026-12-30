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

#if DDH_TW
    [Fact]
    public void OptionalSaveLabelsCannotCreateAnEmptyOrEnabledSlot()
    {
        Assert.False(SaveSlotUiPolicy.IsBlockingMessage("機工士", null, null));
        Assert.True(SaveSlotUiPolicy.IsBlockingMessage("完成", null, "完成"));
        Assert.True(SaveSlotUiPolicy.TryParse(0, "第11層", "無存檔", "", false, out var slot, out _));
        Assert.False(slot.Empty);
        Assert.False(slot.Enterable);
        Assert.False(SaveSlotUiPolicy.TryParse(0, "未讀取", "無存檔", "", true, out _, out _));
        Assert.False(SaveSlotUiPolicy.TryParse(0, "第11層", null, "", true, out _, out _));
    }

    private sealed class Grid : INavigationGrid
    {
        public int Width => 256;
        public int Height => 256;
        public (int x,int y) WorldToGrid(Vector3 p) => ((int)(p.X*2+128),(int)(p.Z*2+128));
        public Vector3 GridToWorld(int x,int y) => new((x-128)*0.5f+0.25f,0,(y-128)*0.5f+0.25f);
        public bool IsFree(int x,int y) => x>=0 && x<Width && y>=0 && y<Height;
        public bool CanStand(Vector3 p) => Math.Abs(p.X)<64 && Math.Abs(p.Z)<64;
        public bool CanTraverse(Vector3 from,Vector3 to) => CanStand(from)&&CanStand(to);
    }


    [Fact]
    public void SightTrapsRejectShortcutsAndCorrectionsButAllowLeaving()
    {
        Assert.True(FloorObjectEvidenceTracker.IsSightTrapIndicatorBaseId(3, 2013284));
        Assert.False(FloorObjectEvidenceTracker.IsSightTrapIndicatorBaseId(2, 2013284));
        Assert.False(FloorObjectEvidenceTracker.IsSightTrapIndicatorBaseId(3, 2007542));
        var grid = new SightTrapGrid(new Grid(), [Vector2.Zero]);
        Assert.False(grid.CanStand(Vector3.Zero));
        Assert.False(grid.CanTraverse(new(-5,0,0), new(5,0,0)));
        Assert.True(grid.CanTraverse(new(-5,0,2), new(5,0,2)));
        Assert.True(grid.CanTraverse(new(0.5f,0,0), new(3,0,0)));
        Assert.False(grid.Allows(new(-3,0),new(NavigationCommandKind.Wait,default,new(3,0))));
        var q = new NavigationRequest(DateTime.UtcNow, new(-5,0), new(5,0), 0.3f, 6, grid);
        var route = new NavigationPlanner().Plan(q, default);
        Assert.Equal(EncounterRouteKind.Ready,route.Kind);
        Assert.True(route.Points.Length > 2);
        for (int i=1; i<route.Points.Length; i++)
            Assert.True(grid.Clear(route.Points[i-1].Position,route.Points[i].Position));
    }

    [Fact]
    public void ReentrantNativeLogComparisonPreservesAllParameters()
    {
        var a = new NativeDeepDungeonLogMessage(123, 1, 2, 3) { Value3 = 7 };
        Assert.True(NativeDeepDungeonLogMessageSource.SamePayload(a, a));
        Assert.False(NativeDeepDungeonLogMessageSource.SamePayload(a, a with { Value3 = 8 }));
        var text = new NativeDeepDungeonLogMessage(123, 0, 0, 1) { HasString = true, StringBytes = "甲"u8.ToArray() };
        Assert.False(NativeDeepDungeonLogMessageSource.SamePayload(text, text with { StringBytes = "乙"u8.ToArray() }));
        Assert.False(NativeDeepDungeonLogMessageSource.SamePayload(text, text with { HasString = false }));
    }
#endif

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
