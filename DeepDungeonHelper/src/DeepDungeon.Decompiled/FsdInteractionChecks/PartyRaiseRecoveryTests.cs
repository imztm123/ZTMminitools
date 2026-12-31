#nullable enable
using System;
using System.Numerics;
using System.Reflection;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using Xunit;

namespace FsdInteractionChecks;

[Collection("MechanicExecutionState")]
public sealed class PartyRaiseRecoveryTests
{
	private sealed class RecordingNavigator : INavigator
	{
		public int Cancellations;
		public bool PathfindAndMoveTo(Vector3 dest, bool alignCamera) => true;
		public bool RepathTo(Vector3 dest, bool alignCamera) => true;
		public void CancelAll() => Cancellations++;
	}

	[Fact]
	public void A_finished_rescue_cancels_its_navigation_once_then_leaves_the_next_floor_alone()
	{
		var navigator = new RecordingNavigator();
		var helper = new NavigationHelper(navigator, () => false, () => DateTime.UnixEpoch, _ => {}, _ => {}, () => false);
		helper.Navigate(new Vector3(12, 0, 0), Vector3.Zero);
		var controller = new FixedPartyDutyController();
		var type = typeof(FixedPartyDutyController);
		const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
		type.GetField("_raiseNavigation", flags)!.SetValue(controller, helper);
		type.GetField("_raising", flags)!.SetValue(controller, true);
		FixedPartyRuntimeBridge.BlocksFloorExploration = true;
		try
		{
			type.GetMethod("CancelRaise", flags)!.Invoke(controller, [null]);
			Assert.False(controller.BlocksFloorExploration);
			Assert.False(FixedPartyRuntimeBridge.BlocksFloorExploration);
			Assert.Equal(1, navigator.Cancellations);
			for (int i = 0; i < 30; i++) controller.Update(null);
			Assert.Equal(1, navigator.Cancellations);
			Assert.Null(type.GetField("_raiseNavigation", flags)!.GetValue(controller));
		}
		finally { controller.Dispose(); FixedPartyRuntimeBridge.Clear(); }
		Assert.Equal(1, navigator.Cancellations);
	}

	[Fact]
	public void A_manual_revive_or_target_change_terminates_the_old_attempt()
	{
		var down = new FixedPartyRaiseCandidate(1, 77, false, false, true, true, false, false, true);
		Assert.True(PartyRaiseApproach.SameTarget(77, down));
		Assert.False(PartyRaiseApproach.SameTarget(77, down with { IsAlive = true }));
		Assert.False(PartyRaiseApproach.SameTarget(77, down with { IsOnline = false }));
		Assert.False(PartyRaiseApproach.SameTarget(77, down with { HasPendingRaise = true }));
		Assert.False(PartyRaiseApproach.SameTarget(77, down with { EntityId = 78 }));
		Assert.False(PartyRaiseApproach.SameTarget(77, null));
	}

	[Theory]
	[InlineData(NavigationState.Arrived)]
	[InlineData(NavigationState.Moving)]
	[InlineData(NavigationState.Failed)]
	[InlineData(NavigationState.StuckRepathing)]
	public void Raise_does_not_hold_the_floor_forever_when_on_a_different_height_or_path_is_not_running(NavigationState state)
	{
		var route = new PartyRaiseApproach();
		Assert.False(route.Exhausted(100, Vector3.Zero, 7, state));
		Assert.False(route.Exhausted(1210, Vector3.Zero, 7, state));
		Assert.False(route.Exhausted(12099, Vector3.Zero, 7, state));
		Assert.True(route.Exhausted(12100, Vector3.Zero, 7, state));
		route.Reset();
		Assert.False(route.Exhausted(12101, Vector3.Zero, 7, state));
		Assert.True(route.Exhausted(12102, Vector3.Zero, 7, NavigationState.StuckGiveUp));
	}

	[Fact]
	public void Long_progressing_raise_path_remains_valid_but_repeated_lateral_motion_is_bounded()
	{
		var route = new PartyRaiseApproach();
		for (int i = 0; i < 50; i++)
			Assert.False(route.Exhausted(1000 * i, new Vector3(i, 0, 0), 88 - i, NavigationState.Moving));
		route.Reset();
		for (int i = 0; i < 30; i++)
			Assert.False(route.Exhausted(100000 + 1000 * i, new Vector3(i % 2, 0, 0), 15, NavigationState.Moving));
		Assert.True(route.Exhausted(130000, Vector3.Zero, 15, NavigationState.Moving));
	}

	[Fact]
	public void Releasing_rescue_twice_does_not_cancel_a_new_owner()
	{
		var nav = new RecordingNavigator();
		NavigationHelper? helper = new NavigationHelper(nav, () => false, () => DateTime.UnixEpoch, _ => {}, _ => {}, () => false);
		helper.Navigate(new Vector3(12, 0, 0), Vector3.Zero);
		PartyRaiseApproach.Release(ref helper);
		Assert.Null(helper);
		nav.PathfindAndMoveTo(Vector3.One, false);
		PartyRaiseApproach.Release(ref helper);
		Assert.Equal(1, nav.Cancellations);
	}
}
