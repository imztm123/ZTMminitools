#if DDH_TW
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using Xunit;

namespace FsdInteractionChecks;

public sealed class TwGripConfirmTests
{
    private static GripVendor Vendor => GripVendor.For(2)!.Value;
    private static TwConsentIdentity Popup => new(430,12,4,35,46,Vendor.ExpectedPrompt(false),"同意上述內容並製作「天之聚魔柄」");
    private static GripBatch Budget()
    {
        var b=new GripBatch(new(81,83),70,3);
        b.RecordMenuSelection();
        return b;
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(2u)]
    [InlineData(3u)]
    [InlineData(4u)]
    public void Plain_dialog_remains_one_exchange_and_preserves_the_reserve(uint area)
    {
        var vendor=GripVendor.For(area)!.Value;
        var view=Popup with {Check=0,Label="",Body=vendor.ExpectedPrompt(false)};
        var consent=new TwGripConsent();
        var b=Budget();
        Assert.Equal(TwConsentAction.Wait,consent.Next(view,vendor,b,70,3,true,true,false,false,false,0));
        Assert.False(consent.Bound);
        Assert.Equal(TwConsentAction.Wait,consent.Next(view,vendor,b,70,3,true,true,false,false,true,100));
        Assert.Equal(TwConsentAction.Submit,consent.Next(view,vendor,b,70,3,true,true,false,false,true,251));
        Assert.True(GripRecovery.Authorize(b,70,3,true,true));
        Assert.Equal(TwConsentAction.Stop,consent.Next(view,vendor,b,70,3,true,true,false,false,true,500));
        Assert.Equal(GripReceipt.Received,b.ObserveCount(4));
        Assert.Equal(new GripLevels(71,73),b.Levels);
        Assert.Equal(0,b.Remaining(70));
        Assert.False(GripRecovery.Authorize(b,70,4,true,true));
    }

    [Fact]
    public void Visible_checkbox_gets_at_most_one_notification_before_a_later_enabled_yes()
    {
        var c=new TwGripConsent();
        var b=Budget();
        TwConsentAction Step(long at,bool ticked=false,bool yes=false) =>
            c.Next(Popup,Vendor,b,70,3,true,true,true,ticked,yes,at);
        Assert.Equal(TwConsentAction.Wait,Step(100));
        Assert.Equal(TwConsentAction.Check,Step(270));
        Assert.Equal(TwConsentAction.Wait,Step(525,true));
        Assert.Equal(TwConsentAction.Notify,Step(604,true));
        Assert.Equal(TwConsentAction.Wait,Step(1604,true));
        Assert.Equal(1,c.Lookups);
        Assert.False(b.Pending);
        Assert.Equal(TwConsentAction.Submit,Step(1781,true,true));
        Assert.Equal(TwConsentAction.Stop,Step(1841,true,true));
    }

    [Theory]
    [InlineData("同意上述內容並刪除存檔")]
    [InlineData("同意上述內容並製作正統聚魔柄")]
    [InlineData("我同意")]
    [InlineData("下次不再顯示")]
    [InlineData("")]
    public void Other_or_unknown_checkboxes_never_advance(string label)
    {
        var c=new TwGripConsent();
        Assert.Equal(TwConsentAction.Stop,c.Next(Popup with {Label=label},Vendor,Budget(),70,3,true,true,true,false,false,0));
    }

    [Theory]
    [InlineData("owner")]
    [InlineData("prompt")]
    [InlineData("inventory")]
    [InlineData("reserve")]
    [InlineData("lost")]
    [InlineData("replaced")]
    [InlineData("changed")]
    [InlineData("cost")]
    [InlineData("removed")]
    public void Revalidate_the_transaction_before_every_action(string change)
    {
        var c=new TwGripConsent();
        var b=Budget();
        Assert.Equal(TwConsentAction.Wait,c.Next(Popup,Vendor,b,70,3,true,true,true,false,false,0));
        var view=change switch
        {
            "replaced"=>Popup with {Id=20},
            "changed"=>Popup with {Body="reset"},
            "removed"=>Popup with {Check=0,Label=""},
            _=>Popup
        };
        if (change=="lost") c.Lost();
        var vendor=change=="cost"?Vendor with {AetherpoolCost=9}:Vendor;
        Assert.Equal(TwConsentAction.Stop,c.Next(view,vendor,b,change=="reserve"?72:70,
            change=="inventory"?4:3,change!="owner",change!="prompt",true,true,true,400));
        Assert.False(b.Pending);
    }

    [Fact]
    public void Hidden_or_disabled_buttons_are_never_forced()
    {
        var c=new TwGripConsent();
        var b=Budget();
        Assert.Equal(TwConsentAction.Wait,c.Next(Popup,Vendor,b,70,3,true,true,false,false,false,0));
        Assert.Equal(TwConsentAction.Wait,c.Next(Popup,Vendor,b,70,3,true,true,false,false,false,500));
        Assert.Equal(TwConsentAction.Stop,c.Next(Popup,Vendor,b,70,3,true,true,false,false,false,6100));
        Assert.False(b.Pending);
    }
}
#endif
