using System;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class Batch5SharedScopeTests
{
	private const uint PtFloors21To30 = 1283u;

	[Fact]
	public void Shared_scope_updates_even_without_auto_sprint_or_navigation()
	{
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false);
		DeepDungeonStateSnapshot state = State(4u, 21, DeepDungeonFloorKind.Mob);
		service.Update(in state);
		Assert.True(service.HasEngineSnapshot);
		Assert.Equal(0, service.ConsumerCount);
		Assert.True(service.EvaluateReadOnlyForTests(in state, in state, PtFloors21To30, out string reason), reason);
		service.Dispose();
	}

	[Fact]
	public void All_fifth_batch_disabled_has_no_consumers_and_no_business_action()
	{
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false);
		DeepDungeonStateSnapshot state = State(4u, 21, DeepDungeonFloorKind.Mob);
		service.Update(in state);
		Assert.Equal(0, service.ConsumerCount);
		Assert.False(service.EventsBound);
		service.Dispose();
	}

	[Fact]
	public void Multiple_consumers_read_the_same_shared_permission()
	{
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false);
		DeepDungeonScopeConsumer first = service.AcquireConsumer("first");
		DeepDungeonScopeConsumer second = service.AcquireConsumer("second");
		DeepDungeonStateSnapshot state = State(4u, 21, DeepDungeonFloorKind.Mob);
		Assert.Equal(2, service.ConsumerCount);
		Assert.True(service.EvaluateReadOnlyForTests(in state, in state, PtFloors21To30, out string firstReason), firstReason);
		Assert.True(service.EvaluateReadOnlyForTests(in state, in state, PtFloors21To30, out string secondReason), secondReason);
		first.Dispose();
		second.Dispose();
		service.Dispose();
	}

	[Fact]
	public void Releasing_one_consumer_does_not_release_other_consumers()
	{
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false);
		DeepDungeonStateSnapshot state = State(4u, 21, DeepDungeonFloorKind.Mob);
		DeepDungeonScopeConsumer first = service.AcquireConsumer("first");
		DeepDungeonScopeConsumer second = service.AcquireConsumer("second");
		first.Dispose();
		Assert.Equal(1, service.ConsumerCount);
		Assert.True(service.EvaluateReadOnlyForTests(in state, in state, PtFloors21To30, out string reason), reason);
		second.Dispose();
		Assert.Equal(0, service.ConsumerCount);
		service.Dispose();
	}

	[Fact]
	public void Duplicate_consumer_create_release_and_service_dispose_are_idempotent()
	{
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false);
		DeepDungeonScopeConsumer consumer = service.AcquireConsumer("duplicate");
		consumer.Dispose();
		consumer.Dispose();
		Assert.Equal(0, service.ConsumerCount);
		service.BindEvents();
		service.BindEvents();
		service.Dispose();
		service.Dispose();
		DeepDungeonScopeConsumer afterDispose = service.AcquireConsumer("after-dispose");
		DeepDungeonStateSnapshot state = State(4u, 21, DeepDungeonFloorKind.Mob);
		Assert.False(service.EvaluateReadOnlyForTests(in state, in state, PtFloors21To30, out string reason));
		Assert.Equal("scope-service-disposed", reason);
		afterDispose.Dispose();
	}

	[Fact]
	public void Logout_and_leave_invalidate_all_consumers_until_a_session_event()
	{
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false);
		DeepDungeonStateSnapshot state = State(4u, 21, DeepDungeonFloorKind.Mob);
		DeepDungeonScopeConsumer first = service.AcquireConsumer("first");
		DeepDungeonScopeConsumer second = service.AcquireConsumer("second");
		service.Invalidate("logout");
		Assert.False(service.EvaluateReadOnlyForTests(in state, in state, PtFloors21To30, out string firstReason));
		Assert.False(service.EvaluateReadOnlyForTests(in state, in state, PtFloors21To30, out string secondReason));
		Assert.Equal("invalidated:logout", firstReason);
		service.Invalidate("exit-deep-dungeon");
		Assert.False(service.EvaluateReadOnlyForTests(in state, in state, PtFloors21To30, out _));
		service.NoteSessionEvent();
		Assert.True(service.EvaluateReadOnlyForTests(in state, in state, PtFloors21To30, out string recovered), recovered);
		Assert.True(service.EvaluateReadOnlyForTests(in state, in state, PtFloors21To30, out recovered), recovered);
		first.Dispose();
		second.Dispose();
		service.Dispose();
	}

	[Fact]
	public void Same_dungeon_same_floor_reentry_recovers_after_session_event()
	{
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false);
		DeepDungeonStateSnapshot state = State(4u, 21, DeepDungeonFloorKind.Mob);
		DeepDungeonScopeConsumer consumer = service.AcquireConsumer("reentry");
		service.Invalidate("logout");
		Assert.False(service.EvaluateReadOnlyForTests(in state, in state, PtFloors21To30, out _));
		service.NoteSessionEvent();
		Assert.True(service.EvaluateReadOnlyForTests(in state, in state, PtFloors21To30, out string reason), reason);
		consumer.Dispose();
		service.Dispose();
	}

	[Fact]
	public void Shared_scope_rejects_engine_and_live_snapshot_mismatch_for_all_consumers()
	{
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false);
		DeepDungeonStateSnapshot engine = State(4u, 21, DeepDungeonFloorKind.Mob);
		DeepDungeonStateSnapshot live = State(4u, 30, DeepDungeonFloorKind.Boss);
		DeepDungeonScopeConsumer first = service.AcquireConsumer("first");
		DeepDungeonScopeConsumer second = service.AcquireConsumer("second");
		Assert.False(service.EvaluateReadOnlyForTests(in engine, in live, PtFloors21To30, out string firstReason));
		Assert.False(service.EvaluateReadOnlyForTests(in engine, in live, PtFloors21To30, out string secondReason));
		Assert.Equal("snapshot-live-mismatch", firstReason);
		Assert.Equal(firstReason, secondReason);
		first.Dispose();
		second.Dispose();
		service.Dispose();
	}

	[Fact]
	public void Consumer_A_reads_permission_without_changing_consumer_B_or_shared_snapshot()
	{
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false);
		DeepDungeonStateSnapshot latest = State(4u, 21, DeepDungeonFloorKind.Mob) with { Revision = 2L };
		DeepDungeonStateSnapshot old = latest with { Revision = 1L };
		service.Update(in latest);
		DeepDungeonScopeConsumer first = service.AcquireConsumer("first");
		DeepDungeonScopeConsumer second = service.AcquireConsumer("second");
		Assert.False(first.TryEvaluate(in old, out _, out string firstReason));
		Assert.Equal("engine-snapshot-stale", firstReason);
		Assert.Equal(2L, service.EngineSnapshotRevision);
		Assert.False(second.TryEvaluate(in old, out _, out string secondReason));
		Assert.Equal(firstReason, secondReason);
		Assert.True(service.EvaluateReadOnlyForTests(in latest, in latest, PtFloors21To30, out string reason), reason);
		first.Dispose();
		second.Dispose();
		service.Dispose();
	}

	[Fact]
	public void Released_consumer_cannot_read_or_modify_the_shared_permission()
	{
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false);
		DeepDungeonStateSnapshot state = State(4u, 21, DeepDungeonFloorKind.Mob) with { Revision = 7L };
		service.Update(in state);
		DeepDungeonScopeConsumer first = service.AcquireConsumer("first");
		DeepDungeonScopeConsumer second = service.AcquireConsumer("second");
		first.Dispose();
		Assert.False(first.TryEvaluate(in state, out _, out string reason));
		Assert.Equal("scope-consumer-released", reason);
		Assert.Equal(7L, service.EngineSnapshotRevision);
		Assert.True(service.EvaluateReadOnlyForTests(in state, in state, PtFloors21To30, out reason), reason);
		second.Dispose();
		service.Dispose();
	}

	[Fact]
	public void Invalidated_shared_snapshot_cannot_self_restore_permission()
	{
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false);
		DeepDungeonStateSnapshot old = State(4u, 21, DeepDungeonFloorKind.Mob) with { Revision = 1L };
		service.Update(in old);
		DeepDungeonScopeConsumer consumer = service.AcquireConsumer("consumer");
		service.Invalidate("logout");
		service.Update(in old);
		Assert.False(consumer.TryEvaluate(in old, out _, out string reason));
		Assert.False(service.EvaluateReadOnlyForTests(in old, in old, PtFloors21To30, out _));
		Assert.NotEqual("", reason);
		consumer.Dispose();
		service.Dispose();
	}

	[Fact]
	public void Shared_scope_event_source_subscriptions_are_single_and_released()
	{
		FakeScopeEvents events = new FakeScopeEvents();
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: true, events: events);
		Assert.Equal(1, events.TerritorySubscriptions);
		Assert.Equal(1, events.LoginSubscriptions);
		Assert.Equal(1, events.LogoutSubscriptions);
		service.BindEvents();
		service.BindEvents();
		DeepDungeonScopeConsumer first = service.AcquireConsumer("first");
		DeepDungeonScopeConsumer second = service.AcquireConsumer("second");
		Assert.Equal(1, events.TerritorySubscriptions);
		Assert.Equal(1, events.LoginSubscriptions);
		Assert.Equal(1, events.LogoutSubscriptions);
		first.Dispose();
		Assert.Equal(1, events.TerritorySubscriptions);
		Assert.Equal(1, events.LoginSubscriptions);
		Assert.Equal(1, events.LogoutSubscriptions);
		service.Dispose();
		service.Dispose();
		Assert.Equal(0, events.TerritorySubscriptions);
		Assert.Equal(0, events.LoginSubscriptions);
		Assert.Equal(0, events.LogoutSubscriptions);
		second.Dispose();
		DeepDungeonScopeService recreated = new DeepDungeonScopeService(bindEvents: true, events: events);
		Assert.Equal(1, events.TerritorySubscriptions);
		Assert.Equal(1, events.LoginSubscriptions);
		Assert.Equal(1, events.LogoutSubscriptions);
		recreated.Dispose();
	}

	[Fact]
	public void Read_only_test_evaluation_does_not_mutate_shared_gate_permission()
	{
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false);
		DeepDungeonStateSnapshot state = State(4u, 21, DeepDungeonFloorKind.Mob);
		service.Update(in state);
		service.Invalidate("logout");
		Assert.True(service.IsInvalidated);
		Assert.False(service.EvaluateReadOnlyForTests(in state, in state, PtFloors21To30, out _));
		Assert.True(service.IsInvalidated);
		service.NoteSessionEvent();
		Assert.True(service.EvaluateReadOnlyForTests(in state, in state, PtFloors21To30, out string reason), reason);
		Assert.True(service.IsInvalidated);
		service.Dispose();
	}

	[Fact]
	public void Old_confirmation_cannot_survive_session_generation_change()
	{
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false);
		AutoSprintDispatchLedger ledger = new AutoSprintDispatchLedger(new AutoSprintAttemptGate(), new AutoSprintConfirmationWindow());
		ledger.CompleteAttempt(1.0, success: true);
		Assert.True(ledger.ConfirmationPending);
		long oldGeneration = service.SessionGeneration;
		service.Invalidate("logout");
		Assert.True(service.SessionGeneration > oldGeneration);
		ledger.ResetSession();
		Assert.False(ledger.ConfirmationPending);
		Assert.Equal(0, ledger.ConfirmedSubmissionCount);
		Assert.Equal(AutoSprintStatusTransition.Gained, ledger.ObserveSprintStatus(2.0, active: true));
		Assert.Equal(0, ledger.ConfirmedSubmissionCount);
		Assert.Equal(1, ledger.IndependentBuffGainCount);
		service.Dispose();
	}

	[Fact]
	public void Disposed_shared_scope_fails_closed_without_affecting_other_features()
	{
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false);
		DeepDungeonScopeConsumer consumer = service.AcquireConsumer("consumer");
		DeepDungeonStateSnapshot state = State(4u, 21, DeepDungeonFloorKind.Mob);
		service.Update(in state);
		service.Dispose();
		Assert.False(consumer.TryEvaluate(in state, out _, out string reason));
		Assert.Equal("scope-service-disposed", reason);
		Assert.False(consumer.TryAuthorizeManual(out _, out reason));
		Assert.Equal("scope-service-disposed", reason);
		consumer.Dispose();
	}

	[Fact]
	public void Old_session_generation_changes_on_invalidation_and_new_session_gets_fresh_generation()
	{
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false);
		DeepDungeonStateSnapshot state = State(4u, 21, DeepDungeonFloorKind.Mob);
		DeepDungeonScopeConsumer consumer = service.AcquireConsumer("session");
		long initial = service.SessionGeneration;
		service.Invalidate("logout");
		Assert.True(service.SessionGeneration > initial);
		service.NoteSessionEvent();
		Assert.True(service.EvaluateReadOnlyForTests(in state, in state, PtFloors21To30, out string reason), reason);
		Assert.Equal(initial + 1, service.SessionGeneration);
		consumer.Dispose();
		service.Dispose();
	}

	private sealed class FakeScopeEvents : IDeepDungeonScopeEvents
	{
		private Action<uint>? _territoryChanged;

		private Action? _login;

		private Action<int, int>? _logout;

		internal int TerritorySubscriptions => _territoryChanged?.GetInvocationList().Length ?? 0;

		internal int LoginSubscriptions => _login?.GetInvocationList().Length ?? 0;

		internal int LogoutSubscriptions => _logout?.GetInvocationList().Length ?? 0;

		public event Action<uint> TerritoryChanged
		{
			add
			{
				_territoryChanged += value;
			}
			remove
			{
				_territoryChanged -= value;
			}
		}

		public event Action Login
		{
			add
			{
				_login += value;
			}
			remove
			{
				_login -= value;
			}
		}

		public event Action<int, int> Logout
		{
			add
			{
				_logout += value;
			}
			remove
			{
				_logout -= value;
			}
		}
	}

	private static DeepDungeonStateSnapshot State(uint dungeonId, byte floor, DeepDungeonFloorKind kind)
	{
		return new DeepDungeonStateSnapshot(
			IsValid: true,
			IsInDeepDungeonTerritory: true,
			IsInDuty: true,
			DungeonId: dungeonId,
			Floor: floor,
			FloorKind: kind,
			IsTransitioning: false,
			Revision: 1L);
	}
}
