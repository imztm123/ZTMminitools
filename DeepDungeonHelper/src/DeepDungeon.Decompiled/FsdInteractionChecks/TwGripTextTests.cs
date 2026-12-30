#if DDH_TW
using System;
using System.Text;
using System.Linq;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;

using Xunit;

namespace FsdInteractionChecks;

public sealed class TwGripTextTests
{
    private static byte[] Item(uint id) => [2,0x28,11,0xff,5,73,116,101,109,0xf2,(byte)(id>>8),(byte)id,1,3];

    [Theory]
    [InlineData(1u,"聚魔柄")]
    [InlineData(2u,"天之聚魔柄")]
    [InlineData(3u,"正統聚魔柄")]
    public void Local_menu_and_prompt_require_the_same_item_and_cost(uint area,string product)
    {
        var vendor=GripVendor.For(area)!.Value with {Name=product};
        string? Read(string before,string after,uint item)
        {
            byte[] bytes=[..Encoding.UTF8.GetBytes(before),..Item(item),..Encoding.UTF8.GetBytes(after)];
            return TwGripText.Render(bytes,vendor);
        }
        var menu=Read("製作「","」",vendor.ItemId);
        Assert.Equal(GripVendor.Normalize("製作"+product),menu);
        Assert.Null(Read("製作","",vendor.ItemId+1));
        var prompt=Read("確定要製作「","」嗎？※聚魔裝備（武器‧盾）和聚魔裝備（防具）的強化值都會減少10。",vendor.ItemId);
        var text=TwGripText.Validate(vendor,menu,prompt);
        Assert.NotNull(text);
        Assert.Equal(1,text.Find(["說明","製作「"+product+"」","取消"]));
        Assert.Equal(-1,text.Find([menu,"說明",menu]));
        Assert.Equal(-1,text.Find(["製作其他物品","取消"]));
        Assert.Null(TwGripText.Validate(vendor,menu,prompt.Replace("10","100")));
        Assert.Null(TwGripText.Validate(vendor,menu,prompt.Replace("10","1 0")));
        Assert.Null(TwGripText.Validate(vendor,menu,prompt.Replace("防具","飾品")));
        Assert.Null(TwGripText.Validate(vendor,menu,prompt.Replace(GripVendor.Normalize(product),"其他道具")));
        Assert.Null(TwGripText.Validate(vendor with {AetherpoolCost=20},menu,prompt));
        Assert.Null(TwGripText.Render("製作"u8,vendor));
        Assert.Null(TwGripText.Render(Item(vendor.ItemId).Concat(Item(vendor.ItemId)).ToArray(),vendor));
        Assert.Null(TwGripText.Keys(47098));
    }
}
#endif
