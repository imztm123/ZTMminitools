// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-22.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using Xunit;

namespace FsdInteractionChecks;

public sealed class Batch6OutsideApproachTests
{
	private static readonly DateTime T0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
	private static readonly Vector3 Target = new Vector3(10f, 0f, 0f);
	private static readonly Vector3 Origin = Vector3.Zero;

	[Fact]
	public void Vnavmesh_ready_prefers_vnav_and_does_not_start_native_fallback()
	{
		FakeStraightLineMover mover = new FakeStraightLineMover();
		OutsideApproachController controller = new OutsideApproachController(mover);

		OutsideApproachDecision decision = controller.Update(Target, Origin, 5.5f, inCombat: false, playerDead: false, transitioning: false, vnavReady: true, T0, out string status);

		Assert.Equal(OutsideApproachDecision.UseVNav, decision);
		Assert.Equal(0, mover.MoveToCalls);
		Assert.Equal(string.Empty, status);
	}

	[Fact]
	public void Vnavmesh_unavailable_triggers_native_straight_line_after_grace_period()
	{
		FakeStraightLineMover mover = new FakeStraightLineMover();
		OutsideApproachController controller = new OutsideApproachController(mover);

		Assert.Equal(OutsideApproachDecision.WaitingForVNav, controller.Update(Target, Origin, 5.5f, inCombat: false, playerDead: false, transitioning: false, vnavReady: false, T0, out string _));
		Assert.Equal(0, mover.MoveToCalls);
		Assert.Equal(OutsideApproachDecision.WaitingForVNav, controller.Update(Target, Origin, 5.5f, inCombat: false, playerDead: false, transitioning: false, vnavReady: false, T0.AddSeconds(1.0), out string _));
		Assert.Equal(0, mover.MoveToCalls);

		Assert.Equal(OutsideApproachDecision.MovingDirect, controller.Update(Target, Origin, 5.5f, inCombat: false, playerDead: false, transitioning: false, vnavReady: false, T0.AddSeconds(1.9), out string status));
		Assert.Equal(1, mover.MoveToCalls);
		Assert.Equal(Target, mover.LastTarget);
		Assert.NotEmpty(status);
	}

	[Fact]
	public void Arrival_stops_and_releases_native_movement_before_interaction()
	{
		FakeStraightLineMover mover = new FakeStraightLineMover();
		OutsideApproachController controller = new OutsideApproachController(mover);
		StartDirect(controller, mover);

		int stopBefore = mover.StopCalls;
		OutsideApproachDecision decision = controller.Update(Target, new Vector3(5.1f, 0f, 0f), 5.5f, inCombat: false, playerDead: false, transitioning: false, vnavReady: false, T0.AddSeconds(2.0), out string _);

		Assert.Equal(OutsideApproachDecision.Arrived, decision);
		Assert.Equal(stopBefore + 1, mover.StopCalls);
		int refreshBefore = mover.RefreshCalls;
		controller.RefreshDirectMovement();
		Assert.Equal(refreshBefore, mover.RefreshCalls);
	}

	[Fact]
	public void Direct_native_movement_refreshes_the_direct_movement_controller()
	{
		FakeStraightLineMover mover = new FakeStraightLineMover();
		OutsideApproachController controller = new OutsideApproachController(mover);
		StartDirect(controller, mover);

		int refreshBefore = mover.RefreshCalls;
		controller.RefreshDirectMovement();
		Assert.Equal(refreshBefore + 1, mover.RefreshCalls);
	}

	[Fact]
	public void Combat_stops_and_releases_native_movement()
	{
		FakeStraightLineMover mover = new FakeStraightLineMover();
		OutsideApproachController controller = new OutsideApproachController(mover);
		StartDirect(controller, mover);

		int stopBefore = mover.StopCalls;
		OutsideApproachDecision decision = controller.Update(Target, Origin, 5.5f, inCombat: true, playerDead: false, transitioning: false, vnavReady: false, T0.AddSeconds(2.0), out string _);

		Assert.Equal(OutsideApproachDecision.Stopped, decision);
		Assert.Equal(stopBefore + 1, mover.StopCalls);
	}

	[Fact]
	public void Timeout_or_stuck_native_movement_fails_and_releases_control()
	{
		FakeStraightLineMover timeoutMover = new FakeStraightLineMover();
		OutsideApproachController timeoutController = new OutsideApproachController(timeoutMover);
		StartDirect(timeoutController, timeoutMover);
		int timeoutStops = timeoutMover.StopCalls;
		Assert.Equal(OutsideApproachDecision.Failed, timeoutController.Update(Target, Origin, 5.5f, inCombat: false, playerDead: false, transitioning: false, vnavReady: false, T0.AddSeconds(10.1), out string _));
		Assert.Equal(timeoutStops + 1, timeoutMover.StopCalls);

		FakeStraightLineMover stuckMover = new FakeStraightLineMover();
		OutsideApproachController stuckController = new OutsideApproachController(stuckMover);
		StartDirect(stuckController, stuckMover);
		int stuckStops = stuckMover.StopCalls;
		Assert.Equal(OutsideApproachDecision.Failed, stuckController.Update(Target, Origin, 5.5f, inCombat: false, playerDead: false, transitioning: false, vnavReady: false, T0.AddSeconds(3.8), out string _));
		Assert.Equal(stuckStops + 1, stuckMover.StopCalls);
	}

	[Fact]
	public void Distance_over_twenty_meters_does_not_trigger_native_fallback()
	{
		FakeStraightLineMover mover = new FakeStraightLineMover();
		OutsideApproachController controller = new OutsideApproachController(mover);

		controller.Update(new Vector3(25f, 0f, 0f), Origin, 5.5f, inCombat: false, playerDead: false, transitioning: false, vnavReady: false, T0, out string _);
		OutsideApproachDecision decision = controller.Update(new Vector3(25f, 0f, 0f), Origin, 5.5f, inCombat: false, playerDead: false, transitioning: false, vnavReady: false, T0.AddSeconds(2.0), out string _);

		Assert.Equal(OutsideApproachDecision.WaitingForVNav, decision);
		Assert.Equal(0, mover.MoveToCalls);
	}

	private static void StartDirect(OutsideApproachController controller, FakeStraightLineMover mover)
	{
		Assert.Equal(OutsideApproachDecision.WaitingForVNav, controller.Update(Target, Origin, 5.5f, inCombat: false, playerDead: false, transitioning: false, vnavReady: false, T0, out string _));
		Assert.Equal(OutsideApproachDecision.MovingDirect, controller.Update(Target, Origin, 5.5f, inCombat: false, playerDead: false, transitioning: false, vnavReady: false, T0.AddSeconds(1.9), out string _));
	}

	private sealed class FakeStraightLineMover : IStraightLineMover
	{
		internal int MoveToCalls { get; private set; }

		internal int RefreshCalls { get; private set; }

		internal int StopCalls { get; private set; }

		internal Vector3 LastTarget { get; private set; }

		public bool MoveTo(Vector3 destination)
		{
			MoveToCalls++;
			LastTarget = destination;
			return true;
		}

		public void Refresh()
		{
			RefreshCalls++;
		}

		public void Stop()
		{
			StopCalls++;
		}

		public void Dispose()
		{
		}
	}
}
