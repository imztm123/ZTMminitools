using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class DesktopOverlayTests
{
	private static readonly DesktopFrame Frame = new(
		1000, 0, 0, true, true, true, true, false, true, true, 85, null, null, 0,
		"starlight-gold", "朝圣交错路", "开启普通宝箱", false, 42, 3, 12, "02:18:36", "18.2");

	[Fact]
	public void DefaultsRequireOptInAndBackgroundRun()
	{
		var settings = new FsdSettings();
		Assert.False(settings.DesktopOverlayEnabled);
		Assert.True(settings.DesktopBackgroundOnly);
		Assert.True(settings.DesktopRunningOnly);
		Assert.True(Frame.Visible(2000, false));
		Assert.False(Frame.Visible(2000, true));
		Assert.True((Frame with { BackgroundOnly = false }).Visible(2000, true));
		Assert.False((Frame with { Active = false }).Visible(2000, false));
		Assert.True((Frame with { Active = false, RunningOnly = false }).Visible(2000, false));
	}

	[Fact]
	public void PreviewOverridesVisibilityUntilExpiryButRequiresLogin()
	{
		var preview = Frame with { Active = false, PreviewUntil = 11000 };
		Assert.True(preview.Visible(10999, true));
		Assert.False(preview.Visible(11000, true));
		Assert.False((preview with { LoggedIn = false }).Visible(10999, false));
	}

	[Fact]
	public void ErrorGracePeriodRespectsForegroundPreference()
	{
		var stopped = Frame with { Active = false, Error = true, ErrorUntil = 16000 };
		Assert.True(stopped.Visible(15999, false));
		Assert.False(stopped.Visible(15999, true));
		Assert.False(stopped.Visible(16000, false));
		Assert.False((stopped with { Error = false }).Visible(15999, false));
	}

	[Fact]
	public void OnlyActiveRunsBecomeStaleUntilNextUpdate()
	{
		Assert.False(Frame.Stale(5999));
		Assert.True(Frame.Stale(6000));
		Assert.False((Frame with { Updated = 6001 }).Stale(6002));
		Assert.False((Frame with { Active = false }).Stale(6000));
	}

	[Fact]
	public void FooterCollapsesOnlyWithBothMetricsHidden()
	{
		Assert.Equal(112, (Frame with { ShowTime = false }).Height);
		Assert.Equal(112, (Frame with { ShowRate = false }).Height);
		Assert.Equal(82, (Frame with { ShowTime = false, ShowRate = false }).Height);
	}

	[Fact]
	public void PositionFitsNegativeMonitorCoordinatesAndSmallWorkAreas()
	{
		var point = new DesktopPoint(-100, 950);
		Assert.Equal(new DesktopPoint(-336, 928), point.Fit(-1920, 0, 0, 1040, 336, 112));
		Assert.Equal(new DesktopPoint(0, 0), point.Fit(0, 0, 200, 100, 336, 112));
	}
}
