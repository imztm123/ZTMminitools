#nullable enable
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Runtime;
using NewFolder3;
using Xunit;
using Key = Dalamud.Bindings.ImGui.ImGuiKey;
using Slot = NewFolder3.GuideShortcut;

namespace FsdInteractionChecks;

[Collection("Language")]
public sealed class GuideShortcutTests
{
    [Fact]
    public void A_binding_is_optional_and_round_trips_without_the_hide_state()
    {
        var cfg = new Configuration();
        var keys = new GuideShortcuts(cfg);
        Assert.Equal(Slot.None,keys.Resolve(0,Key.F6,0,true,true,false,false));
        Assert.True(keys.Assign(Slot.Screenshot,Key.F6,5));
        Assert.True(keys.Assign(Slot.Height,Key.F7,1));
        var saved = System.Text.Json.JsonSerializer.Serialize(cfg);
        var loaded = System.Text.Json.JsonSerializer.Deserialize<Configuration>(saved)!;
        Assert.Equal((int)Key.F6,loaded.ScreenshotKey);
        Assert.Equal(5,loaded.ScreenshotModifiers);
        Assert.Equal((int)Key.F7,loaded.HeightKey);
        Assert.Equal(1,loaded.HeightModifiers);
        Assert.DoesNotContain("ScreenshotMode",saved);
        Assert.DoesNotContain("HideNames",saved);
        Assert.Equal("Ctrl+Alt+F6",GuideShortcuts.KeyLabel(Key.F6,5));
    }

    [Fact]
    public void Both_conflicts_rejected_and_old_collision_keeps_height_priority()
    {
        var cfg = new Configuration();
        var keys = new GuideShortcuts(cfg);
        Assert.True(keys.Assign(Slot.Height,Key.F8,1));
        Assert.True(keys.Assign(Slot.Screenshot,Key.F8,2));
        Assert.False(keys.Assign(Slot.Height,Key.F8,2));
        Assert.False(keys.Assign(Slot.Screenshot,Key.F8,1));
        Assert.Equal(1,cfg.HeightModifiers);
        Assert.Equal(2,cfg.ScreenshotModifiers);
        Assert.Equal(Slot.Screenshot,keys.Resolve(1,Key.F8,2,true,true,false,false));
        cfg.ScreenshotModifiers=1;
        Assert.True(keys.Conflicting);
        Assert.Equal(Slot.Height,keys.Resolve(2,Key.F8,1,true,true,false,false));
        Assert.True(keys.Assign(Slot.Screenshot,Key.None,1));
        Assert.False(keys.Conflicting);
        Assert.Equal(0,cfg.ScreenshotKey);
        Assert.Equal(0,cfg.ScreenshotModifiers);
        Assert.Equal(1,cfg.HeightModifiers);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void Key_down_edges_with_exact_modifiers_only(int mods)
    {
        var keys = new GuideShortcuts(new());
        Assert.True(keys.Assign(Slot.Screenshot,Key.S,mods));
        for(int i=0;i<16;i++)
            Assert.Equal(i==mods ? Slot.Screenshot : Slot.None,keys.Resolve(i,Key.S,i,true,true,false,false));
        Assert.Equal(Slot.None,keys.Resolve(20,Key.S,mods,true,true,true,false));
        Assert.Equal(Slot.None,keys.Resolve(21,Key.S,mods,true,true,false,true));
        Assert.Equal(Slot.None,keys.Resolve(22,Key.S,mods,true,false,false,false));
        Assert.Equal(Slot.Screenshot,keys.Resolve(23,Key.S,mods,true,true,false,false));
        Assert.Equal(Slot.None,keys.Resolve(23,Key.S,mods,true,true,false,false));
        Assert.Equal(Slot.None,keys.Resolve(24,Key.S,mods,false,true,false,false));
        Assert.Equal(Slot.Screenshot,keys.Resolve(25,Key.S,mods,true,true,false,false));
    }

    [Fact]
    public void Typing_in_game_chat_unknown_native_focus_and_foreign_windows_block()
    {
        int probes = 0;
        bool? Probe(){probes++;return false;}
        Assert.False(ScreenshotMode.KeyboardAllowed(false,true,true,false,Probe));
        Assert.False(ScreenshotMode.KeyboardAllowed(true,false,true,false,Probe));
        Assert.False(ScreenshotMode.KeyboardAllowed(true,true,false,false,Probe));
        Assert.False(ScreenshotMode.KeyboardAllowed(true,true,true,true,Probe));
        Assert.Equal(0,probes);
        Assert.False(ScreenshotMode.KeyboardAllowed(true,true,true,false,()=>true));
        Assert.False(ScreenshotMode.KeyboardAllowed(true,true,true,false,()=>null));
        Assert.False(ScreenshotMode.KeyboardAllowed(true,true,true,false,()=>throw new InvalidOperationException()));
        Assert.True(ScreenshotMode.KeyboardAllowed(true,true,true,false,Probe));
        Assert.Equal(1,probes);
    }

    [Fact]
    public void Capturing_cancelling_and_assigning_block_both_actions_through_the_next_frame()
    {
        var keys = new GuideShortcuts(new());
        Assert.True(keys.Assign(Slot.Screenshot,Key.F8,0));
        Assert.True(keys.Assign(Slot.Height,Key.H,0));
        foreach (var key in new[] { Key.PrintScreen, Key.LeftCtrl, Key.Escape, Key.LeftShift,
            Key.Menu, Key.GamepadBack, (Key)9999 })
            Assert.False(keys.Assign(Slot.Screenshot,key,0));
        int t=10;
        foreach (var capture in new[] {Slot.Screenshot,Slot.Height,Slot.None})
        {
            keys.Capture(capture,t);
            for(int i=t;i<=t+1;i++)
            foreach (var key in new[]{Key.F8,Key.H})
                Assert.Equal(Slot.None,keys.Resolve(i,key,0,true,true,false,false));
            t+=2;
        }
        Assert.Equal(Slot.Height,keys.Resolve(t,Key.H,0,true,true,false,false));
        Assert.Equal(Slot.Screenshot,keys.Resolve(t+1,Key.F8,0,true,true,false,false));
    }

    [Fact]
    public void Three_languages_three_themes_and_direct_search()
    {
        foreach (string term in new[] {"截图","截圖","姓名板","玩家ID","隐藏名字","快捷键","熱鍵","screenshot","NAMEPLATE","privacy"})
            Assert.True(FsdEngine.SearchContains(term,"截图模式"));
        var original = DdhLanguage.Current;
        var theme = GuideTheme.CurrentId;
        try
        {
            foreach (var id in new[]{GuideTheme.DefaultId,GuideTheme.PaperId,GuideTheme.BlockId})
            foreach (var language in Enum.GetValues<UiLanguage>())
            {
                DdhLanguage.Select(new(),language);
                GuideTheme.SelectTheme(id);
                string title = DdhLanguage.Text("截图模式","Screenshot mode");
                Assert.Equal(title,ScreenshotControls.Title);
                Assert.True(FsdEngine.SearchContains(title,"截图模式"));
                Assert.Contains(language switch {UiLanguage.Traditional=>"目標欄", UiLanguage.English=>"target bar", _=>"目标栏"},
                    ScreenshotControls.Privacy(language));
            }
        }
        finally { DdhLanguage.Select(new(),original); GuideTheme.SelectTheme(theme); }
    }
    [Theory]
    [InlineData(Key.A,0x41)]
    [InlineData(Key.Key0,0x30)]
    [InlineData(Key.F6,0x75)]
    [InlineData(Key.F12,0x7b)]
    [InlineData(Key.Keypad7,0x67)]
    [InlineData(Key.Home,0x24)]
    [InlineData(Key.RightArrow,0x27)]
    [InlineData(Key.GraveAccent,0xc0)]
    [InlineData(Key.Escape,0x1b)]
    public void Capture_reads_and_consumes_only_the_key_being_bound(Key key,int vk)
    {
        var cfg=new Configuration();
        var keys=new GuideShortcuts(cfg);
        Assert.Equal(vk,GuideShortcuts.VirtualCode(key));
        keys.Capture(Slot.Screenshot,10);
        int consumed=0;
        keys.Listen(1000,0,false);
        keys.ReadGame(1001,k=>k==vk?3:0,k=>consumed=k,()=>true);
        Assert.Equal(vk,consumed);
        Assert.Equal(key,keys.TakeEdge(Slot.Screenshot,out var mods));
        Assert.Equal(0,mods);
        Assert.Equal(Key.None,keys.TakeEdge(Slot.Screenshot,out _));
        Assert.Equal(Slot.None,keys.Resolve(11,key,0,true,true,false,false));
        Assert.Equal(0,cfg.ScreenshotKey);
        keys.ReadGame(1002,k=>k==vk?9:0,_=>{},()=>true);
        Assert.Equal(Key.None,keys.TakeEdge(Slot.Screenshot,out _));
    }

    [Fact]
    public void Only_down_bit_requires_a_fresh_edge_and_a_closed_picker_expires()
    {
        var keys=new GuideShortcuts(new());
        keys.Capture(Slot.Height,1);
        keys.Listen(1000,0,false);
        bool down=true;int consumed=0;
        void Tick(int t)=>keys.ReadGame(t,k=>k==0x50 && down?1:0,k=>consumed++,()=>true);
        Tick(1001);
        Assert.Equal(Key.None,keys.TakeEdge(Slot.Height,out _));
        down=false; Tick(1002);
        down=true; Tick(1003);
        Assert.Equal(Key.P,keys.TakeEdge(Slot.Height,out _));
        Assert.Equal(1,consumed);
        Tick(1350);
        Assert.Equal(1,consumed);
        Assert.Equal(Key.None,keys.TakeEdge(Slot.Height,out _));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void Game_keys_match_the_exact_chord_and_leave_chat_and_other_bindings_alone(int expected)
    {
        var keys=new GuideShortcuts(new());
        Assert.True(keys.Assign(Slot.Screenshot,Key.K,expected));
        int consumed=0;
        int mods=0;
        int Read(int k)=>k switch
        {
            0x11=>mods&1,
            0x10=>(mods>>1)&1,
            0x12=>(mods>>2)&1,
            0x4b=>3,
            _=>throw new InvalidOperationException("Unrelated key read outside capture")
        };
        keys.Listen(100,expected,true);
        keys.ReadGame(101,Read,_=>consumed++,()=>true);
        keys.Listen(102,expected,false);
        keys.ReadGame(103,Read,_=>consumed++,()=>false);
        Assert.Equal(0,consumed);
        Assert.Equal(Key.None,keys.TakeEdge(Slot.None,out _));
        mods=expected^1;
        keys.ReadGame(104,Read,_=>consumed++,()=>true);
        Assert.Equal(0,consumed);
        Assert.Equal(Key.None,keys.TakeEdge(Slot.None,out _));
        keys.ReadGame(105,_=>0,_=>consumed++,()=>true);
        mods=expected;
        keys.ReadGame(106,Read,k=>{Assert.Equal(0x4b,k);consumed++;},()=>true);
        Assert.Equal(1,consumed);
        Assert.Equal(Key.K,keys.TakeEdge(Slot.None,out var observed));
        Assert.Equal(expected,observed);
        keys.ReadGame(107,Read,k=>consumed++,()=>true);
        Assert.Equal(Key.None,keys.TakeEdge(Slot.None,out _));
        keys.ReadGame(108,_=>4,k=>consumed++,()=>true);
        keys.ReadGame(109,Read,k=>consumed++,()=>true);
        Assert.Equal(Key.K,keys.TakeEdge(Slot.None,out _));
    }

    [Fact]
    public void Capture_can_be_cancelled_without_swallowing_unrelated_game_keys()
    {
        var keys=new GuideShortcuts(new());
        int consumed=0;
        keys.Capture(Slot.Screenshot,100);
        keys.Listen(100,1,false);
        keys.ReadGame(101,k=>k==0x42?3:-1,k=>consumed++,()=>true);
        Assert.Equal(Key.B,keys.TakeEdge(Slot.Screenshot,out int mods));
        Assert.Equal(1,mods);
        keys.Capture(Slot.None,101);
        keys.ReadGame(102,_=>0,k=>consumed++,()=>true);
        keys.ReadGame(103,_=>3,k=>consumed++,()=>true);
        Assert.Equal(1,consumed);
        Assert.Equal(Key.None,keys.TakeEdge(Slot.None,out _));
    }


    [Theory,InlineData(-7f),InlineData(11f),InlineData(-4.5f)]
    public void Height_preset_round_trip_from_ground(float preset)
    {
        float v=0;
        for(int i=0;i<12;i++)
        {
            v=YAxisAdjustController.ToggleHeight(v,preset);
            Assert.Equal(i%2==0?preset:0,v);
        }
        Assert.Equal(0,YAxisAdjustController.ToggleHeight(preset,preset));
        Assert.Equal(preset,YAxisAdjustController.ToggleHeight(preset,float.NaN));
        Assert.Equal(0,YAxisAdjustController.ToggleHeight(preset,0));
    }

    [Fact]
    public void Manual_shortcut_is_optional_and_does_not_steal_other_chords()
    {
        var cfg=new Configuration();
        var keys=new GuideShortcuts(cfg);
        Assert.Equal(0,cfg.ManualKey);
        Assert.True(keys.Assign(Slot.Height,Key.F8,0));
        Assert.True(keys.Assign(Slot.Screenshot,Key.F8,1));
        Assert.False(keys.Assign(Slot.Manual,Key.F8,0));
        Assert.False(keys.Assign(Slot.Manual,Key.F8,1));
        Assert.True(keys.Assign(Slot.Manual,Key.F8,3));
        Assert.False(keys.Assign(Slot.Height,Key.F8,3));
        Assert.False(keys.Assign(Slot.Screenshot,Key.F8,3));
        Assert.Equal(Slot.Manual,keys.Resolve(12,Key.F8,3,true,true,false,false));
        Assert.Equal(Slot.None,keys.Resolve(12,Key.F8,3,true,true,false,false));
        Assert.Equal(Slot.None,keys.Resolve(13,Key.F8,3,true,false,false,false));
        Assert.Equal(Slot.None,keys.Resolve(14,Key.F8,3,true,true,true,false));
        var loaded=System.Text.Json.JsonSerializer.Deserialize<Configuration>(
            System.Text.Json.JsonSerializer.Serialize(cfg))!;
        Assert.Equal((int)Key.F8,loaded.ManualKey);
        Assert.Equal(3,loaded.ManualModifiers);
        Assert.True(keys.Assign(Slot.Manual,Key.None,0));
        Assert.Equal(0,cfg.ManualKey);
        Assert.Equal(Slot.Height,keys.Resolve(15,Key.F8,0,true,true,false,false));
        Assert.Equal(Slot.Screenshot,keys.Resolve(16,Key.F8,1,true,true,false,false));
        Assert.True(FsdEngine.SearchContains("接管快捷键","快捷指令"));
    }

    [Theory,InlineData(true),InlineData(false)]
    public void One_native_edge_per_press_and_no_consumption_out_of_scope(bool manual)
    {
        var cfg=new Configuration();
        var keys=new GuideShortcuts(cfg);
        var slot=manual?Slot.Manual:Slot.Height;
        Assert.True(keys.Assign(slot,Key.H,0));
        keys.Listen(1000,0,false);
        int count=0;
        void Tick(long t,int state)=>keys.ReadGame(t,k=>k==0x48?state:0,_=>count++,()=>true);
        keys.SetScopes(false,false);
        Tick(1001,3);
        Assert.Equal(0,count);
        keys.SetScopes(manual,!manual);
        Tick(1010,0);Tick(1020,3);
        Assert.Equal(Key.H,keys.TakeEdge(Slot.None,out _));
        Tick(1030,1);Tick(1040,1);
        Assert.Equal(Key.None,keys.TakeEdge(Slot.None,out _));
        Tick(1050,0);Tick(1060,3);
        Assert.Equal(Key.H,keys.TakeEdge(Slot.None,out _));
        Tick(1500,3);
        Assert.Equal(Key.None,keys.TakeEdge(Slot.None,out _));
    }

}
