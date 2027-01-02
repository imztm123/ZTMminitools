#nullable enable
using System;
using System.Text.Json;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Runtime.Lobby;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.Interop;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Xunit;
using A=DeepDungeon.Fsd.Dalamud.Runtime.Lobby.RejoinAction;
using P=DeepDungeon.Fsd.Dalamud.Runtime.Lobby.RejoinPhase;
using D=DeepDungeon.Fsd.Dalamud.Runtime.Lobby.LobbyPrompt;

namespace FsdInteractionChecks;

[Collection("Language")]
public sealed class LobbyReconnectTests
{
    private static readonly LoginCharacter Target=new(9007199254740993,1042);
    private static readonly LobbyChoice Row=new(Target.Id,Target.World,3,"Example Name");
    private static readonly LobbyView Title=new(Title:true);
    private static readonly LobbyView List=new(List:true,World:Target.World,Destination:Target.World,Choice:Row);
    private static readonly LobbyView Yes=List with {Prompt=D.Login, Selected=Target.Id};
    private static readonly LobbyView Queue=new(Queued:true);
    private static readonly LobbyView Drop=new(Prompt:D.Connection);

    private static LobbyLoginPlan Begin(bool online=false)
    {
        var p=new LobbyLoginPlan();
        p.Setup(Target,online,online?Target.Id:0,0);
        return p;
    }
    private static LobbyLoginPlan Selected()
    {
        var p=Begin();
        Assert.Equal(A.Start,p.Tick(Title,true,0));
        Assert.Equal(A.None,p.Tick(Title,true,50));
        Assert.Equal(A.None,p.Tick(List,true,900));
        Assert.Equal(A.Select,p.Tick(List,true,1400));
        return p;
    }

    [Fact]
    public void Old_settings_are_inert_and_the_two_toggles_roundtrip_independently()
    {
        var c=JsonSerializer.Deserialize<FsdSettings>("{}")!;
        Assert.False(c.AutoLoginOnTitle);
        Assert.False(c.KeepClientOnLobbyError);
        Assert.Empty(c.LobbyCharacterId);
        foreach(bool login in new[]{true,false})
        foreach(bool keep in new[]{true,false})
        {
            c.LobbyCharacterId=Target.Format();
            c.AutoLoginOnTitle=login;
            c.KeepClientOnLobbyError=keep;
            var copy=JsonSerializer.Deserialize<FsdSettings>(JsonSerializer.Serialize(c))!;
            Assert.Equal(login,copy.AutoLoginOnTitle);
            Assert.Equal(keep,copy.KeepClientOnLobbyError);
            Assert.True(LoginCharacter.TryRead(copy.LobbyCharacterId,out var restored));
            Assert.Equal(Target,restored);
        }
        var p=new LobbyLoginPlan();
        foreach(var view in new[]{Title,List,Yes,Drop,Queue})
            Assert.Equal(A.None,p.Tick(view,true,1000));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("-1")]
    [InlineData("0")]
    [InlineData("18446744073709551615")]
    [InlineData("18446744073709551616")]
    [InlineData("1@0")]
    [InlineData("4@65536")]
    [InlineData("4@")]
    [InlineData("4@1@2")]
    [InlineData("Game Account")]
    [InlineData("1234.56")]
    public void Malformed_character_never_means_first_slot(string? value)
    {
        Assert.False(LoginCharacter.TryRead(value,out var target));
        var p=new LobbyLoginPlan();
        p.Setup(target,false,0,0);
        Assert.Equal(A.None,p.Tick(Title,true,2000));
        Assert.Equal(P.Off,p.Phase);
    }

    [Fact]
    public void Typed_content_id_keeps_integer_precision()
    {
        Assert.True(LoginCharacter.TryRead("9007199254740993",out var result));
        Assert.Equal(Target.Id,result.Id);
        Assert.Equal(0,result.World);
    }

    [Fact]
    public void Title_login_does_not_absorb_logout_or_take_a_different_role()
    {
        var p=Selected();
        Assert.Equal(A.Confirm,p.Tick(Yes,false,2000));
        Assert.Equal(A.None,p.Tick(Yes,false,3000));
        p.Online(Target.Id,4000);
        Assert.Equal(P.Online,p.Phase);
        p.Offline(false,5000);
        for(int i=0;i<300;i++) Assert.Equal(A.None,p.Tick(Title,true,5000+i*1000));
        Assert.Equal(P.Manual,p.Phase);
        p.Online(777,400000);
        p.Offline(true,402000);
        Assert.Equal(P.Stopped,p.Phase);
        Assert.Equal(A.None,p.Tick(Drop,true,402500));
    }

    [Fact]
    public void A_disconnect_does_not_require_lobby_protection_to_reselect_the_character()
    {
        var p=Begin(true);
        p.Offline(true,0);
        Assert.Equal(A.None,p.Tick(Title,false,100));
        Assert.Equal(A.Start,p.Tick(Title,false,2100));
        Assert.Equal(A.None,p.Tick(List,false,3600));
        Assert.Equal(A.Select,p.Tick(List,false,4000));
        Assert.Equal(A.Confirm,p.Tick(Yes,false,4400));
        p.Online(Target.Id,5500);
        Assert.False(p.Running);
        p.Offline(false,6000);
        Assert.Equal(A.Acknowledge,p.Tick(Drop,false,6100));
        Assert.Equal(A.None,p.Tick(Drop,false,6800));
        Assert.Equal(A.Start,p.Tick(Title,false,13000));
    }

    [Fact]
    public void Loading_switching_and_duplicate_world_do_not_reuse_a_previous_row()
    {
        var p=Begin();
        p.Tick(Title,true,0);
        var different=new LobbyView(List:true,World:82,Destination:Target.World,WorldIndex:1);
        Assert.Equal(A.World,p.Tick(different,true,1600));
        Assert.Equal(A.None,p.Tick(different,true,2600));
        Assert.Equal(A.None,p.Tick(List,true,3500));
        Assert.Equal(A.None,p.Tick(List with {Choice=Row with {Slot=4}},true,3900));
        Assert.Equal(A.None,p.Tick(List,true,4000));
        Assert.Equal(A.Select,p.Tick(List,true,4360));
        Assert.Equal(A.None,p.Tick(Yes with {World=82},true,4900));
        Assert.Equal(P.Stopped,p.Phase);
        var other=Begin();
        other.Tick(Title,true,0);
        Assert.Equal(A.None,other.Tick(different with {WorldIndex=-1},true,20500));
        Assert.Equal(P.Stopped,other.Phase);
    }

    [Theory,InlineData(true),InlineData(false)]
    public void Profile_specific_callbacks_stop_as_soon_as_login_appears(bool legacy)
    {
        var p=Selected();
        Assert.Equal(legacy?A.RefreshRow:A.None,p.Tick(List,true,1690,legacy));
        Assert.Equal(legacy?A.Reselect:A.None,p.Tick(List,true,1990,legacy));
        Assert.Equal(A.None,p.Tick(List,true,2600,legacy));
        Assert.Equal(A.Confirm,p.Tick(Yes,true,3100,legacy));
        Assert.Equal(A.None,p.Tick(Yes,true,3600,legacy));
        var direct=Selected();
        Assert.Equal(A.Confirm,direct.Tick(Yes,true,1680,legacy));
        Assert.Equal(A.None,direct.Tick(List,true,2300,legacy));
    }

    [Fact]
    public void Version_specific_menu_flow_and_confirmed_api15_selection()
    {
#if DDH_TW
        Assert.True(LobbyAssistant.UseListRefresh);
#else
        Assert.False(LobbyAssistant.UseListRefresh);
#endif
        var p=Selected();
        Assert.Equal(A.None,p.Tick(List with {Selected=42},true,2060));
        var q=Selected();
        Assert.Equal(A.SubmitSelected,q.Tick(List with {Selected=Target.Id},true,2110));
        Assert.Equal(A.None,q.Tick(List with {Selected=Target.Id},true,3000));
    }

    [Fact]
    public void A_queue_can_last_hours_and_a_drop_reenters_the_exact_character()
    {
        var p=Selected();
        p.Tick(Yes,true,2000);
        for(int i=0;i<7200;i++) Assert.Equal(A.None,p.Tick(Queue,true,2500+1000L*i));
        Assert.Equal(P.Queued,p.Phase);
        Assert.Equal(A.None,p.Tick(new(Prompt:D.Queue),true,7203000));
        Assert.Equal(A.Acknowledge,p.Tick(Drop,true,7203600));
        Assert.Equal(A.None,p.Tick(Drop,true,7204600));
        Assert.Equal(A.None,p.Tick(Title,true,7205500));
        Assert.Equal(A.Start,p.Tick(Title,true,7208800));
        Assert.Equal(A.None,p.Tick(List,true,7209800));
        Assert.Equal(A.Select,p.Tick(List,true,7210200));
        Assert.Equal(A.Confirm,p.Tick(Yes,true,7210500));
        p.Online(Target.Id,7214000);
        Assert.Equal(0,p.Attempts);
    }

    [Fact]
    public void Queue_position_zero_does_not_cancel_a_slot_or_reenter_during_loading()
    {
        var p=Selected();
        p.Tick(Queue,true,1600);
        for(int i=0;i<10;i++)
        {
            Assert.Equal(A.None,p.Tick(default,true,1900+200*i));
            Assert.Equal(A.None,p.Tick(Queue,true,2000+200*i));
        }
        Assert.Equal(A.None,p.Tick(Title,true,4200));
        Assert.Equal(A.None,p.Tick(Title,true,6400));
        Assert.Equal(P.Retry,p.Phase);
        Assert.Equal(A.Start,p.Tick(Title,true,11600));
    }

    [Fact]
    public void Unrelated_prompts_and_manually_cancelled_queues_are_untouched()
    {
        foreach(var surprise in new[]{new LobbyView(Prompt:D.Unexpected),Yes with {Selected=1},
            Yes with {Choice=Row with {Name="Other"}},Yes with {Choice=Row with {Slot=0}},
            Yes with {Choice=Row with {Id=Target.Id-1}},Yes with {Ambiguous=true}})
        {
            var p=Selected();
            Assert.Equal(A.None,p.Tick(surprise,true,3000));
            Assert.Equal(P.Stopped,p.Phase);
        }
        var cancel=Selected();
        cancel.Tick(Queue,true,2000);
        Assert.Equal(A.None,cancel.Tick(new(Prompt:D.Unexpected),true,3500));
        Assert.Equal(A.None,cancel.Tick(Title,true,59000));
        Assert.Equal(P.Stopped,cancel.Phase);
        Assert.Equal(A.None,Begin().Tick(Yes,true,0));
        Assert.Equal(A.None,Begin().Tick(Queue,true,0));
    }

    [Fact]
    public void Busy_server_and_recurring_disconnects_are_bounded()
    {
        var p=Begin();
        var error=new LobbyView(Prompt:D.LobbyError);
        for(int i=0;i<4;i++)
        {
            long now=i*30000;
            Assert.Equal(A.Start,p.Tick(Title,true,now));
            Assert.Equal(i==3?A.None:A.Acknowledge,p.Tick(error,true,now+2000));
            Assert.Equal(A.None,p.Tick(error,true,now+2500));
        }
        Assert.Equal(P.Stopped,p.Phase);
        Assert.Equal(A.None,p.Tick(Title,true,200000));
        var manual=Begin();
        Assert.Equal(A.None,manual.Tick(error,false,2000));
        Assert.Equal(P.Stopped,manual.Phase);
    }

    [Theory]
    [InlineData("要以登录吗？","要以小兔登录吗？","小兔")]
    [InlineData("要以登入嗎？","要以小兔登入嗎？","小兔")]
    [InlineData("Log in as ?","Log in as Test Player?","Test Player")]
    [InlineData("でログインしますか？","Test Playerでログインしますか？","Test Player")]
    public void Localized_question_needs_exact_character_and_full_template(string row,string question,string name)
    {
        Assert.True(LobbyMessages.Login(question,row,name));
        Assert.False(LobbyMessages.Login(question,row,name+"x"));
        Assert.False(LobbyMessages.Login("Cancel "+question,row,name));
        Assert.False(LobbyMessages.Login("确定要取消登录吗？",row,name));
        Assert.False(LobbyMessages.Login("Delete "+name+"?",row,name));
    }

    [Theory,InlineData(13001u),InlineData(13006u)]
    public unsafe void Only_known_lobby_failures_return_to_title(uint row)
    {
        AtkValue arg=default;
        arg.SetInt((int)row);
        Assert.True(LobbyErrorGuard.TryRedirect(&arg));
        Assert.Equal(16000u,arg.UInt);
        Assert.False(LobbyErrorGuard.TryRedirect(&arg));
        Assert.False(LobbyErrorGuard.TryRedirect(null));
        foreach(int other in new[]{13002,13100,13101,13200,13206,13209,90001,0,-1})
        {
            arg.SetInt(other);
            Assert.False(LobbyErrorGuard.TryRedirect(&arg));
            Assert.Equal(other,arg.Int);
        }
        arg=default; arg.UInt=row;
        Assert.False(LobbyErrorGuard.TryRedirect(&arg));
    }

    [Fact]
    public void Queue_numbers_and_error_codes_do_not_match_unrelated_dialogues()
    {
        const string msg="失去了与服务器的连接。";
        Assert.True(LobbyMessages.Message(msg+"\n(90002)",msg));
        Assert.False(LobbyMessages.Message(msg+" 取消",msg));
        Assert.False(LobbyMessages.Message("账号认证发生了错误。",msg));
        Assert.True(LobbyMessages.Queue("当前排队人数：1,025人","当前排队人数：人"));
        Assert.False(LobbyMessages.Queue("要取消登录吗？","当前排队人数：人"));
        Assert.False(LobbyMessages.Dropped(0));
        Assert.True(LobbyMessages.Dropped(90002));
    }

    [Fact]
    public void Settings_are_searchable_in_all_languages()
    {
        var before=DdhLanguage.Current;
        try
        {
            foreach(var lang in Enum.GetValues<UiLanguage>())
            {
                DdhLanguage.Select(new(),lang);
                Assert.True(FsdEngine.SearchContains("掉线重连","大厅错误保护"));
                Assert.True(FsdEngine.SearchContains("Content ID","自动登录"));
                Assert.True(FsdEngine.SearchContains("自動登入","自动登录"));
            }
        }
        finally { DdhLanguage.Select(new(),before); }
    }

    [Fact]
    public unsafe void Native_character_list_in_this_sdk_uses_ID_not_name_or_stale_index()
    {
        AgentLobby agent=default;
        agent.WorldId=Target.World;
        CharaSelectCharacterEntry first=default, actual=default;
        first.ContentId=Target.Id+1;
        first.NameString=Row.Name;
        actual.NameString=Row.Name;
        actual.ContentId=Target.Id;
        first.CurrentWorldId=first.HomeWorldId=actual.CurrentWorldId=actual.HomeWorldId=agent.WorldId;
        Pointer<CharaSelectCharacterEntry>* entries=stackalloc Pointer<CharaSelectCharacterEntry>[4];
        entries[0]=&first;
        entries[1]=default;
        entries[2]=default;
        entries[3]=&actual;
        ref var roster=ref agent.LobbyData.CharaSelectEntries;
        roster.First=entries;
        roster.Last=roster.End=entries+4;
        var view=LobbyClientUi.Roster(&agent,Target,true);
        Assert.Equal(Row,view.Choice);
        Assert.Equal(A.Select,Select(view));
        actual.LoginFlags=CharaSelectCharacterEntryLoginFlags.Locked;
        Assert.True(LobbyClientUi.Roster(&agent,Target,true).Ambiguous);
        actual.LoginFlags=CharaSelectCharacterEntryLoginFlags.None;
        entries[1]=&actual;
        Assert.True(LobbyClientUi.Roster(&agent,Target,true).Ambiguous);
        entries[3]=default;
        Assert.Equal(1,LobbyClientUi.Roster(&agent,Target,true).Choice.Slot);
        entries[1]=default;
        Assert.False(LobbyClientUi.Roster(&agent,Target,true).Choice.Matches(Target.Id));
        static A Select(LobbyView sample)
        {
            var p=Begin();
            p.Tick(Title,true,0);
            p.Tick(sample,true,1000);
            return p.Tick(sample,true,1500);
        }
    }

    [Theory]
    [InlineData((int)A.Start,4,1,0)]
    [InlineData((int)A.World,25,3,0)]
    [InlineData((int)A.Select,21,2,0)]
    [InlineData((int)A.RefreshRow,29,3,0)]
    [InlineData((int)A.Reselect,21,2,0)]
    [InlineData((int)A.Confirm,0,1,3)]
    [InlineData((int)A.SubmitSelected,0,1,3)]
    public unsafe void Menu_parameters_match_local_UI_reference(int action,int code,int size,int kind)
    {
        var msg=LobbyClientUi.MenuEvent((A)action);
        Assert.Equal((code,size,(ulong)kind),msg);
        AtkValue* values=stackalloc AtkValue[3];
        LobbyClientUi.WriteMenu(values,size,code,7);
        Assert.Equal(code,values[0].Int);
        if (size==3) Assert.Equal(0,values[1].Int);
        if (size>=2) Assert.Equal(7,values[size-1].Int);
        for(int i=0;i<size;i++) Assert.Equal("Int",values[i].Type.ToString());
    }

}
