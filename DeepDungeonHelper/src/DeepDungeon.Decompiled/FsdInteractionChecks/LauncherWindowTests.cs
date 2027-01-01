#nullable enable
using System;
using System.Numerics;
using System.Text.Json;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Runtime;
using NewFolder3;
using Xunit;

namespace FsdInteractionChecks;

public sealed class LauncherWindowTests
{
    [Fact]
    public void Existing_profiles_enable_the_in_game_icon_without_changing_the_desktop_overlay()
    {
        var s=JsonSerializer.Deserialize<FsdSettings>("{\"DesktopOverlayEnabled\":false}")!;
        Assert.True(s.LauncherEnabled);
        Assert.False(s.DesktopOverlayEnabled);
        s.LauncherEnabled=false;
        s.DesktopOverlayEnabled=true;
        s.LauncherX=.7f; s.LauncherY=.85f;
        var saved=JsonSerializer.Deserialize<FsdSettings>(JsonSerializer.Serialize(s))!;
        Assert.True(saved.DesktopOverlayEnabled);
        Assert.False(saved.LauncherEnabled);
        Assert.Equal(.7f,saved.LauncherX);
        Assert.Equal(.85f,saved.LauncherY);
    }

    [Fact]
    public void A_click_toggles_the_existing_panel_but_drag_never_does_even_when_returning_to_the_start()
    {
        var g=new LauncherGesture();
        var min=new Vector2(10,20);
        var extent=new Vector2(800,600);
        g.Press(new(50,50),new(42,42));
        g.Move(new(52,51),min,extent,5);
        Assert.True(g.Release(true));
        Assert.False(g.Release(true));
        g.Press(new(50,50),new(42,42));
        g.Move(new(-100,800),min,extent,5);
        Assert.Equal(new Vector2(10,620),g.Position);
        g.Move(new(50,50),min,extent,5);
        Assert.False(g.Release(true));
        g.Press(new(50,50),new(42,42));
        g.Cancel();
        Assert.False(g.Release(true));
    }

    [Fact]
    public void Position_is_relative_to_the_game_viewport_and_returns_onscreen_after_a_resolution_change()
    {
        Vector2 oldMin=new(-1900,50),extent=new(1800,1000),newMin=new(5,8),small=new(540,320);
        var saved=LauncherGesture.Normalize(new(-100,1050),oldMin,extent);
        Assert.Equal(Vector2.One,saved);
        Assert.Equal(newMin+small,LauncherGesture.Restore(saved,newMin,small,18));
        foreach (var invalid in new[] { float.NaN, -1, 3, float.PositiveInfinity })
        {
            var reset=LauncherGesture.Restore(new(invalid,.5f),newMin,small,18);
            Assert.InRange(reset.X,newMin.X,newMin.X+small.X);
            Assert.InRange(reset.Y,newMin.Y,newMin.Y+small.Y);
        }
    }
}