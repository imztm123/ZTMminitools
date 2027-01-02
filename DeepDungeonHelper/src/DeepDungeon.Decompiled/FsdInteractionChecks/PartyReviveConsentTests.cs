#nullable enable
using DeepDungeon.Fsd.Dalamud.GameState;
using System;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Xunit;

namespace FsdInteractionChecks;

public sealed class PartyReviveConsentTests
{
    private static readonly ReviveOffer Offer=new(2,42,112,"接受复活吗？",true);

    [Theory]
    [InlineData("接受复活吗？")]
    [InlineData("接受復活嗎？")]
    [InlineData("Accept Raise?")]
    [InlineData("蘇生を受けますか？")]
    [InlineData("Willst du dich wiederbeleben lassen? ")]
    [InlineData("Accepter la résurrection ?")]
    public void Localized_direct_offer(string offer)
    {
        Assert.True(FixedPartyRevivePromptPolicy.ShouldConfirm(offer));
        Assert.False(FixedPartyRevivePromptPolicy.ShouldConfirm(offer+" 返回开始地点"));
    }

    [Theory]
    [InlineData("要接受{0}的救助吗？",3787)]
    [InlineData("要接受{0}的救助嗎？",3787)]
    [InlineData("接受{0}发动的“完全复活”吗？",113)]
    [InlineData("接受{0}發動的「完全復活」嗎？",113)]
    [InlineData("Accept Raise from {0}?",3787)]
    [InlineData("Accept Rebirth from {0}?",113)]
    [InlineData("{0}からの蘇生を受けますか？",3787)]
    [InlineData("{0}からの\n「アレイズ」を受けますか？",113)]
    [InlineData("Willst du dich von {0} wiederbeleben lassen?",3787)]
    [InlineData("Accepter la résurrection de {0} ?",3787)]
    public void Incoming_player_must_match_the_team_and_the_client_template(string format,int kind)
    {
        string Clean(string value)=>ExitWindowText.Clean(value);
        string expected=Clean(string.Format(format,""));
        int Classify(string prompt)=>PartyReviveConsent.Named(Clean(prompt),"SomeBody","World",
            kind==113?expected:"",kind==3787?expected:"");
        Assert.Equal(kind,Classify(string.Format(format,"Some Body")));
        Assert.Equal(kind,Classify(string.Format(format,"Some Body\ue05dWorld")));
        Assert.Equal(0,Classify(string.Format(format,"Some Body Else")));
        Assert.Equal(0,Classify(string.Format(format,"Other")));
        Assert.Equal(0,Classify(string.Format(format,"Some Body")+" Abandon duty?"));
        Assert.Equal(0,Classify(string.Format(format,"Some Body@Foreign")));
    }

    [Theory]
    [InlineData("确定要回到“副本”的开始地点吗？")]
    [InlineData("陷入無法戰鬥狀態。要傳送到返回點嗎？")]
    [InlineData("確定要用物品復活寵物嗎？")]
    [InlineData("复活后返回出生点？")]
    [InlineData("Revive at your home point?")]
    [InlineData("Return to the starting point and revive?")]
    [InlineData("Do you want to raise your item level?")]
    [InlineData("要接受救助并退出副本吗？")]
    [InlineData("接受复活并删除存档吗？")]
    public void Other_choices_cannot_give_consent(string text) =>
        Assert.False(FixedPartyRevivePromptPolicy.ShouldConfirm(text));

    [Fact]
    public void Only_the_dead_party_member_in_a_live_run_may_confirm()
    {
        for(int mask=0;mask<64;mask++)
        {
            bool Flag(int bit)=>(mask&(1<<bit))!=0;
            for(int n=0;n<7;n++)
                Assert.Equal(mask==7 && n is >=2 and <=4,
                    ReviveGate.Eligible(Flag(0),n,Flag(1),Flag(2),Flag(3),Flag(4),Flag(5)));
        }
    }

    [Fact]
    public void A_return_dialog_at_index_one_does_not_hide_a_second_raise()
    {
        var leave=Offer with {Instance=1,Window=111,Template=0,Question="返回开始地点"};
        Assert.Equal(Offer,PartyReviveConsent.Unique(new[]{leave,Offer}));
        Assert.Null(PartyReviveConsent.Unique(new[]{leave}));
        Assert.Null(PartyReviveConsent.Unique(new[]{Offer,Offer with {Instance=3,Window=99}}));
        Assert.Null(PartyReviveConsent.Unique(new[]{Offer with {Ready=false}}));
        Assert.Null(PartyReviveConsent.Unique(new[]{Offer with {Template=17697}}));
    }

    [Fact]
    public void Debounce_then_allow_only_one_retry_while_the_offer_stays_visible()
    {
        var gate=new ReviveGate();
        Assert.Equal(0,gate.Prepare(0,Offer with {Ready=false}));
        Assert.Equal(0,gate.Prepare(500,Offer));
        Assert.Equal(1,gate.Prepare(700,Offer));
        gate.Sent(700);
        for(long t=701;t<3700;t+=10) Assert.Equal(0,gate.Prepare(t,Offer));
        Assert.Equal(2,gate.Prepare(3700,Offer));
        gate.Sent(3700);
        for(long t=3900;t<150000;t+=200) Assert.Equal(0,gate.Prepare(t,Offer));
        gate.Reset();
        Assert.Equal(0,gate.Prepare(150001,Offer));
        Assert.Equal(1,gate.Prepare(150201,Offer));
    }

    [Fact]
    public void Changed_window_rearms_only_after_a_second_observation_and_never_spams()
    {
        var gate=new ReviveGate();
        for(int i=0;i<8;i++)
        {
            var offer=Offer with { Window=(ushort)(i+1) };
            Assert.Equal(0,gate.Prepare(i*4000,offer));
            int attempt=gate.Prepare(i*4000+200,offer);
            Assert.Equal(i<4 ? 1:0,attempt);
            if(attempt!=0) gate.Sent(i*4000+200);
        }
    }

    [Fact]
    public unsafe void Read_real_sdk_button_flags_without_calling_native_game_functions()
    {
        AddonSelectYesno box=default;
        AtkComponentButton button=default;
        AtkComponentCheckBox check=default;
        AtkComponentNode owner=default, checkOwner=default;
        Assert.False(PartyReviveConsent.ButtonsReady(null));
        Assert.False(PartyReviveConsent.ButtonsReady(&box));
        box.YesButton=&button;
        Assert.False(PartyReviveConsent.ButtonsReady(&box));
        button.OwnerNode=&owner;
        owner.NodeFlags=NodeFlags.Visible;
        Assert.False(PartyReviveConsent.ButtonsReady(&box));
        owner.NodeFlags=NodeFlags.Enabled;
        Assert.False(PartyReviveConsent.ButtonsReady(&box));
        owner.NodeFlags=NodeFlags.Enabled|NodeFlags.Visible;
        Assert.True(PartyReviveConsent.ButtonsReady(&box));
        box.NoButton=&button;
        Assert.False(PartyReviveConsent.ButtonsReady(&box));
        box.NoButton=null;
        box.ConfirmCheckBox=&check;
        check.OwnerNode=&checkOwner;
        checkOwner.NodeFlags=NodeFlags.Visible;
        Assert.False(PartyReviveConsent.ButtonsReady(&box));
        checkOwner.NodeFlags=0;
        Assert.True(PartyReviveConsent.ButtonsReady(&box));
    }

    [Fact]
    public void Character_highlight_payloads_do_not_break_the_prompt()
    {
        var bytes=new System.Collections.Generic.List<byte>();
        void Text(string value)=>bytes.AddRange(System.Text.Encoding.UTF8.GetBytes(value));
        Text("要接受");
        bytes.AddRange(new byte[]{2,0x13,2,2,3});
        Text("小白");
        bytes.AddRange(new byte[]{2,0x13,2,1,3});
        Text("的救助嗎？");
        Assert.Equal("要接受小白的救助嗎？",VerifiedQuestion.Decode(bytes.ToArray()));
        Assert.Empty(VerifiedQuestion.Decode(new byte[4097]));
    }

}
