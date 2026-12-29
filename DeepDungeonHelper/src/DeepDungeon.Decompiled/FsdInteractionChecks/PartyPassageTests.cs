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

	private void Tick(float x = 0, int ticks = 1, ushort state = 4, ulong actor = 123, uint baseId = 2007188)
	{
		var pos = new Vector3(x, -7, 0);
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
}
