#if DDH_TW
#nullable enable
using System;
using System.Text;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Xunit;
using Step=DeepDungeon.Fsd.Dalamud.Runtime.Entry.TwConsentAction;

namespace FsdInteractionChecks;

public sealed unsafe class TwDeleteConsentTests
{
    private const string Label="同意上述內容並刪除存檔";
    private const string ConvertLabel="同意上述內容並轉換存檔";
    private const string Arm="聚魔裝備（武器·盾）";
    private const string Armor="聚魔裝備（防具）";
    private const string Intro="透過重置攻略進度來刪除正在進行攻略的存檔，並從深層迷宮的初始地點開始挑戰。";
    private const string Warning="※刪除的存檔將無法復原，請慎重進行。";
    private const string Body=Intro+"\n\n刪除存檔後，已抵達的層數和角色等級都會被重置為初始狀態，不過「"+Arm+"」「"+Armor+"」的強化值將會保留。\n\n"+Warning;
    private static readonly TwConsentIdentity Dialog=new(17,135,121,20,23,Body,Label);
    private static byte[] Utf(string s)=>Encoding.UTF8.GetBytes(s);

    // API 13 String(local string N), Switch(local number 3, ...), newline and color payloads.
    private static byte[] Template(byte first=2,byte second=3) =>
        [..Utf(Intro),2,16,1,3,2,16,1,3,..Utf("刪除存檔後，已抵達的"),
        2,9,27,232,4,255,7,..Utf("層數"),255,7,..Utf("層數"),255,7,..Utf("地點"),3,
        ..Utf("和角色等級都會被重置為初始狀態，不過「"),2,41,3,234,first,3,
        ..Utf("」「"),2,41,3,234,second,3,..Utf("」的強化值將會保留。"),
        2,16,1,3,2,16,1,3,2,72,4,242,1,252,3,..Utf(Warning),2,72,2,1,3];

    [Fact]
    public void Taiwan_screenshot_needs_both_local_equipment_names_the_full_warning_and_delete_consent()
    {
        var words=TwResetText.Parse(Template(),Label,Arm,Armor);
        Assert.NotNull(words);
        Assert.True(words.MatchesPrompt(Body));
        Assert.True(words.MatchesPrompt(Body.Replace("·","‧").Replace("深層迷宮","深層迷\n宮")));
        Assert.True(words.MatchesLabel(Label));
        Assert.False(words.MatchesLabel(ConvertLabel));
        Assert.False(words.MatchesLabel(""));
        Assert.False(words.MatchesPrompt(Body.Replace(Warning,"")));
        Assert.False(words.MatchesPrompt(Body.Replace("層數","")));
        Assert.False(words.MatchesPrompt(Body.Replace(Arm,Armor)));
        Assert.False(words.MatchesPrompt(Body.Replace("刪除","轉換")));
        Assert.False(words.MatchesPrompt(Body+"?"));
        Assert.Null(TwResetText.Parse(Template(3,2),Label,Arm,Armor));
        Assert.Null(TwResetText.Parse(Template(),Label,"",Armor));
        Assert.Null(TwResetText.Parse([2,41,3,234,2,3],Label,Arm,Armor));
        Assert.Null(TwResetText.Parse([..Template(),2,40,1,3],Label,Arm,Armor));
    }

    [Fact]
    public void Wait_for_native_yes_then_submit_once_without_a_second_check()
    {
        var gate=new TwConsentGate();
        Step Tick(long t,bool check,bool yes)=>gate.Next(Dialog,true,true,true,check,yes,t);
        Assert.Equal(Step.Wait,Tick(0,false,false));
        Assert.Equal(Step.Wait,Tick(149,false,false));
        Assert.Equal(Step.Check,Tick(150,false,false));
        Assert.Equal(Step.Wait,Tick(200,false,true));
        Assert.Equal(Step.Wait,Tick(300,true,false));
        Assert.Equal(Step.Notify,Tick(451,true,false));
        Assert.Equal(Step.Wait,Tick(600,true,false));
        Assert.Equal(Step.Submit,Tick(750,true,true));
        Assert.Equal(Step.Stop,Tick(800,true,true));
    }

    [Fact]
    public void Existing_check_and_standard_prompts_do_not_toggle()
    {
        foreach(bool visible in new[]{false,true})
        {
            var gate=new TwConsentGate();
            var view=visible ? Dialog : Dialog with{Check=0,Label=""};
            Assert.Equal(Step.Wait,gate.Next(view,true,visible,true,visible,false,0));
            Assert.Equal(Step.Wait,gate.Next(view,true,visible,true,visible,false,250));
            Assert.Equal(Step.Submit,gate.Next(view,true,visible,true,visible,true,500));
        }
    }

    [Fact]
    public void Revoked_consent_or_disabled_box_never_auto_rechecks()
    {
        var gate=new TwConsentGate();
        Assert.Equal(Step.Wait,gate.Next(Dialog,true,true,false,false,false,0));
        Assert.Equal(Step.Wait,gate.Next(Dialog,true,true,false,false,false,500));
        Assert.Equal(Step.Check,gate.Next(Dialog,true,true,true,false,false,600));
        Assert.Equal(Step.Wait,gate.Next(Dialog,true,true,true,true,false,700));
        Assert.Equal(Step.Stop,gate.Next(Dialog,true,true,true,false,false,900));
        Assert.Equal(Step.Stop,gate.Next(Dialog,true,true,true,true,true,1000));
        gate=new();
        Assert.Equal(Step.Wait,gate.Next(Dialog,true,true,true,false,false,0));
        Assert.Equal(Step.Check,gate.Next(Dialog,true,true,true,false,false,300));
        Assert.Equal(Step.Stop,gate.Next(Dialog,true,true,true,true,true,6050));
    }

    [Fact]
    public void Reused_address_changed_window_or_unrelated_prompt_never_authorizes_delete()
    {
        Assert.True(TwDeleteDialog.ParentMatches(0,121));
        Assert.True(TwDeleteDialog.ParentMatches(121,121));
        Assert.False(TwDeleteDialog.ParentMatches(120,121));
        Assert.False(TwDeleteDialog.ParentMatches(0,0));
        Assert.Equal(Step.Stop,new TwConsentGate().Next(Dialog,false,true,true,true,true,0));
        Assert.Equal(Step.Stop,new TwConsentGate().Next(Dialog,true,false,true,true,true,0));
        foreach(var changed in new[]{Dialog with{Window=22},Dialog with{Id=136},Dialog with{Parent=122},
            Dialog with{Check=0},Dialog with{Check=24},Dialog with{Yes=29},Dialog with{Body="other"},Dialog with{Label=ConvertLabel}})
        {
            var gate=new TwConsentGate();
            Assert.Equal(Step.Wait,gate.Next(Dialog,true,true,true,false,false,0));
            Assert.Equal(Step.Check,gate.Next(Dialog,true,true,true,false,false,180));
            Assert.Equal(Step.Stop,gate.Next(changed,true,true,true,true,true,410));
        }
    }

    [Fact]
    public void Only_the_original_checkbox_event_from_the_same_addon_is_eligible()
    {
        AtkUnitBase addon=default, other=default;
        AtkComponentCheckBox check=default;
        AtkComponentNode owner=default;
        AtkResNode* node=(AtkResNode*)&owner;
        AtkResNode** nodes=stackalloc AtkResNode*[1];
        nodes[0]=node;
        addon.UldManager.NodeList=nodes;
        addon.UldManager.NodeListCount=1;
        owner.Type=(NodeType)1005;
        owner.NodeFlags=NodeFlags.Visible;
        owner.Component=(AtkComponentBase*)&check;
        check.OwnerNode=&owner;
        Assert.True(TwDeleteDialog.Control(&addon,owner.Component,out bool visible) && visible);
        Assert.False(TwDeleteDialog.Control(&other,owner.Component,out _));
        AtkEvent evt=default;
        evt.Node=node;
        evt.Listener=(AtkEventListener*)&addon;
        evt.State.EventType=AtkEventType.ButtonClick;
        owner.AtkEventManager.Event=&evt;
        Assert.True(TwDeleteDialog.FindClick(&addon,node)==&evt);
        Assert.True(TwDeleteDialog.FindClick(&other,node)==null);
        evt.State.EventType=AtkEventType.ButtonPress;
        Assert.True(TwDeleteDialog.FindClick(&addon,node)==null);
        evt.State.EventType=AtkEventType.ButtonClick;
        AtkEvent second=evt;
        evt.NextEvent=&second;
        Assert.True(TwDeleteDialog.FindClick(&addon,node)==null);
        evt.NextEvent=&evt;
        Assert.True(TwDeleteDialog.FindClick(&addon,node)==null);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Consent_cannot_outlive_a_changed_save_or_be_reused_on_another_run(int slot)
    {
        SaveSlotSnapshot Row(int index,string floor,string job)
        {
            var labels=new TwSaveLabels("從頭開始","失敗","完成");
            var nodes=new List<TwRowLabel>{new(8,3,2,floor)};
            if (job!="")nodes.Add(new(13,3,2,job));
            Assert.True(TwRowPolicy.Select(2,index,false,labels,nodes,out var row,out _,true));
            return row;
        }
        int sibling=1-slot;
        var initial=new SaveSlotSnapshot[2];
        initial[slot]=Row(slot,"從頭開始","");
        initial[sibling]=Row(sibling,"21層","吟遊詩人");
        var proof=CreatedSaveProof.AfterSelection(2,slot,1,72,31,initial,true)!;
        Assert.True(proof.ConfirmDuty(2,1,(72,31),true));
        var clicked=initial.ToArray();
        clicked[slot]=Row(slot,"11層","機工士");
        var live=clicked.ToArray();
        bool Valid()=>GenericDeleteSaveFlow.SameRequestedSave(proof,2,slot,clicked,live,(72,31));
        Assert.True(Valid());
        var gate=new TwConsentGate();
        Assert.Equal(Step.Wait,gate.Next(Dialog,true,true,true,false,false,0));
        Assert.Equal(Step.Check,gate.Next(Dialog,true,true,true,false,false,200));
        Assert.False(GenericDeleteSaveFlow.SameRequestedSave(null,2,slot,clicked,live,(72,31)));
        Assert.False(GenericDeleteSaveFlow.SameRequestedSave(proof,2,sibling,clicked,live,(72,31)));
        Assert.False(GenericDeleteSaveFlow.SameRequestedSave(proof,1,slot,clicked,live,(72,31)));
        Assert.False(GenericDeleteSaveFlow.SameRequestedSave(proof,2,slot,clicked,live,(73,31)));
        Assert.False(GenericDeleteSaveFlow.SameRequestedSave(proof,2,slot,clicked,live,(72,23)));
        live[slot]=Row(slot,"11層","吟遊詩人");
        Assert.False(Valid());
        live[slot]=Row(slot,"1層","機工士");
        Assert.False(Valid());
        live[slot]=clicked[slot];
        live[sibling]=Row(sibling,"31層","吟遊詩人");
        Assert.False(Valid());
        live[sibling]=clicked[sibling];
        Assert.True(Valid());
        Assert.Equal(Step.Submit,gate.Next(Dialog,true,true,true,true,true,450));
        proof.Consume();
        Assert.False(Valid());
    }

    [Fact]
    public void The_visible_caption_must_belong_to_the_delete_prompt()
    {
        var words=TwResetText.Parse(Template(),Label,Arm,Armor)!;
        AtkUnitBase dialog=default;
        AtkTextNode text=default;
        text.Type=NodeType.Text;
        text.NodeFlags=NodeFlags.Visible;
        var bytes=stackalloc byte[100];
        int n=Encoding.UTF8.GetBytes(Label,new Span<byte>(bytes,99));
        bytes[n]=0;
        text.NodeText.StringPtr=bytes;
        text.NodeText.BufSize=100;
        text.NodeText.BufUsed=n+1;
        text.NodeText.StringLength=n;
        AtkComponentCheckBox box=default;
        box.ButtonTextNode=&text;
        Assert.True(TwDeleteDialog.TryLabel(&dialog,&box,words,out var value));
        Assert.Equal(Label,value);
        box.ButtonTextNode=null;
        var nodes=stackalloc AtkResNode*[1];nodes[0]=(AtkResNode*)&text;
        dialog.UldManager.NodeList=nodes;
        dialog.UldManager.NodeListCount=1;
        Assert.True(TwDeleteDialog.TryLabel(&dialog,&box,words,out _));
        text.NodeFlags=0;
        Assert.False(TwDeleteDialog.TryLabel(&dialog,&box,words,out _));
    }
}
#endif
