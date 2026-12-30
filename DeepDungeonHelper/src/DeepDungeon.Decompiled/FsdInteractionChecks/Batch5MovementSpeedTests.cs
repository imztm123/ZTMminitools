using System;
using System.Text.Json;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Actions;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

[Collection("Batch5StatefulControllers")]
public sealed class Batch5MovementSpeedTests
{
	[Fact]
	public void Movement_speed_config_defaults_normalizes_and_round_trips()
	{
		FsdSettings defaults = new FsdSettings();
		Assert.False(defaults.MovementSpeedEnabled);
		Assert.Equal(0.70f, defaults.MovementSpeedIncrease);

		defaults.MovementSpeedIncrease = float.NaN;
		Assert.Equal(0.70f, defaults.MovementSpeedIncrease);
		defaults.MovementSpeedIncrease = float.PositiveInfinity;
		Assert.Equal(0.70f, defaults.MovementSpeedIncrease);
		defaults.MovementSpeedIncrease = 99f;
		Assert.Equal(5f, defaults.MovementSpeedIncrease);
		defaults.MovementSpeedIncrease = -1f;
		Assert.Equal(0f, defaults.MovementSpeedIncrease);
		defaults.MovementSpeedIncrease = 0.705f;
		Assert.Equal(0.71f, defaults.MovementSpeedIncrease);
		defaults.MovementSpeedIncrease = 0.704f;
		Assert.Equal(0.70f, defaults.MovementSpeedIncrease);

		FsdSettings configured = new FsdSettings
		{
			MovementSpeedEnabled = true,
			MovementSpeedIncrease = 1.37f
		};
		string json = JsonSerializer.Serialize(configured);
		Assert.DoesNotContain("MaxAcceleration", json);
		FsdSettings loaded = JsonSerializer.Deserialize<FsdSettings>(json) ?? throw new InvalidOperationException("settings deserialize failed");
		Assert.True(loaded.MovementSpeedEnabled);
		Assert.Equal(1.37f, loaded.MovementSpeedIncrease);

		FsdSettings legacy = JsonSerializer.Deserialize<FsdSettings>("{}") ?? throw new InvalidOperationException("settings deserialize failed");
		Assert.False(legacy.MovementSpeedEnabled);
		Assert.Equal(0.70f, legacy.MovementSpeedIncrease);

		FsdSettings retiredAcceleration = JsonSerializer.Deserialize<FsdSettings>("{\"MovementSpeedEnabled\":true,\"MaxAccelerationEnabled\":true}") ?? throw new InvalidOperationException("settings deserialize failed");
		Assert.True(retiredAcceleration.MovementSpeedEnabled);
		Assert.Equal(0.70f, retiredAcceleration.MovementSpeedIncrease);
	}

	[Fact]
	public void Movement_speed_same_instance_toggles_one_hundred_times_without_recreating_hook()
	{
		FsdSettings settings = new FsdSettings { MovementSpeedEnabled = false };
		DeepDungeonStateSnapshot state = State();
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false, liveSource: new FakeLiveSource(state));
		service.Update(in state);
		FakeMovementSpeedHook hook = new FakeMovementSpeedHook();
		MovementSpeedController controller = new MovementSpeedController(settings, service, () => hook);
		for (int i = 0; i < 100; i++)
		{
			settings.MovementSpeedEnabled = true;
			controller.Update(in state);
			Assert.NotNull(hook.Permission);
			settings.MovementSpeedEnabled = false;
			controller.Update(in state);
			Assert.Null(hook.Permission);
		}
		Assert.Equal(1, hook.InitializeCalls);
		settings.MovementSpeedEnabled = true;
		controller.Update(in state);
		Assert.NotNull(hook.Permission);
		controller.Dispose();
		Assert.Equal(1, hook.DisposeCalls);
		service.Dispose();
	}

	[Fact]
	public void Movement_speed_object_scope_only_confirms_the_exact_local_player_pointer()
	{
		Assert.True(MovementSpeedHook.IsConfirmedLocalPlayer(4321L, 4321L));
		Assert.False(MovementSpeedHook.IsConfirmedLocalPlayer(4321L, 1234L));
		Assert.False(MovementSpeedHook.IsConfirmedLocalPlayer(0L, 0L));
		Assert.False(MovementSpeedHook.IsConfirmedLocalPlayer(4321L, 0L));
	}

	[Fact]
	public void Movement_speed_identity_uses_local_character_representation_pointer()
	{
		Assert.True(MovementSpeedHook.IsConfirmedRepresentationPointer(0x21B80L, 0x20000L, 0x1B80));
		Assert.False(MovementSpeedHook.IsConfirmedRepresentationPointer(0x20000L, 0x20000L, 0x1B80));
		Assert.False(MovementSpeedHook.IsConfirmedRepresentationPointer(0L, 0x20000L, 0x1B80));
		Assert.False(MovementSpeedHook.IsConfirmedRepresentationPointer(0x21B80L, 0x20000L, 0));
	}

	[Fact]
	public void Movement_speed_detour_diagnostics_throttle_first_state_and_changes()
	{
		DateTime now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		Assert.True(MovementSpeedHook.ShouldEmitDetourDiagnostic(1, DateTime.MinValue, MovementDetourDiagnosticState.NonLocal, now));
		Assert.False(MovementSpeedHook.ShouldEmitDetourDiagnostic(4, now, MovementDetourDiagnosticState.Applied, now.AddSeconds(1)));
		Assert.True(MovementSpeedHook.ShouldEmitDetourDiagnostic(5, now, MovementDetourDiagnosticState.Applied, now.AddSeconds(5)));
	}

	[Fact]
	public void Movement_speed_detour_diagnostics_cap_same_and_alternating_600_calls()
	{
		DateTime now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		int sameStateOutputs = 0;
		DateTime sameLastAt = DateTime.MinValue;
		for (int i = 0; i < 600; i++)
		{
			if (MovementSpeedHook.ShouldEmitDetourDiagnostic(i + 1, sameLastAt, MovementDetourDiagnosticState.Applied, now))
			{
				sameStateOutputs++;
				sameLastAt = now;
			}
		}
		Assert.Equal(3, sameStateOutputs);

		int alternatingOutputs = 0;
		DateTime alternatingLastAt = DateTime.MinValue;
		for (int i = 0; i < 600; i++)
		{
			MovementDetourDiagnosticState state = (i % 2 == 0) ? MovementDetourDiagnosticState.Applied : MovementDetourDiagnosticState.NonLocal;
			if (MovementSpeedHook.ShouldEmitDetourDiagnostic(i + 1, alternatingLastAt, state, now))
			{
				alternatingOutputs++;
				alternatingLastAt = now;
			}
		}
		Assert.Equal(3, alternatingOutputs);
	}

	[Fact]
	public void Movement_speed_detour_diagnostics_have_global_rate_limit_over_time()
	{
		DateTime start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		int outputs = 0;
		DateTime lastAt = DateTime.MinValue;
		for (int i = 0; i < 600; i++)
		{
			DateTime now = start.AddMilliseconds(i * 10);
			MovementDetourDiagnosticState state = (i % 2 == 0) ? MovementDetourDiagnosticState.Applied : MovementDetourDiagnosticState.NonLocal;
			if (MovementSpeedHook.ShouldEmitDetourDiagnostic(i + 1, lastAt, state, now))
			{
				outputs++;
				lastAt = now;
			}
		}
		Assert.True(outputs <= 4);
	}

	[Fact]
	public void Movement_speed_diagnostics_disable_and_reset_when_permission_clears()
	{
		MovementSpeedHook hook = new MovementSpeedHook();
		hook.SetPermission(() => true);
		Assert.True(hook.DiagnosticsEnabled);
		hook.SetPermission(null);
		Assert.False(hook.DiagnosticsEnabled);
		hook.SetPermission(() => true);
		Assert.True(hook.DiagnosticsEnabled);
	}

	[Fact]
	public void Movement_speed_log_exception_never_escapes_safe_log()
	{
		MovementSpeedHook.SafeLog(() => throw new InvalidOperationException("simulated log failure"));
	}

	[Fact]
	public void Resetting_movement_speed_value_does_not_change_the_switch()
	{
		FsdSettings settings = new FsdSettings
		{
			MovementSpeedEnabled = true,
			MovementSpeedIncrease = 2.37f
		};
		settings.MovementSpeedIncrease = 0.70f;
		Assert.Equal(0.70f, settings.MovementSpeedIncrease);
		Assert.True(settings.MovementSpeedEnabled);
	}

	[Fact]
	public void Movement_speed_initialization_failure_disables_only_movement_speed_and_preserves_preferences()
	{
		FsdSettings settings = new FsdSettings
		{
			AutoSprint = true,
			AntiKnockback = true,
			MovementSpeedEnabled = true,
			MovementSpeedIncrease = 1.5f
		};
		DeepDungeonStateSnapshot state = State();
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false, liveSource: new FakeLiveSource(state));
		service.Update(in state);
		FakeMovementSpeedHook hook = new FakeMovementSpeedHook { InitializeSucceeds = false };
		MovementSpeedController controller = new MovementSpeedController(settings, service, () => hook);
		controller.Update(in state);
		Assert.True(controller.IsUnavailable);
		Assert.False(settings.MovementSpeedEnabled);
		Assert.Equal(1.5f, settings.MovementSpeedIncrease);
		Assert.True(settings.AutoSprint);
		Assert.True(settings.AntiKnockback);
		Assert.Equal(1, hook.DisposeCalls);
		controller.Dispose();
		service.Dispose();
	}

	[Fact]
	public void Movement_speed_replacement_supersedes_old_and_old_dispose_keeps_new_owner()
	{
		FsdSettings settings = new FsdSettings { MovementSpeedEnabled = true };
		DeepDungeonStateSnapshot state = State();
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false, liveSource: new FakeLiveSource(state));
		service.Update(in state);
		FakeMovementSpeedHook oldHook = new FakeMovementSpeedHook();
		FakeMovementSpeedHook newHook = new FakeMovementSpeedHook();
		MovementSpeedController oldController = new MovementSpeedController(settings, service, () => oldHook);
		MovementSpeedController newController = new MovementSpeedController(settings, service, () => newHook);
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
		Assert.Equal(1, service.ConsumerCount);
		newController.Dispose();
		service.Dispose();
	}

	[Fact]
	public void Movement_speed_dispose_is_idempotent_and_does_not_release_other_consumers()
	{
		FsdSettings settings = new FsdSettings { MovementSpeedEnabled = true };
		DeepDungeonStateSnapshot state = State();
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false, liveSource: new FakeLiveSource(state));
		service.Update(in state);
		FakeMovementSpeedHook hook = new FakeMovementSpeedHook();
		MovementSpeedController controller = new MovementSpeedController(settings, service, () => hook);
		controller.Update(in state);
		DeepDungeonScopeConsumer other = service.AcquireConsumer("other");
		controller.Dispose();
		controller.Dispose();
		Assert.Equal(1, hook.DisposeCalls);
		Assert.Equal(1, service.ConsumerCount);
		Assert.False(service.IsInvalidated);
		other.Dispose();
		service.Dispose();
	}

	[Fact]
	public void Movement_speed_eight_switches_are_independent_and_600_frames_do_not_repeat_logs()
	{
		foreach (bool autoSprint in new[] { false, true })
		{
			foreach (bool antiKnockback in new[] { false, true })
			{
				foreach (bool movementSpeed in new[] { false, true })
				{
					FsdSettings settings = new FsdSettings
					{
						AutoSprint = autoSprint,
						AntiKnockback = antiKnockback,
						MovementSpeedEnabled = movementSpeed
					};
					DeepDungeonStateSnapshot state = State();
					DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false, liveSource: new FakeLiveSource(state));
					service.Update(in state);
					FakeMovementSpeedHook hook = new FakeMovementSpeedHook();
					MovementSpeedController controller = new MovementSpeedController(settings, service, () => hook);
					controller.Update(in state);
					Assert.Equal(autoSprint, settings.AutoSprint);
					Assert.Equal(antiKnockback, settings.AntiKnockback);
					Assert.Equal(movementSpeed, settings.MovementSpeedEnabled);
					Assert.Equal(movementSpeed ? 1 : 0, hook.InitializeCalls);
					int logCount = controller.LogCount;
					for (int frame = 0; frame < 600; frame++)
					{
						controller.Update(in state);
					}
					Assert.Equal(logCount, controller.LogCount);
					controller.Dispose();
					service.Dispose();
				}
			}
		}
	}

    [Theory]
    [InlineData(1u,200,607u)]
    [InlineData(2u,100,785u)]
    [InlineData(3u,100,1108u)]
    [InlineData(4u,100,1290u)]
    public void Result_restores_speed_and_sprint_scope_but_not_height(uint area, byte floor, uint territory)
    {
        var state = State() with {DungeonId=area,Floor=floor,FloorKind=DeepDungeonFloorKind.Result};
        var settings=new FsdSettings {MovementSpeedEnabled=true,MovementSpeedIncrease=2.5f,AutoSprint=true};
        using var service = new DeepDungeonScopeService(bindEvents:false,liveSource:new FakeLiveSource(state,territory));
        service.Update(state);
        service.RefreshHeightPermission(state);
        var hook=new FakeMovementSpeedHook();
        using var speed=new MovementSpeedController(settings,service,()=>hook);
        using var sprint=new AutoSprintController(settings,null,service);
        var scope=(DeepDungeonScopeConsumer)typeof(AutoSprintController).GetField("_scopeConsumer",
            System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(sprint)!;
        speed.Update(state, suppressBonus:true);
        Assert.Null(hook.Permission);
        Assert.Equal(0f,hook.SpeedIncrease);
        speed.Update(state);
        bool canSprint=scope.TryEvaluate(state,out _,out var reason);
        Assert.True(speed.IsScopeAllowed && hook.Permission!() && canSprint,
            $"Area {area} floor {floor}: speed={speed.IsScopeAllowed}, sprint={canSprint}, reason={reason}");
        Assert.Equal(2.5f,hook.SpeedIncrease);
        Assert.Equal(0f,DeepDungeonFloorClassifier.AutomaticYOffset(state));
        Assert.True(scope.TryAuthorizeManual(out _,out _));
        Assert.False(service.HeightOffsetAllowed);
        service.Invalidate("territory-changed");
        Assert.False(hook.Permission!());
        Assert.False(scope.TryAuthorizeManual(out _,out _));
    }

    [Fact]
    public void Onra_suppresses_bonus_without_losing_current_setting()
    {
        var settings = new FsdSettings { MovementSpeedEnabled=true, MovementSpeedIncrease=1.4f };
        var state = State();
        using var service = new DeepDungeonScopeService(bindEvents:false,liveSource:new FakeLiveSource(state));
        service.Update(in state);
        var hook = new FakeMovementSpeedHook();
        using var controller = new MovementSpeedController(settings,service,()=>hook);
        controller.Update(in state);
        Assert.Equal(1.4f,hook.SpeedIncrease);
        controller.Update(in state,true);
        Assert.Equal(0f,hook.SpeedIncrease);
        Assert.Null(hook.Permission);
        Assert.Equal(1.4f,settings.MovementSpeedIncrease);
        settings.MovementSpeedIncrease=1.2f;
        controller.Update(in state,true);
        Assert.Equal(0f,hook.SpeedIncrease);
        controller.Update(in state,false);
        Assert.NotNull(hook.Permission);
        Assert.Equal(1.2f,hook.SpeedIncrease);
        Assert.Equal(1,hook.InitializeCalls);
    }

    private sealed class FakeLiveSource : IDeepDungeonLiveSnapshotSource
	{
		private DeepDungeonStateSnapshot _snapshot;

		private readonly uint _territoryId;

		internal FakeLiveSource(DeepDungeonStateSnapshot snapshot, uint territoryId = 1283u)
		{
			_snapshot = snapshot;
			_territoryId = territoryId;
		}

		public bool TryReadLive(out DeepDungeonStateSnapshot snapshot, out uint territoryId, out string reason)
		{
			snapshot = _snapshot;
			territoryId = _territoryId;
			return DeepDungeonScope.ValidateLiveSample(in snapshot,territoryId,out reason);
		}
	}

	private static DeepDungeonStateSnapshot State()
	{
		return new DeepDungeonStateSnapshot(
			IsValid: true,
			IsInDeepDungeonTerritory: true,
			IsInDuty: true,
			DungeonId: 4u,
			Floor: 21,
			FloorKind: DeepDungeonFloorKind.Mob,
			IsTransitioning: false,
			Revision: 1L);
	}

	private sealed class FakeMovementSpeedHook : IMovementSpeedHook
	{
		internal bool InitializeSucceeds { get; set; } = true;

		internal int InitializeCalls { get; private set; }

		internal int DisposeCalls { get; private set; }

		internal Func<bool>? Permission { get; private set; }

		internal float SpeedIncrease { get; private set; }

		internal MovementObjectToken? ObjectToken { get; private set; }

		public bool IsAvailable { get; private set; }

		public bool TryInitialize(out string failure)
		{
			InitializeCalls++;
			failure = InitializeSucceeds ? string.Empty : "fake-movement-init-failure";
			IsAvailable = InitializeSucceeds;
			return InitializeSucceeds;
		}

		public void SetPermission(Func<bool>? permission)
		{
			Permission = permission;
		}

		public void SetSpeedIncrease(float increase)
		{
			SpeedIncrease = increase;
		}

		public void SetObjectToken(MovementObjectToken? token)
		{
			ObjectToken = token;
		}

		public void Dispose()
		{
			DisposeCalls++;
			IsAvailable = false;
		}
	}
}
