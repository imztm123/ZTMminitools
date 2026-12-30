using System;
using System.Reflection;
using System.Text.Json;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Actions;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Runtime;
using MasterPlayer.MechanicRuntime;
using Xunit;

namespace FsdInteractionChecks;

[Collection("Batch5StatefulControllers")]
public sealed class Batch5ForceMovementTests
{
	private static readonly ForceMovementSafetySnapshot Safe = new(
		LocalPlayerAvailable: true,
		LocalPlayerDead: false,
		MechanicMovementBlocked: false,
		MechanicActionsBlocked: false,
		Casting: false,
		Occupied: false,
		Transitioning: false,
		EncounterHoldMovement: false);

	[Fact]
	public void Force_movement_defaults_off_and_round_trips_with_explicit_false()
	{
		FsdSettings defaults = new FsdSettings();
		Assert.False(defaults.ForceMovementEnabled);

		FsdSettings configured = new FsdSettings { ForceMovementEnabled = true };
		string json = JsonSerializer.Serialize(configured);
		FsdSettings loaded = JsonSerializer.Deserialize<FsdSettings>(json) ?? throw new InvalidOperationException("settings deserialize failed");
		Assert.True(loaded.ForceMovementEnabled);

		FsdSettings explicitFalse = JsonSerializer.Deserialize<FsdSettings>("{\"ForceMovementEnabled\":false}") ?? throw new InvalidOperationException("settings deserialize failed");
		Assert.False(explicitFalse.ForceMovementEnabled);
	}

	[Fact]
	public void Force_movement_scope_allows_deep_dungeon_and_pauses_outside_and_transition()
	{
		DeepDungeonStateSnapshot valid = State(4u, 21, DeepDungeonFloorKind.Mob);
		FakeLiveSource live = new FakeLiveSource(valid, 1283u);
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false, liveSource: live);
		service.Update(in valid);
		FsdSettings settings = new FsdSettings { ForceMovementEnabled = true };
		FakeForceHook hook = new FakeForceHook();
		ForceMovementController controller = new ForceMovementController(settings, service, safetyProvider: () => Safe, hookFactory: () => hook);
		controller.Update(in valid);
		Assert.True(controller.IsScopeAllowed);
		Assert.NotNull(hook.Permission);
		Assert.True(hook.Permission());

		DeepDungeonStateSnapshot outside = valid with { IsInDeepDungeonTerritory = false, IsInDuty = false, IsValid = false };
		live.Snapshot = outside;
		controller.Update(in valid);
		Assert.False(controller.IsScopeAllowed);
		Assert.Null(hook.Permission);

		live.Snapshot = valid;
		controller.Update(in valid);
		Assert.True(controller.IsScopeAllowed);
		service.Dispose();
		controller.Dispose();
	}

	[Fact]
	public void Force_movement_allows_boss_floor_and_rejects_unknown_or_transitioning()
	{
		DeepDungeonStateSnapshot boss = State(4u, 30, DeepDungeonFloorKind.Boss);
		FakeLiveSource live = new FakeLiveSource(boss, 1283u);
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false, liveSource: live);
		service.Update(in boss);
		ForceMovementController controller = new ForceMovementController(new FsdSettings { ForceMovementEnabled = true }, service, safetyProvider: () => Safe, hookFactory: () => new FakeForceHook());
		controller.Update(in boss);
		Assert.True(controller.IsScopeAllowed);
		DeepDungeonStateSnapshot transition = boss with { IsTransitioning = true };
		live.Snapshot = transition;
		controller.Update(in boss);
		Assert.False(controller.IsScopeAllowed);
		controller.Dispose();
		service.Dispose();
	}

	[Fact]
	public void Force_movement_safety_blocks_mechanics_hold_casting_occupied_and_unknown_player()
	{
		DeepDungeonStateSnapshot state = State(4u, 21, DeepDungeonFloorKind.Mob);
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false, liveSource: new FakeLiveSource(state, 1283u));
		service.Update(in state);
		ForceMovementSafetySnapshot safety = Safe;
		FakeForceHook hook = new FakeForceHook();
		ForceMovementController controller = new ForceMovementController(new FsdSettings { ForceMovementEnabled = true }, service, safetyProvider: () => safety, hookFactory: () => hook);
		controller.Update(in state);
		Assert.True(hook.Permission());
		foreach (ForceMovementSafetySnapshot blocked in new[]
		{
			Safe with { MechanicMovementBlocked = true },
			Safe with { MechanicActionsBlocked = true },
			Safe with { EncounterHoldMovement = true },
			Safe with { FsdInteractionProtected = true },
			Safe with { AnimationLocked = true },
			Safe with { AnimationStateUnavailable = true },
			Safe with { RecoveryDispatchedThisFrame = true },
			Safe with { Casting = true },
			Safe with { Occupied = true },
			Safe with { Transitioning = true },
			Safe with { LocalPlayerAvailable = false },
			Safe with { LocalPlayerDead = true }
		})
		{
			safety = blocked;
			controller.Update(in state);
			Assert.False(hook.Permission(), blocked.ToString());
		}
		safety = Safe;
		controller.Update(in state);
		Assert.True(hook.Permission());
		controller.Dispose();
		service.Dispose();
	}

	[Fact]
	public void Force_movement_initialization_failure_disables_only_force_module()
	{
		DeepDungeonStateSnapshot state = State(4u, 21, DeepDungeonFloorKind.Mob);
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false, liveSource: new FakeLiveSource(state, 1283u));
		service.Update(in state);
		FsdSettings settings = new FsdSettings
		{
			AutoSprint = true,
			AntiKnockback = true,
			MovementSpeedEnabled = true,
			ForceMovementEnabled = true
		};
		FakeForceHook hook = new FakeForceHook { InitializeSucceeds = false };
		ForceMovementController controller = new ForceMovementController(settings, service, safetyProvider: () => Safe, hookFactory: () => hook);
		controller.Update(in state);
		Assert.True(controller.IsUnavailable);
		Assert.Equal(TwTrace.Enabled,settings.ForceMovementEnabled);
        Assert.False(controller.IsReady);
        Assert.False(controller.IsSafetyAllowed);
		Assert.True(settings.AutoSprint);
		Assert.True(settings.AntiKnockback);
		Assert.True(settings.MovementSpeedEnabled);
		controller.Dispose();
		service.Dispose();
	}

	[Fact]
	public void Force_movement_toggle_one_hundred_times_reuses_hook_and_disposes_once()
	{
		DeepDungeonStateSnapshot state = State(4u, 21, DeepDungeonFloorKind.Mob);
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false, liveSource: new FakeLiveSource(state, 1283u));
		service.Update(in state);
		FsdSettings settings = new FsdSettings { ForceMovementEnabled = false };
		FakeForceHook hook = new FakeForceHook();
		ForceMovementController controller = new ForceMovementController(settings, service, safetyProvider: () => Safe, hookFactory: () => hook);
		for (int i = 0; i < 100; i++)
		{
			settings.ForceMovementEnabled = true;
			controller.Update(in state);
			Assert.NotNull(hook.Permission);
			settings.ForceMovementEnabled = false;
			controller.Update(in state);
			Assert.Null(hook.Permission);
		}
		Assert.Equal(1, hook.InitializeCalls);
		controller.Dispose();
		controller.Dispose();
		Assert.Equal(1, hook.DisposeCalls);
		service.Dispose();
	}

	[Fact]
	public void Force_movement_replacement_old_dispose_keeps_new_owner()
	{
		DeepDungeonStateSnapshot state = State(4u, 21, DeepDungeonFloorKind.Mob);
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false, liveSource: new FakeLiveSource(state, 1283u));
		service.Update(in state);
		FsdSettings settings = new FsdSettings { ForceMovementEnabled = true };
		FakeForceHook oldHook = new FakeForceHook();
		FakeForceHook newHook = new FakeForceHook();
		ForceMovementController oldController = new ForceMovementController(settings, service, safetyProvider: () => Safe, hookFactory: () => oldHook);
		ForceMovementController newController = new ForceMovementController(settings, service, safetyProvider: () => Safe, hookFactory: () => newHook);
		oldController.Update(in state);
		newController.Update(in state);
		Assert.True(oldController.IsOperationalOwner);
		Assert.False(newController.IsOperationalOwner);
		Assert.NotNull(oldHook.Permission);
		Assert.Null(newHook.Permission);
		oldController.Dispose();
		newController.Update(in state);
		Assert.True(newController.IsOperationalOwner);
		Assert.NotNull(newHook.Permission);
		newController.Dispose();
		service.Dispose();
	}

	[Fact]
	public void Force_movement_pending_hoard_does_not_by_itself_block_permission()
	{
		DeepDungeonStateSnapshot state = State(4u, 21, DeepDungeonFloorKind.Mob);
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false, liveSource: new FakeLiveSource(state, 1283u));
		service.Update(in state);
		FloorKnowledge floor = new FloorKnowledge(1L, 4u, 21, 0, 0);
		floor.HoardChestRetry.GetOrCreate(System.Numerics.Vector3.Zero);
		Assert.True(floor.HoardChestRetry.HasPending);
		FakeForceHook hook = new FakeForceHook();
		ForceMovementController controller = new ForceMovementController(new FsdSettings { ForceMovementEnabled = true }, service, safetyProvider: () => Safe, hookFactory: () => hook);
		controller.Update(in state);
		Assert.True(hook.Permission());
		controller.Dispose();
		service.Dispose();
	}

	[Fact]
	public void Force_movement_diagnostics_cap_same_and_alternating_calls()
	{
		DateTime now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		int same = 0;
		int alternating = 0;
		DateTime sameLast = DateTime.MinValue;
		DateTime alternatingLast = DateTime.MinValue;
		for (int i = 0; i < 600; i++)
		{
			if (ForceMovementHook.ShouldEmitDetourDiagnostic(i + 1, sameLast, now))
			{
				same++;
				sameLast = now;
			}
			if (ForceMovementHook.ShouldEmitDetourDiagnostic(i + 1, alternatingLast, now.AddSeconds(i % 2)))
			{
				alternating++;
				alternatingLast = now.AddSeconds(i % 2);
			}
		}
		Assert.Equal(3, same);
		Assert.True(alternating <= 4);
	}

	[Fact]
	public void Force_movement_scope_invalidation_and_session_event_recovery()
	{
		DeepDungeonStateSnapshot valid = State(4u, 21, DeepDungeonFloorKind.Mob);
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false, liveSource: new FakeLiveSource(valid, 1283u));
		service.Update(in valid);
		FakeForceHook hook = new FakeForceHook();
		ForceMovementController controller = new ForceMovementController(new FsdSettings { ForceMovementEnabled = true }, service, safetyProvider: () => Safe, hookFactory: () => hook);
		controller.Update(in valid);
		Assert.NotNull(hook.Permission);
		service.Invalidate("logout");
		controller.Update(in valid);
		Assert.False(controller.IsScopeAllowed);
		Assert.Null(hook.Permission);
		service.NoteSessionEvent();
		service.Update(in valid);
		controller.Update(in valid);
		Assert.True(controller.IsScopeAllowed);
		Assert.NotNull(hook.Permission);
		controller.Dispose();
		service.Dispose();
	}

	[Fact]
	public void Force_movement_safety_provider_failure_defaults_off()
	{
		DeepDungeonStateSnapshot state = State(4u, 21, DeepDungeonFloorKind.Mob);
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false, liveSource: new FakeLiveSource(state, 1283u));
		service.Update(in state);
		FakeForceHook hook = new FakeForceHook();
		ForceMovementController controller = new ForceMovementController(new FsdSettings { ForceMovementEnabled = true }, service, safetyProvider: () => throw new InvalidOperationException("safety read"), hookFactory: () => hook);
		controller.Update(in state);
		Assert.False(controller.IsSafetyAllowed);
		Assert.NotNull(hook.Permission);
		Assert.False(hook.Permission());
		controller.Dispose();
		service.Dispose();
	}

	[Fact]
	public void Force_movement_repeated_scope_entry_and_exit_cycles()
	{
		DeepDungeonStateSnapshot valid = State(4u, 21, DeepDungeonFloorKind.Mob);
		DeepDungeonStateSnapshot outside = valid with { IsInDeepDungeonTerritory = false, IsInDuty = false, IsValid = false };
		FakeLiveSource live = new FakeLiveSource(valid, 1283u);
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false, liveSource: live);
		service.Update(in valid);
		FakeForceHook hook = new FakeForceHook();
		ForceMovementController controller = new ForceMovementController(new FsdSettings { ForceMovementEnabled = true }, service, safetyProvider: () => Safe, hookFactory: () => hook);
		for (int i = 0; i < 10; i++)
		{
			live.Snapshot = valid;
			controller.Update(in valid);
			Assert.True(controller.IsScopeAllowed);
			Assert.NotNull(hook.Permission);
			live.Snapshot = outside;
			controller.Update(in valid);
			Assert.False(controller.IsScopeAllowed);
			Assert.Null(hook.Permission);
		}
		controller.Dispose();
		service.Dispose();
	}

	[Fact]
	public void Force_movement_rejects_unknown_floor_kind()
	{
		DeepDungeonStateSnapshot unknown = State(4u, 100, DeepDungeonFloorKind.Unknown);
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false, liveSource: new FakeLiveSource(unknown, 1283u));
		service.Update(in unknown);
		FakeForceHook hook = new FakeForceHook();
		ForceMovementController controller = new ForceMovementController(new FsdSettings { ForceMovementEnabled = true }, service, safetyProvider: () => Safe, hookFactory: () => hook);
		controller.Update(in unknown);
		Assert.False(controller.IsScopeAllowed);
		Assert.Null(hook.Permission);
		controller.Dispose();
		service.Dispose();
	}

	[Fact]
	public void Force_movement_config_round_trip_preserves_other_switches()
	{
		FsdSettings settings = new FsdSettings
		{
			AutoSprint = true,
			AntiKnockback = true,
			MovementSpeedEnabled = true,
			ForceMovementEnabled = true
		};
		string json = JsonSerializer.Serialize(settings);
		FsdSettings loaded = JsonSerializer.Deserialize<FsdSettings>(json) ?? throw new InvalidOperationException("settings deserialize failed");
		Assert.True(loaded.AutoSprint);
		Assert.True(loaded.AntiKnockback);
		Assert.True(loaded.MovementSpeedEnabled);
		Assert.True(loaded.ForceMovementEnabled);
	}

	[Fact]
	public void Force_movement_close_does_not_release_other_controllers()
	{
		DeepDungeonStateSnapshot state = State(4u, 21, DeepDungeonFloorKind.Mob);
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false, liveSource: new FakeLiveSource(state, 1283u));
		service.Update(in state);
		FsdSettings settings = new FsdSettings
		{
			AntiKnockback = true,
			MovementSpeedEnabled = true,
			ForceMovementEnabled = true
		};
		FakeAntiKnockbackHook antiHook = new FakeAntiKnockbackHook();
		FakeMovementSpeedHook speedHook = new FakeMovementSpeedHook();
		FakeForceHook forceHook = new FakeForceHook();
		AntiKnockbackController anti = new AntiKnockbackController(settings, service, () => antiHook);
		MovementSpeedController speed = new MovementSpeedController(settings, service, () => speedHook);
		ForceMovementController force = new ForceMovementController(settings, service, safetyProvider: () => Safe, hookFactory: () => forceHook);
		anti.Update(in state);
		speed.Update(in state);
		force.Update(in state);
		Assert.Equal(3, service.ConsumerCount);
		settings.ForceMovementEnabled = false;
		force.Update(in state);
		Assert.Null(forceHook.Permission);
		Assert.NotNull(speedHook.Permission);
		Assert.NotNull(antiHook.Permission);
		Assert.True(anti.IsScopeAllowed);
		Assert.True(speed.IsScopeAllowed);
		force.Dispose();
		Assert.NotNull(speedHook.Permission);
		Assert.NotNull(antiHook.Permission);
		anti.Dispose();
		speed.Dispose();
		service.Dispose();
	}

	[Fact]
	public void Force_movement_normal_safety_is_reachable_without_identity_injection()
	{
		DeepDungeonStateSnapshot state = State(4u, 21, DeepDungeonFloorKind.Mob);
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false, liveSource: new FakeLiveSource(state, 1283u));
		service.Update(in state);
		ForceMovementController controller = new ForceMovementController(new FsdSettings { ForceMovementEnabled = true }, service, safetyProvider: () => Safe, hookFactory: () => new FakeForceHook());
		controller.Update(in state);
		Assert.True(controller.IsScopeAllowed);
		Assert.True(controller.IsSafetyAllowed);
		Assert.True(controller.IsReady);
		Assert.False(controller.IsUnavailable);
		controller.Dispose();
		service.Dispose();
	}

	[Fact]
	public void Force_movement_does_not_depend_on_other_fsd_automation_switches()
	{
		DeepDungeonStateSnapshot state = State(4u, 21, DeepDungeonFloorKind.Mob);
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false, liveSource: new FakeLiveSource(state, 1283u));
		service.Update(in state);
		FsdSettings settings = new FsdSettings
		{
			AutoSprint = false,
			AntiKnockback = false,
			MovementSpeedEnabled = false,
			ForceMovementEnabled = true
		};
		FakeForceHook hook = new FakeForceHook();
		ForceMovementController controller = new ForceMovementController(settings, service, safetyProvider: () => Safe, hookFactory: () => hook);
		controller.Update(in state);
		Assert.True(hook.Permission());
		controller.Dispose();
		service.Dispose();
	}

	[Fact]
	public void Force_movement_animation_state_unavailable_blocks_and_recovers()
	{
		DeepDungeonStateSnapshot state = State(4u, 21, DeepDungeonFloorKind.Mob);
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false, liveSource: new FakeLiveSource(state, 1283u));
		service.Update(in state);
		bool unavailable = true;
		FakeForceHook hook = new FakeForceHook();
		ForceMovementController controller = new ForceMovementController(new FsdSettings { ForceMovementEnabled = true }, service, safetyProvider: () => Safe with { AnimationStateUnavailable = unavailable }, hookFactory: () => hook);
		controller.Update(in state);
		Assert.False(hook.Permission());
		unavailable = false;
		controller.Update(in state);
		Assert.True(hook.Permission());
		controller.Dispose();
		service.Dispose();
	}

	[Fact]
	public void Force_movement_recovery_dispatch_same_frame_blocks_then_clears()
	{
		DeepDungeonStateSnapshot state = State(4u, 21, DeepDungeonFloorKind.Mob);
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false, liveSource: new FakeLiveSource(state, 1283u));
		service.Update(in state);
		bool recoveryDispatched = true;
		FakeForceHook hook = new FakeForceHook();
		ForceMovementController controller = new ForceMovementController(new FsdSettings { ForceMovementEnabled = true }, service, safetyProvider: () => Safe with { RecoveryDispatchedThisFrame = recoveryDispatched }, hookFactory: () => hook);
		controller.Update(in state);
		Assert.False(hook.Permission());
		recoveryDispatched = false;
		controller.Update(in state);
		Assert.True(hook.Permission());
		controller.Dispose();
		service.Dispose();
	}

	[Fact]
	public void Force_movement_waits_for_chest_commit_not_travel()
	{
		DeepDungeonStateSnapshot state = State(4u, 21, DeepDungeonFloorKind.Mob);
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false, liveSource: new FakeLiveSource(state, 1283u));
		service.Update(in state);
		OpenChestOp chest = new OpenChestOp(new ChestInteractionTarget(System.Numerics.Vector3.Zero, FloorChestKind.Banded));
		Assert.False(chest.ProtectsCommit);
		FakeForceHook hook = new FakeForceHook();
		ForceMovementController controller = new ForceMovementController(new FsdSettings { ForceMovementEnabled = true }, service, safetyProvider: () => Safe, fsdInteractionProvider: () => chest.ProtectsCommit, hookFactory: () => hook);
		controller.Update(in state);
		Assert.True(hook.Permission());
		SetPrivateField(chest, "_preWaitSince", DateTime.UtcNow);
		Assert.True(chest.ProtectsCommit);
		controller.Update(in state);
		Assert.False(hook.Permission());
		SetPrivateField(chest, "_preWaitSince", default(DateTime));
		controller.Update(in state);
		Assert.True(hook.Permission());
		controller.Dispose();
		service.Dispose();
	}

	[Fact]
	public void Force_movement_exception_revokes_permission_until_safe_update()
	{
		DeepDungeonStateSnapshot state = State(4u, 21, DeepDungeonFloorKind.Mob);
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false, liveSource: new FakeLiveSource(state, 1283u));
		service.Update(in state);
		FakeForceHook hook = new FakeForceHook();
		ForceMovementController controller = new ForceMovementController(new FsdSettings { ForceMovementEnabled = true }, service, safetyProvider: () => Safe, hookFactory: () => hook);
		controller.Update(in state);
		Assert.NotNull(hook.Permission);
		controller.ReportException(new InvalidOperationException("simulated update error"), "update");
		Assert.Null(hook.Permission);
		Assert.False(controller.IsScopeAllowed);
		Assert.False(controller.IsSafetyAllowed);
		controller.Update(in state);
		Assert.NotNull(hook.Permission);
		Assert.True(hook.Permission());
		controller.Dispose();
		service.Dispose();
	}

	[Fact]
	public void Force_movement_hook_diagnostics_disable_when_permission_cleared()
	{
		ForceMovementHook hook = new ForceMovementHook();
		hook.SetPermission(() => true);
		Assert.True(hook.DiagnosticsEnabled);
		hook.SetPermission(null);
		Assert.False(hook.DiagnosticsEnabled);
	}

	[Fact]
	public void Force_movement_log_exception_is_contained()
	{
		ForceMovementHook.SafeLog(() => throw new InvalidOperationException("simulated log failure"));
	}

	[Fact]
	public void Four_features_have_sixteen_independent_switch_combinations()
	{
		PropertyInfo frameworkProperty = typeof(Service).GetProperty("Framework", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic) ?? throw new InvalidOperationException("Service.Framework not found");
		PropertyInfo logProperty = typeof(Service).GetProperty("Log", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic) ?? throw new InvalidOperationException("Service.Log not found");
		PropertyInfo objectsProperty = typeof(Service).GetProperty("GameObjects", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic) ?? throw new InvalidOperationException("Service.GameObjects not found");
		object? previousFramework = frameworkProperty.GetValue(null);
		object? previousLog = logProperty.GetValue(null);
		object? previousObjects = objectsProperty.GetValue(null);
		IFramework fakeFramework = DispatchProxy.Create<IFramework, FakeFrameworkProxy>();
		IPluginLog fakeLog = DispatchProxy.Create<IPluginLog, FakeLogProxy>();
		IObjectTable fakeObjects = DispatchProxy.Create<IObjectTable, FakeFrameworkProxy>();
		try
		{
			frameworkProperty.SetValue(null, fakeFramework);
			logProperty.SetValue(null, fakeLog);
			objectsProperty.SetValue(null, fakeObjects);
			foreach (bool autoSprint in new[] { false, true })
			{
				foreach (bool antiKnockback in new[] { false, true })
				{
					foreach (bool movementSpeed in new[] { false, true })
					{
						foreach (bool forceMovement in new[] { false, true })
						{
							FsdSettings settings = new FsdSettings
							{
								AutoSprint = autoSprint,
								AntiKnockback = antiKnockback,
								MovementSpeedEnabled = movementSpeed,
								ForceMovementEnabled = forceMovement
							};
							DeepDungeonStateSnapshot state = State(4u, 21, DeepDungeonFloorKind.Mob);
							DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false, liveSource: new FakeLiveSource(state, 1283u));
							service.Update(in state);
							AutoSprintController auto = new AutoSprintController(settings, null, service);
							AntiKnockbackController anti = new AntiKnockbackController(settings, service, () => new FakeAntiKnockbackHook());
							MovementSpeedController speed = new MovementSpeedController(settings, service, () => new FakeMovementSpeedHook());
							ForceMovementController force = new ForceMovementController(settings, service, safetyProvider: () => Safe, hookFactory: () => new FakeForceHook());
							auto.Update(in state, priorityOperationActive: false);
							anti.Update(in state);
							speed.Update(in state);
							force.Update(in state);
							Assert.Equal(autoSprint, settings.AutoSprint);
							Assert.Equal(antiKnockback, settings.AntiKnockback);
							Assert.Equal(movementSpeed, settings.MovementSpeedEnabled);
							Assert.Equal(forceMovement, settings.ForceMovementEnabled);
							Assert.Equal(4, service.ConsumerCount);
							force.Dispose();
							Assert.Equal(3, service.ConsumerCount);
							speed.Dispose();
							anti.Dispose();
							auto.Dispose();
							Assert.Equal(0, service.ConsumerCount);
							service.Dispose();
						}
					}
				}
			}
		}
		finally
		{
			frameworkProperty.SetValue(null, previousFramework);
			logProperty.SetValue(null, previousLog);
			objectsProperty.SetValue(null, previousObjects);
		}
	}

	    [Fact]
    public void Force_failure_does_not_repeat_every_frame_or_damage_a_per_dungeon_profile()
    {
        FsdSettings config=new(){ForceMovementEnabled=false,SeparateMovement=true,MovementSpeedEnabled=true,AutoSprint=true,AntiKnockback=true};
        var area=config.MovementFor(2);
        area.ForceMovementEnabled=true;
        config.SelectMovementScope(2,false);
        var state=State(2,61,DeepDungeonFloorKind.Mob);
        using var scope=new DeepDungeonScopeService(bindEvents:false,liveSource:new FakeLiveSource(state,774));
        scope.Update(in state);
        var first=new FakeForceHook{InitializeSucceeds=false};
        var next=new FakeForceHook();
        int attempts=0;
        using var ctl=new ForceMovementController(config,scope,safetyProvider:()=>Safe,hookFactory:()=> ++attempts==1?first:next);
        for(int frame=0;frame<900;frame++)ctl.Update(in state);
        Assert.Equal(1,attempts);
        Assert.False(ctl.IsReady);
        Assert.True(ctl.IsUnavailable);
        Assert.Equal(TwTrace.Enabled,area.ForceMovementEnabled);
        Assert.False(config.ForceMovementEnabled);
        Assert.True(area.AutoSprint && area.AntiKnockback && area.MovementSpeedEnabled);
        Assert.Equal(1,first.DisposeCalls);
        area.ForceMovementEnabled=false;
        ctl.Update(in state);
        area.ForceMovementEnabled=true;
        ctl.Update(in state);
        Assert.True(ctl.IsReady);
        Assert.False(ctl.IsUnavailable);
        Assert.Equal(2,attempts);
    }

    [Fact]
    public void Temporary_orthos_override_is_not_a_user_setting()
    {
        FsdSettings config=new(){SeparateMovement=true};
        config.SelectMovementScope(3,true);
        var state=State(3,80,DeepDungeonFloorKind.Boss);
        using var scope=new DeepDungeonScopeService(bindEvents:false,liveSource:new FakeLiveSource(state,1106));
        scope.Update(in state);
        var hook=new FakeForceHook();
        using var ctl=new ForceMovementController(config,scope,safetyProvider:()=>Safe,hookFactory:()=>hook);
        ctl.Update(in state);
        Assert.True(config.InspectMovement().Guard);
        Assert.True(config.UseForceMovement());
        Assert.False(config.ActiveMovement().ForceMovementEnabled);
        config.SelectMovementScope(3,false);
        ctl.Update(in state);
        Assert.False(config.UseForceMovement());
        Assert.Null(hook.Permission);
        Assert.False(config.ForceMovementEnabled);
    }

    private sealed class FakeForceHook : IForceMovementHook
	{
		internal bool InitializeSucceeds { get; set; } = true;

		internal int InitializeCalls { get; private set; }

		internal int DisposeCalls { get; private set; }

		internal Func<bool>? Permission { get; private set; }

		public bool IsAvailable { get; private set; }

		public bool TryInitialize(out string failure)
		{
			InitializeCalls++;
			failure = InitializeSucceeds ? string.Empty : "fake-force-init-failure";
			IsAvailable = InitializeSucceeds;
			return InitializeSucceeds;
		}

		public void SetPermission(Func<bool>? permission)
		{
			Permission = permission;
		}

		public void Dispose()
		{
			DisposeCalls++;
			IsAvailable = false;
		}
	}

	private sealed class FakeMovementSpeedHook : IMovementSpeedHook
	{
		internal Func<bool>? Permission { get; private set; }

		public bool IsAvailable => true;

		public bool TryInitialize(out string failure)
		{
			failure = string.Empty;
			return true;
		}

		public void SetPermission(Func<bool>? permission) => Permission = permission;

		public void SetSpeedIncrease(float increase)
		{
		}

		public void SetObjectToken(MovementObjectToken? token)
		{
		}

		public void Dispose()
		{
		}
	}

	private sealed class FakeAntiKnockbackHook : IAntiKnockbackHook
	{
		internal Func<bool>? Permission { get; private set; }

		public bool IsAvailable => true;

		public bool TryInitialize(out string failure)
		{
			failure = string.Empty;
			return true;
		}

		public void SetPermission(Func<bool>? permission)
		{
			Permission = permission;
		}

		public void Dispose()
		{
		}
	}

	private sealed class FakeLiveSource : IDeepDungeonLiveSnapshotSource
	{
		internal DeepDungeonStateSnapshot Snapshot;

		private readonly uint _territoryId;

		internal FakeLiveSource(DeepDungeonStateSnapshot snapshot, uint territoryId)
		{
			Snapshot = snapshot;
			_territoryId = territoryId;
		}

		public bool TryReadLive(out DeepDungeonStateSnapshot snapshot, out uint territoryId, out string reason)
		{
			snapshot = Snapshot;
			territoryId = _territoryId;
			reason = Snapshot.IsValid ? string.Empty : "fake-live-invalid";
			return Snapshot.IsValid;
		}
	}

	private static void SetPrivateField<T>(object instance, string name, T value)
	{
		FieldInfo field = instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic) ?? throw new InvalidOperationException("field not found: " + name);
		field.SetValue(instance, value);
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

	private class FakeLogProxy : DispatchProxy
	{
		protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
		{
			Type returnType = targetMethod?.ReturnType ?? typeof(void);
			return returnType == typeof(void) ? null : (returnType.IsValueType ? Activator.CreateInstance(returnType) : null);
		}
	}

	private class FakeFrameworkProxy : DispatchProxy
	{
		protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
		{
			if (targetMethod?.Name == "get_IsInFrameworkUpdateThread")
			{
				return true;
			}
			Type returnType = targetMethod?.ReturnType ?? typeof(void);
			return returnType == typeof(void) ? null : (returnType.IsValueType ? Activator.CreateInstance(returnType) : null);
		}
	}
}
