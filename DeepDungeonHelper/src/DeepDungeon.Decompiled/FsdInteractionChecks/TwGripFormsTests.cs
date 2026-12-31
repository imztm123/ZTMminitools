#if DDH_TW
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using Xunit;

namespace FsdInteractionChecks;

public sealed class TwGripFormsTests
{
    private const string Cost="※「聚魔裝備（武器‧盾）」和「聚魔裝備（防具）」的強化值都會減少10。";

    [Theory]
    [InlineData(1u,"聚魔柄")]
    [InlineData(2u,"天之聚魔柄")]
    [InlineData(3u,"正統聚魔柄")]
    public void Exact_plain_confirmation_waits_for_the_real_yes_and_spends_only_once(uint area,string name)
    {
        var vendor=GripVendor.For(area)!.Value;
        string header=$"確定要製作「{name}」嗎？";
        Assert.True(TwGripForms.Verified(vendor,header+"\n"+Cost));
        Assert.True(TwGripForms.Verified(vendor,header+Cost.Replace('‧','･')));
        Assert.True(TwGripForms.Join(vendor,header,Cost,1,out string whole));
        Assert.Equal(header+Cost,whole);
        Assert.False(TwGripForms.Join(vendor,header,Cost,2,out _));
        Assert.False(TwGripForms.Join(vendor,header,Cost,0,out _));
        Assert.False(TwGripForms.Join(vendor,header,null,0,out _));
        Assert.False(TwGripForms.Verified(vendor,header));
        Assert.False(TwGripForms.Verified(vendor,whole.Replace("10","100")));
        Assert.False(TwGripForms.Verified(vendor,whole.Replace("10","1 0")));
        Assert.False(TwGripForms.Verified(vendor,whole.Replace("防具","飾品")));
        Assert.False(TwGripForms.Verified(vendor with {NpcId=1},whole));
        Assert.False(TwGripForms.Verified(vendor with {AetherpoolCost=20},whole));
        Assert.False(TwGripForms.Verified(GripVendor.For(area%3+1)!.Value,whole));
        var c=new TwGripConsent();
        var batch=new GripBatch(new(81,83),70,0);
        batch.RecordMenuSelection();
        var window=new TwConsentIdentity(421,2,1,42,0,whole,"");
        TwConsentAction Ask(bool enabled,long now) =>
            c.Next(window,vendor,batch,70,0,true,TwGripForms.Verified(vendor,whole),false,false,enabled,now);
        Assert.Equal(TwConsentAction.Wait,Ask(false,0));
        Assert.Equal(TwConsentAction.Wait,Ask(true,300));
        Assert.Equal(TwConsentAction.Submit,Ask(true,500));
        Assert.True(GripRecovery.Authorize(batch,70,0,true,true));
        Assert.Equal(TwConsentAction.Stop,Ask(true,800));
        Assert.Equal(GripReceipt.Received,batch.ObserveCount(1));
        Assert.Equal(0,batch.Remaining(70));
        Assert.Equal(0,c.Lookups);
    }

    [Fact]
    public void Orthos_and_heaven_use_the_visible_recipe_not_the_item_exchange_or_menu_hint()
    {
        var eo=GripVendor.For(3)!.Value;
        var hoh=GripVendor.For(2)!.Value;
        string[] six=["道具交換","交換正統神典石","將聚魔裝備帶出迷宮","製作正統聚魔柄","聽取說明","取消"];
        string[] five=["道具交換","將聚魔裝備帶出迷宮","製作天之聚魔柄","聽取說明","取消"];
        Assert.Equal(3,TwGripForms.Recipe(eo,six,null,-1));
        Assert.Equal(2,TwGripForms.Recipe(hoh,five,null,-1));
        Assert.Equal(1,TwGripForms.Recipe(eo,["取消","製作正統聚魔柄"],null,-1));
        Assert.Equal(-1,TwGripForms.Recipe(hoh,six,null,-1));
        Assert.Equal(-1,TwGripForms.Recipe(eo,five,null,-1));
        Assert.Equal(-1,TwGripForms.Recipe(eo,[..six,"製作「正統聚魔柄」"],null,-1));
        var alternative=new TwGripText(GripVendor.Normalize("確認製作正統聚魔柄"),"");
        Assert.Equal(3,TwGripForms.Recipe(eo,six,alternative,3));
        Assert.Equal(-1,TwGripForms.Recipe(eo,[..six,"確認製作正統聚魔柄"],alternative,3));
    }

    [Theory]
    [InlineData("只顯示最新加入的道具")]
    [InlineData("以物易物")]
    [InlineData("交換正統神典石")]
    [InlineData("將聚魔裝備帶出迷宮")]
    [InlineData("同意上述內容並刪除存檔")]
    public void Shop_reset_and_unrelated_choices_cannot_authorize_a_purchase(string text)
    {
        var vendor=GripVendor.For(3)!.Value;
        Assert.False(TwGripForms.Verified(vendor,text));
        Assert.False(TwGripForms.Join(vendor,text,Cost,1,out _));
        Assert.Equal(-1,TwGripForms.Recipe(vendor,[text],null,-1));
        Assert.False(TwGripConsent.Label(vendor,text));
    }
}
#endif
