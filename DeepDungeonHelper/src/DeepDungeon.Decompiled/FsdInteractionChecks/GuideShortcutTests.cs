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
}
