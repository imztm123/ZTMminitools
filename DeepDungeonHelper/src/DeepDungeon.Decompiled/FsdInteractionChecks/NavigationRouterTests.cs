using System;
using System.Numerics;
using DeepDungeon.Fsd.Dalamud.moveHelper;
using Xunit;

namespace FsdInteractionChecks;

public class NavigationRouterTests
{
	private sealed class Fake(string name) : IRouteDriver
	{
		public string Name => name;
		public bool Ready { get; set; } = true;
		public bool Busy { get; set; }
		internal int Starts, Stops;
		internal bool Decline, FailAfterAccept;
		internal RouteState State = RouteState.Planning;
		public bool Start(Vector3 destination, bool fly)
		{
			Starts++;
			if (FailAfterAccept) { Busy = true; throw new InvalidOperationException(); }
			return !Decline;
		}
		public RouteState Poll(out int remaining) { remaining = 3; return State; }
		public bool Stop() { Stops++; return true; }
	}

	private readonly Fake navex = new("Navex"), mesh = new("vnavmesh"), direct = new("Direct");
	private long now;
	private readonly NavigationRouter router;
	public NavigationRouterTests() => router = new(navex, mesh, direct, () => now, _ => { });

	[Fact]
	public void LoadedPluginAndMissingIpcAreDistinctFromGroundLoading()
	{
		var missing = NavexProbe.Evaluate(true, false, null, false, false, false, false, false);
		Assert.Equal(NavexState.MissingIpc, missing.State);
		Assert.Contains("Nav.IsGroundReady", missing.Message);
		Assert.Equal(NavexState.GroundLoading, NavexProbe.Evaluate(true, false, false, true, true, true, true, true).State);
		Assert.Equal(NavexState.Absent, NavexProbe.Evaluate(false, false, null, false, false, false, false, false).State);
	}

	[Fact]
	public void LiveIpcCanRecoverBeforePluginListButDoesNotDoubleCountVnavCompatibility()
	{
		Assert.True(NavexProbe.Evaluate(false, false, true, true, true, true, true, true).Ready);
		Assert.False(NavexProbe.Evaluate(false, true, true, true, true, true, true, true).Ready);
		Assert.True(NavexProbe.Evaluate(true, false, true, true, true, true, false, true).Ready);
		Assert.False(NavexProbe.Evaluate(true, false, true, true, true, true, false, false).Ready);
		Assert.False(NavexProbe.Evaluate(true, false, true, false, true, true, true, true).Ready);
	}

	[Fact]
	public void DirectRouteDoesNotReportAnExternalMeshAsReady()
	{
		navex.Ready = mesh.Ready = false;
		Assert.True(router.Start(Vector3.One, false));
		Assert.False(router.ExternalReady);
		router.Stop();
		navex.Ready = true;
		Assert.True(router.ExternalReady);
		Assert.Equal("Navex", router.Preferred);
	}

	[Theory]
	[InlineData(true, true, "Navex")]
	[InlineData(true, false, "Navex")]
	[InlineData(false, true, "vnavmesh")]
	[InlineData(false, false, "Direct")]
	public void PicksOneDriverAndKeepsOwnership(bool primary, bool secondary, string name)
	{
		navex.Ready = primary;
		mesh.Ready = secondary;
		Assert.True(router.Start(Vector3.One, false));
		navex.Ready = mesh.Ready = true;
		Assert.Equal(name, router.Preferred);
		Assert.Equal(1, navex.Starts + mesh.Starts + direct.Starts);
		Assert.True(router.Stop());
		Assert.Equal(1, navex.Stops + mesh.Stops + direct.Stops);
	}

	[Fact]
	public void TimeoutFallsBackThenRetriesAfterCooldown()
	{
		Assert.True(router.Start(Vector3.One, false));
		now = 12000;
		router.Tick();
		Assert.Equal(1, navex.Stops);
		Assert.Equal(1, mesh.Starts);
		mesh.State = RouteState.Failed;
		router.Tick();
		Assert.Equal(1, direct.Starts);
		router.Stop();
		Assert.Equal("Direct", router.Preferred);
		now += 10001;
		Assert.Equal("Navex", router.Preferred);
	}

	[Fact]
	public void LateCancellationCannotStopANewerRoute()
	{
		Assert.True(router.Start(Vector3.One, false));
		long stale = router.RequestId;
		Assert.True(router.Start(Vector3.Zero, false));
		router.Cancel(stale);
		Assert.True(router.Active);
		router.Cancel(router.RequestId);
		Assert.False(router.Active);
	}

	[Fact]
	public void UserCancelDoesNotStartFallback()
	{
		Assert.True(router.Start(Vector3.One, false));
		navex.State = RouteState.Idle;
		router.Tick();
		Assert.False(router.Active);
		Assert.Equal(0, mesh.Starts + direct.Starts);
	}

	[Fact]
	public void NeverCompetesWithForeignOrPartiallyStartedRoute()
	{
		mesh.Busy = true;
		Assert.False(router.Start(Vector3.One, false));
		mesh.Busy = false;
		navex.FailAfterAccept = true;
		Assert.False(router.Start(Vector3.One, false));
		Assert.Equal(0, mesh.Starts + direct.Starts + navex.Stops + mesh.Stops);
	}

	[Fact]
	public void DeclinedFlightCannotUseGroundFallback()
	{
		navex.Decline = mesh.Decline = true;
		Assert.False(router.Start(Vector3.One, true));
		Assert.Equal(0, direct.Starts);
	}
}
