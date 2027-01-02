#nullable enable annotations
using System;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using MasterPlayer.MechanicRuntime;
using Xunit;

namespace FsdInteractionChecks;

[Collection("MechanicExecutionState")]
public sealed class PartyPassageTests : IDisposable
{
	private static readonly DateTime T0 = DateTime.UnixEpoch;
	private readonly FakeNativeBoundary _native = new();
	private readonly ExitPassageOp _exit = new(Vector3.Zero, 1, 9, () => null, () => Vector3.Zero, () => Vector3.Zero, 123);
	private bool _waiting = true;
	private int _seconds;

	public PartyPassageTests()
	{
		FixedPartyRuntimeBridge.TeamSize = 2;
		FixedPartyRuntimeBridge.PassageWaitingForLivingPartyMembers = _ => _waiting;
	}

	public void Dispose() => FixedPartyRuntimeBridge.Clear();

	private void Tick(float x = 0, int ticks = 1, ushort state = 4, ulong actor = 123, uint baseId = 2007188, float z = 0f)
	{
		var pos = new Vector3(x, -7, z);
		for (int i = 0; i < ticks; i++)
		{
			var lamp = new FloorObjectEvidence(1, actor, (uint)actor, baseId, Vector3.Zero, false, "EventObj", 0, state);
			var snapshot = new FloorObjectEvidenceSnapshot(true, 1, _seconds, T0.AddSeconds(_seconds), pos, 5, [], [], [], [lamp]);
			var facts = Facts(pos) with { PassageOpen = true, Evidence = snapshot };
			Assert.Equal(OpStatus.Running, _exit.Tick(facts, _native, T0.AddSeconds(++_seconds), new OpAuthority(true, 1f, 0)));
		}
	}

	private static PassageGoal? PartyGoal(ushort first, ushort second, ulong committed = 0)
	{
		PassageBeacon[] lamps = [new(122,2009507,first,17,Vector3.One),new(123,2009507,second,17,Vector3.Zero)];
		return PassageGoalPolicy.SelectParty(lamps, [new PassageSearchPoint(17,Vector3.UnitZ)],
			p => p.Length(), _ => true, 123, committed);
	}

	[Fact]
	public void Leader_keeps_state16_as_hold_only_and_resumes_on_ready()
	{
		FixedPartyRuntimeBridge.LeaderWaitOutside = true;
		Assert.Equal(123UL, PartyGoal(4,4)?.ActorId);
		Tick(3.4f, 2, baseId:2009507);
		Assert.True(_exit.WaitingForParty);
		Assert.False(NativePassageAvailability.IsAvailable(2009507,16));
		Assert.Equal(123UL, PartyGoal(1024,16)?.ActorId);
		Tick(3.4f, 25, 16, baseId:2009507);
		Assert.True(_exit.WaitingForLamp);
		Assert.IsType<HoldVerb>(_exit.Claim.Verb);
		Assert.Contains("wait=0.0", _exit.Describe());
		Assert.Null(_exit.PartyProblem);
		_waiting = false;
		Tick(3.4f, baseId:2009507);
		Assert.IsType<GoToVerb>(_exit.Claim.Verb);
		Tick(baseId:2009507);
		Assert.Contains("WaitForTransition",_exit.Describe());
		Assert.Equal(OpStatus.Succeeded,_exit.Tick(Facts(Vector3.Zero) with { Floor=2 },_native,T0,OpAuthority.None));
	}

	[Fact]
	public void Ready_alternative_beats_pending_or_removed_and_search_never_enters_removed()
	{
		Assert.Equal(122UL, PartyGoal(4,16,123)?.ActorId);
		Assert.Equal(122UL, PartyGoal(4,1024,123)?.ActorId);
		Assert.True(PartyGoal(1024,1024,123)?.IsSearch);
		Assert.Null(PassageGoalPolicy.SelectParty([new PassageBeacon(123,2009507,1024,17,Vector3.Zero)],
			[], _=>0, _=>true, 123, 123));
		var removed = new FloorObjectEvidence(1,123,123,2009507,Vector3.Zero,false,"EventObj",0,1024);
		Assert.Contains("均已移除",ObjectiveSiteDriver.DescribeMissingPartyLamp([removed],true));
		Assert.Contains("已消失",ObjectiveSiteDriver.DescribeMissingPartyLamp([],true));
		Assert.Contains("未发现",ObjectiveSiteDriver.DescribeMissingPartyLamp([],false));
	}

	[Fact]
	public void Party_pending_lamp_timeout_is_explicit_even_outside_trigger_range()
	{
		_waiting = false;
		Tick(3.4f, 180, 16, baseId:2009507);
		Assert.Contains("灯笼就绪",_exit.PartyProblem);
		Assert.IsType<HoldVerb>(_exit.Claim.Verb);
		Assert.Null(_exit.Failure);
	}

	[Fact]
	public void Missing_lamp_has_its_own_bounded_recheck_while_held_op_is_not_idle()
	{
		var idle = new FloorNoProgressConditions(true,true,true,false,true,false,false,false,false,true,17,WaitingForLamp:true);
		var held = idle with { ObjectiveNone=false, OperationAbsent=false };
		var watch = new FloorNoProgressWatchdog();
		Assert.Equal(FloorNoProgressAction.None,watch.Observe(held,T0));
		Assert.Equal(FloorNoProgressAction.None,watch.Observe(held,T0.AddSeconds(90)));
		Assert.Equal(FloorNoProgressAction.None,watch.Observe(idle,T0.AddSeconds(91)));
		Assert.Equal(FloorNoProgressAction.Recalculate,watch.Observe(idle,T0.AddSeconds(106)));
		Assert.Equal(FloorNoProgressAction.Stop,watch.Observe(idle,T0.AddSeconds(151)));
	}

	[Fact]
	public void PartyCanApproachPalaceLampWhileBlockedButMustWaitForReadyState()
	{
		_waiting = false;
		Tick(28, state: 16);
		Assert.IsType<GoToVerb>(_exit.Claim.Verb);
		Tick(ticks: 24, state: 16);
		Assert.True(_exit.WaitingForLamp);
		Assert.Contains("wait=0.0", _exit.Describe());
		Tick(ticks: 14);
		Tick(ticks: 2, state: 16);
		Tick(ticks: 14);
		Assert.False(_exit.WaitingForLamp);
		Assert.Contains("WaitForTransition", _exit.Describe());
		Tick(ticks: 3);
		Assert.True(Assert.IsType<GoToVerb>(_exit.Claim.Verb).Dest.Length() > 1.5f);
	}

	[Fact]
	public void WrongLampCannotAdvanceTransferClock()
	{
		_waiting = false;
		Tick(ticks: 15);
		Tick(ticks: 2, actor: 234);
		Tick(ticks: 12);
		Assert.Contains("WaitForTransition", _exit.Describe());
		Assert.Null(_exit.Failure);
	}

	[Fact]
	public void BriefMissingObservationCannotExhaustLampSearch()
	{
		var window = new PassageObservationWindow();
		Assert.False(window.AwaitingConfirmation(1, true, 1, 0));
		Assert.True(window.AwaitingConfirmation(0, true, 2, 50));
		Assert.True(window.AwaitingConfirmation(0, true, 3, 1050));
		Assert.False(window.AwaitingConfirmation(1, true, 4, 1200));
		Assert.True(window.AwaitingConfirmation(0, true, 5, 2000));
		Assert.True(window.AwaitingConfirmation(0, true, 5, 6000));
		Assert.False(window.AwaitingConfirmation(0, true, 6, 6001));
	}

	[Fact]
	public void ManualSideStepsDoNotResetRouteProgressDeadline()
	{
		for (int i = 0; i <= 20; ++i) Tick(30 + i % 2);
		Assert.Equal(1, _native.Cancellations);
		Tick(29);
		Assert.IsType<GoToVerb>(_exit.Claim.Verb);
		Tick(0);
		Assert.Contains("WaitForTransition", _exit.Describe());
	}

	[Fact]
	public void UnreachablePathDoesNotRejectVisibleLamp()
	{
		Tick(28);
		for (int i = 1; i <= 8; ++i) _exit.OnNavFailed(T0.AddSeconds(i));
		Tick(28);
		Assert.Null(_exit.Failure);
		Assert.Equal(1, _native.Cancellations);
		Tick(28);
		Assert.IsType<GoToVerb>(_exit.Claim.Verb);
	}

	[Fact]
	public void MapSearchUsesSameStationaryRecoveryBeforeLampIsVisible()
	{
		var site = new ObjectiveSite(1, ObjectiveSiteKind.PassageSearch, 9, Vector3.Zero, 1, 1, ObjectiveSiteStatus.Open);
		var search = new SiteWorkOp(site, default, () => false);
		for (int i = 0; i <= 8; ++i)
			Assert.Equal(OpStatus.Running, search.Tick(Facts(new Vector3(30, -7, 0)), _native, T0.AddSeconds(i), new OpAuthority(true, 1, 0)));
		Assert.Equal(1, _native.Cancellations);
		Assert.Null(search.Failure);
	}

	[Fact]
	public void LateMemberResetsTransferAndPushInsteadOfRejectingLamp()
	{
		_waiting = false;
		Tick(ticks: 17);
		Assert.Contains("PushThrough", _exit.Describe());
		_waiting = true;
		Tick(ticks: 100);
		Assert.True(_exit.WaitingForParty);
		_waiting = false;
		Tick(ticks: 10);
		Assert.Null(_exit.PartyProblem);
		Assert.False(_exit.WaitingForParty);
		Assert.Contains("WaitForTransition", _exit.Describe());
		Assert.Contains("pushed=False", _exit.Describe());
		Assert.Equal(OpStatus.Succeeded, _exit.Tick(Facts(Vector3.Zero) with { Floor = 2 }, _native, T0, OpAuthority.None));
	}

	[Fact]
	public void LeaderWaitsBrieflyOutsideThenWalksInAndWaitsWithDeadline()
	{
		FixedPartyRuntimeBridge.LeaderWaitOutside = true;
		Tick(3, 7);
		Assert.True(_exit.WaitingForParty);
		Tick(3);
		Assert.IsType<GoToVerb>(_exit.Claim.Verb);
		Tick(ticks: 172);
		Assert.NotNull(_exit.PartyProblem);
		Assert.Null(_exit.Failure);
	}

	[Fact]
	public void StationaryPartyApproachReplansThenReportsProblem()
	{
		Tick(30, 9);
		Assert.Equal(1, _native.Cancellations);
		Tick(30, 16);
		Assert.Equal(3, _native.Cancellations);
		Assert.NotNull(_exit.PartyProblem);
	}

	[Fact]
	public void MovingTowardLampDoesNotTriggerReplan()
	{
		for (int x = 40; x > 0; x--) Tick(x);
		Assert.Null(_exit.PartyProblem);
		Assert.Equal(0, _native.Cancellations);
	}

	[Fact]
	public void SoloStillPushesAfterEightSeconds()
	{
		FixedPartyRuntimeBridge.Clear();
		Tick(ticks: 10);
		Assert.Contains("PushThrough", _exit.Describe());
	}

	private static FloorFacts Facts(Vector3 playerPosition, bool inCombat = false, bool dead = false)
	{
		return new FloorFacts(1, 0, new Observation<int>(0, T0, 1L), playerPosition, ActorPose.Ordinary(playerPosition, dead, inCombat), inCombat, dead, false, null);
	}

	private sealed class FakeNativeBoundary : INativeBoundary
	{
		public SiteSearchBoundary? Search => null;

		public NavResult Execute(IClaimVerb? verb)
		{
			return new NavResult(NavOutcome.Pending);
		}

		public NavOutcome Navigate(Vector3 dest, float arrivalRadius)
		{
			return NavOutcome.Pending;
		}

		public int Cancellations { get; private set; }

		public void CancelMovement() => Cancellations++;

		public bool IsChestAccepted(ChestInteractionAttempt attempt, FloorObjectEvidenceSnapshot? evidence, out ChestLifecycleSnapshot snapshot)
		{
			snapshot = default(ChestLifecycleSnapshot);
			return false;
		}

		public bool IsChestTargetMissing(ChestInteractionAttempt attempt, FloorObjectEvidenceSnapshot? evidence)
		{
			return false;
		}

		public bool TryChestInteract(ChestInteractionAttempt attempt, FloorObjectEvidenceSnapshot evidence, out ChestLifecycleSnapshot snapshot, out bool retry)
		{
			snapshot = default(ChestLifecycleSnapshot);
			retry = false;
			return false;
		}

		public float ChestOpenTimeoutSeconds(ChestInteractionTarget waypoint)
		{
			return 30f;
		}

		public EnemyChaseTarget? ChaseTarget(Vector3 playerPos, bool allowNewTargets) => null;
	}

	// EO F2: the snapped A* stop was already inside the transfer ring.
	[Fact]
	public void Orthos_party_does_not_replan_a_live_exit_when_the_last_grid_cell_is_off_center()
	{
		FixedPartyRuntimeBridge.TeamSize = 3;
		FixedPartyRuntimeBridge.LeaderWaitOutside = true;
		Vector3 actor = new(-439.8663f, 6.1787844f, 214.0058f), walk = actor with { Y = 6.25f};
		var exit = new ExitPassageOp(walk, 2, 5, () => new Vector3(-434.9991f, 6.931072f, 220),
			() => walk, () => actor, 1073796518);
		var lamp = new FloorObjectEvidence(1, 1073796518, 1073796518, 2013287, actor, false, "EventObj", 0, 4);
		Vector3 a = new(-439.54645f, 6.1787844f, 214.16774f);
		Vector3 b = new(-439.5744f, 6.1787844f, 214.1886f);
		Assert.InRange(NavigationRange.Point.Distance(a, actor), 0.35f, 0.37f);
		Assert.InRange(NavigationRange.Point.Distance(b, actor), 0.34f, 0.35f);
		for (int i = 0; i < 265; i++)
		{
			var p = i<180?a: b;
			_waiting = i >= 153 && i < 163;
			var frame = new FloorObjectEvidenceSnapshot(true, 12, i, T0.AddMilliseconds(i * 100), p, 5, [], [], [], [lamp]);
			var facts = Facts(p) with { Floor = 2, RoomIndex = 5, PassageOpen = true, Evidence = frame };
			Assert.Equal(OpStatus.Running, exit.Tick(facts, _native, T0.AddMilliseconds(i * 100), new OpAuthority(true, .1f, 0)));
			Assert.Null(exit.PartyProblem);
		}
		Assert.Contains("WaitForTransition", exit.Describe());
		Assert.Equal(0, _native.Cancellations);
		Assert.False(exit.WaitingForParty);
		Assert.Equal(OpStatus.Succeeded, exit.Tick(Facts(b) with { Floor = 3 }, _native, T0.AddSeconds(30), OpAuthority.None));
	}

	[Theory]
	[InlineData(2007188u)]
	[InlineData(2009507u)]
	[InlineData(2013287u)]
	[InlineData(2014756u)]
	public void In_ring_grid_tolerance_does_not_skip_the_party_or_reentry_checks(uint lamp)
	{
		_waiting = true;
		Tick(.36f, 26, baseId: lamp);
		Assert.Null(_exit.PartyProblem);
		Assert.True(_exit.WaitingForParty);
		Assert.IsType<HoldVerb>(_exit.Claim.Verb);
		Assert.Contains("wait=0.0", _exit.Describe());
		_waiting = false;
		Tick(.36f, 16, baseId: lamp);
		Assert.Contains("PushThrough", _exit.Describe());
		Tick(.36f, baseId: lamp);
		var aim = Assert.IsType<GoToVerb>(_exit.Claim.Verb).Dest;
		Assert.True(aim.Length() >= 2f);
		// Still inside the trigger, cannot start the return leg yet.
		Tick(0, baseId: lamp, z: 1.49f);
		Assert.Contains("PushThrough", _exit.Describe());
		// Re-entry uses the same bounded tolerance as the first approach.
		Tick(0, baseId: lamp, z: 1.74f);
		Assert.Contains("Approach", _exit.Describe());
		Tick(.35f, baseId: lamp);
		Assert.Contains("WaitForTransition", _exit.Describe());
		Assert.Contains("pushed=True", _exit.Describe());
		Assert.Null(_exit.PartyProblem);
		Tick(.35f, 16, baseId: lamp);
		Assert.NotNull(_exit.PartyProblem);
		Assert.Contains("重新进圈", _exit.PartyProblem);
	}

	[Fact]
	public void Grid_tolerance_does_not_accept_unseen_pending_or_removed_lamps()
	{
		_waiting = false;
		Tick(.35f, 3, actor: 987);
		Assert.True(_exit.WaitingForLamp);
		Assert.DoesNotContain("WaitForTransition", _exit.Describe());
		Tick(.35f, 12, state: 16, baseId: 2009507);
		Assert.True(_exit.WaitingForLamp);
		Assert.DoesNotContain("WaitForTransition", _exit.Describe());
		var lamp = new FloorObjectEvidence(1, 123, 123, 2009507, Vector3.Zero, false, "EventObj", 0, 1024);
		var pos = new Vector3(.35f, -7, 0);
		var facts = Facts(pos) with { PassageOpen = true, Evidence = new FloorObjectEvidenceSnapshot(
			true, 1, 345, T0, pos, 1, [], [], [], [lamp]) };
		Assert.Equal(OpStatus.Failed, _exit.Tick(facts, _native, T0.AddSeconds(20), new OpAuthority(true, 1, 0)));
		Assert.Equal(FailureKind.PassageRemoved, _exit.Failure);
	}

	[Fact]
	public void Standing_outside_actual_trigger_is_not_a_transfer_and_combat_disables_the_shortcut()
	{
		_waiting = false;
		Tick(1.61f, 9, baseId: 2013287);
		Assert.Contains("ph=Approach", _exit.Describe());
		Assert.Equal(1, _native.Cancellations);
		Vector3 position = new(.34f, -7, 0);
		var lamp = new FloorObjectEvidence(1, 123, 123, 2013287, Vector3.Zero, false, "EventObj", 0, 4);
		var evidence = new FloorObjectEvidenceSnapshot(true, 1, 47, T0, position, 5, [], [], [], [lamp]);
		var facts = Facts(position, true) with { PassageOpen = true, Evidence = evidence };
		Assert.Equal(OpStatus.Running, _exit.Tick(facts, _native, T0.AddSeconds(10), new OpAuthority(true, 1, 0)));
		Assert.DoesNotContain("WaitForTransition", _exit.Describe());
		var living = facts with { InCombat = false};
		_exit.Tick(living, _native, T0.AddSeconds(11), new OpAuthority(true, 1, 0));
		Assert.Contains("WaitForTransition", _exit.Describe());
		Assert.Contains("replans=0", _exit.Describe());
		Assert.Null(_exit.PartyProblem);
	}

	[Fact]
	public void Inside_trigger_edge_can_wait_after_a_stall_without_burning_replan_budget()
	{
		_waiting = false;
		Tick(1.23f, 9, baseId: 2013287);
		Assert.Contains("WaitForTransition", _exit.Describe());
		Assert.Null(_exit.PartyProblem);
		Assert.Equal(0, _native.Cancellations);
	}

	[Fact]
	public void Solo_keeps_its_existing_precision_when_close_to_a_grid_cell()
	{
		FixedPartyRuntimeBridge.Clear();
		Tick(.36f, baseId: 2013287);
		var walk = Assert.IsType<GoToVerb>(_exit.Claim.Verb);
		Assert.Equal(.1f, walk.Radius);
		Assert.Contains("ph=Approach", _exit.Describe());
	}

    [Theory,InlineData(2),InlineData(3),InlineData(4)]
    public void Weak_party_member_may_enter_a_lit_lamp_but_still_waits_for_other_players(int size)
    {
        FixedPartyRuntimeBridge.TeamSize=size;
        var w=new RevivalWindow();
        w.ObserveParty(1,1,43,100);
        Assert.True(w.Hold(0,90,100,false,false,false,false,true));
        Assert.True(w.Hold(2000,100,100,false,false,false,false,true));
        Assert.True(w.AllowPartyRoute(false,false,false,false,false,true));
        Tick(23);
        Assert.IsType<GoToVerb>(_exit.Claim.Verb);
        Tick(0,70);
        Assert.True(_exit.WaitingForParty);
        Assert.Null(_exit.PartyProblem);
        Assert.True(w.PauseOutput);
        _waiting=false;
        Tick(0,5);
        Assert.False(_exit.WaitingForParty);
        Assert.Null(_exit.PartyProblem);
        Assert.Equal(OpStatus.Succeeded,_exit.Tick(Facts(Vector3.Zero) with {Floor=2},_native,T0,OpAuthority.None));
        w.EnterFloor(1,2,true);
        Assert.True(w.PauseOutput);
        Assert.False(w.Traveling);
        w.ObserveParty(1,2,43,18);
        Assert.True(w.Hold(80000,100,100,false,false,false,false,true));
        Assert.True(w.Hold(82000,100,100,false,false,false,false,true));
        Assert.True(w.Traveling && w.PauseOutput);
    }

}
