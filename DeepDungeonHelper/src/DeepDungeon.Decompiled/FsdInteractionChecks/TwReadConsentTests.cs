#if DDH_TW
#nullable enable
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using Xunit;

namespace FsdInteractionChecks;

public sealed class TwReadConsentTests
{
    private const string Body="確定要進入嗎？\n此存檔的團滅次數不為0，將無法進入深層挑戰。";
    private const string Label="讀取此存檔進入。";
    private static readonly SaveSlotSnapshot Slot=new(1,false,21,"21層","actor",true){RowFingerprint="stable"};
    private static readonly SaveSlotSnapshot[] Rows=[new(0,true,0,"從頭開始"),Slot];
    private static FarmingPlan Plan(uint area,FarmingMode mode=FarmingMode.Aetherpool) =>
        new(mode,SaveUse.Prepared,0,1,true,false,false,true,true){DungeonId=area};

    [Fact]
    public void NeverAcceptDeleteOrDifferentWarnings()
    {
        var text=new TwReadConsent(Body,Label);
        Assert.True(text.Body(Body.Replace("\n"," ").Replace("？","?")));
        Assert.True(text.Label(Label));
        Assert.False(text.Label("同意上述內容並刪除存檔"));
        Assert.False(text.Body("確定要進入嗎？"));
        Assert.False(text.Body(Body+"是否重置？"));
        Assert.False(new TwReadConsent("","").Body(""));
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(2u)]
    [InlineData(3u)]
    [InlineData(4u)]
    public void OnlyTheBoundPreparedSaveAfterSelection(uint area)
    {
        bool Allowed(FarmingPlan p,SaveSlotSnapshot? slot,bool verifying=false,EntryUiKind last=EntryUiKind.ReadSaves)=>
            TwReadConsent.Allowed(p,area,verifying,last,slot,Rows);
        Assert.True(Allowed(Plan(area),Slot));
        Assert.True(Allowed(Plan(area,FarmingMode.HoardDiscovery),Slot));
        Assert.False(Allowed(Plan(area),Slot,true));
        Assert.False(Allowed(Plan(area),Slot,last:EntryUiKind.PreparedConsent));
        Assert.False(Allowed(Plan(area),Slot with {RowFingerprint="other"}));
        Assert.False(Allowed(Plan(area),Slot with {StartFloor=31}));
        Assert.False(Allowed(Plan(area),Rows[0]));
        Assert.False(Allowed(Plan(area),null));
        Assert.False(Allowed(Plan(area,FarmingMode.DeepProgression),Slot));
        Assert.False(Allowed(Plan(area) with {SaveUse=SaveUse.Create},Slot));
        Assert.False(Allowed(Plan(area%4+1),Slot));
    }

    [Fact]
    public void Check_notify_and_yes_are_distinct_ticks()
    {
        var view=new TwConsentIdentity(10,43,41,1,2,Body,Label);
        var gate=new TwConsentGate();
        Assert.Equal(TwConsentAction.Wait,gate.Next(view,true,true,true,false,false,0));
        Assert.Equal(TwConsentAction.Check,gate.Next(view,true,true,true,false,false,220));
        Assert.Equal(TwConsentAction.Wait,gate.Next(view,true,true,true,true,false,320));
        Assert.Equal(TwConsentAction.Notify,gate.Next(view,true,true,true,true,false,540));
        Assert.Equal(TwConsentAction.Wait,gate.Next(view,true,true,true,true,false,740));
        Assert.Equal(TwConsentAction.Submit,gate.Next(view,true,true,true,true,true,980));
        Assert.Equal(TwConsentAction.Stop,gate.Next(view,true,true,true,true,true,1220));
    }
}
#endif
