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

	private void Tick(float x = 0, int ticks = 1, ushort state = 4, ulong actor = 123)
	{
		var pos = new Vector3(x, -7, 0);
		for (int i = 0; i < ticks; i++)
		{
			var lamp = new FloorObjectEvidence(1, actor, (uint)actor, 2007188, Vector3.Zero, false, "EventObj", 0, state);
			var snapshot = new FloorObjectEvidenceSnapshot(true, 1, _seconds, T0.AddSeconds(_seconds), pos, 5, [], [], [], [lamp]);
			var facts = Facts(pos) with { PassageOpen = true, Evidence = snapshot };
			Assert.Equal(OpStatus.Running, _exit.Tick(facts, _native, T0.AddSeconds(++_seconds), new OpAuthority(true, 1f, 0)));
		}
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
