#nullable enable
using System;
using System.Text.Json;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

[Collection("Language")]
public sealed class EntranceNoticeTests
{
    private sealed class Store(FsdSettings settings) : IFsdSettingsStore
    {
        internal bool Reject;
        internal int Saves;
        internal string? Snapshot;
        public FsdSettings Load() => settings;
        public void Refresh(FsdSettings value) { }
        public void Save(FsdSettings value)
        {
            if(Reject)throw new InvalidOperationException("read-only");
            Snapshot=JsonSerializer.Serialize(value);
            Saves++;
        }
    }

    [Fact]
    public void Old_inline_tip_does_not_hide_the_new_page_or_switch_to_quick_travel()
    {
        var settings=JsonSerializer.Deserialize<FsdSettings>("{\"EntranceTravelTipDismissed\":true}")!;
        var notice=new EntranceNotice();
        Assert.Equal(DeepDungeonTravelMode.Normal,settings.EntranceTravelMode);
        Assert.False(settings.SmartDiveTpEnabled);
        Assert.True(notice.ShouldShow(settings,true,false));
        notice.Close();
        Assert.False(notice.ShouldShow(settings,false,false));
        Assert.False(settings.EntranceTravelNoticeAcknowledged);
        Assert.True(notice.ShouldShow(settings,true,false));
    }

    [Fact]
    public void Disabled_or_busy_delays_display_and_does_not_acknowledge()
    {
        var settings=new FsdSettings{AutoTravelToEntrance=false};
        var notice=new EntranceNotice();
        Assert.False(notice.ShouldShow(settings,true,false));
        settings.AutoTravelToEntrance=true;
        Assert.False(notice.ShouldShow(settings,false,true));
        Assert.True(notice.ShouldShow(settings,false,false));
        notice.Close();
        settings.AutoTravelToEntrance=false;
        Assert.False(notice.ShouldShow(settings,false,false));
        settings.AutoTravelToEntrance=true;
        Assert.True(notice.ShouldShow(settings,false,false));
        Assert.False(settings.EntranceTravelNoticeAcknowledged);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Acknowledgement_survives_reload_and_preserves_player_settings(bool quick)
    {
        var mode=quick?DeepDungeonTravelMode.SmartDiveTp:DeepDungeonTravelMode.Normal;
        var settings=new FsdSettings {EntranceTravelMode=mode,SmartDiveTpEnabled=quick};
        var store=new Store(settings);
        settings.AttachStore(store);
        var notice=new EntranceNotice();
        Assert.True(notice.Acknowledge(settings));
        Assert.True(notice.Acknowledge(settings));
        Assert.Equal(1,store.Saves);
        var restored=JsonSerializer.Deserialize<FsdSettings>(store.Snapshot!)!;
        Assert.False(new EntranceNotice().ShouldShow(restored,true,false));
        Assert.Equal(mode,restored.EntranceTravelMode);
        Assert.Equal(quick,restored.SmartDiveTpEnabled);
        Assert.True(restored.AutoTravelToEntrance);
    }

    [Fact]
    public void Failed_save_does_not_silently_suppress_the_notice()
    {
        var config=new FsdSettings();
        var store=new Store(config){Reject=true};
        config.AttachStore(store);
        var notice=new EntranceNotice();
        Assert.False(notice.Acknowledge(config));
        Assert.True(notice.SaveFailed);
        Assert.True(notice.ShouldShow(config,false,false));
        store.Reject=false;
        Assert.True(notice.Acknowledge(config));
        Assert.False(notice.SaveFailed);
    }

    [Fact]
    public void Confirmation_uses_the_language_selected_by_the_player()
    {
        var old=DdhLanguage.Current;
        var config=new FsdSettings();
        try
        {
            DdhLanguage.Select(config,UiLanguage.Simplified);
            Assert.Equal("请确认您已彻底了解此提示内容，点击此选项下次将不会再显示此页面。",EntranceNotice.Confirmation);
            DdhLanguage.Select(config,UiLanguage.Traditional);
            Assert.Contains("下次將不會再顯示",EntranceNotice.Confirmation);
            DdhLanguage.Select(config,UiLanguage.English);
            Assert.Contains("future visits",EntranceNotice.Confirmation);
        }
        finally {DdhLanguage.Select(config,old);}
    }
}
