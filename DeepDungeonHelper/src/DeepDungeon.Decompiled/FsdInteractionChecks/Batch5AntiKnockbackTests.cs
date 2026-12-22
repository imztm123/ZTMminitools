using System;
using System.Text.Json;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Actions;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

[Collection("Batch5StatefulControllers")]
public sealed class Batch5AntiKnockbackTests
{
	[Fact]
	public void Anti_knockback_config_defaults_off_and_round_trips_without_auto_sprint()
	{
		FsdSettings defaults = new FsdSettings();
		Assert.False(defaults.AntiKnockback);
		Assert.False(defaults.AutoSprint);

		FsdSettings configured = new FsdSettings { AutoSprint = true, AntiKnockback = true };
		string json = JsonSerializer.Serialize(configured);
		FsdSettings loaded = JsonSerializer.Deserialize<FsdSettings>(json) ?? throw new InvalidOperationException("settings deserialize failed");
		Assert.True(loaded.AutoSprint);
		Assert.True(loaded.AntiKnockback);

		FsdSettings legacy = JsonSerializer.Deserialize<FsdSettings>("{\"AutoSprint\":true}") ?? throw new InvalidOperationException("settings deserialize failed");
		Assert.True(legacy.AutoSprint);
		Assert.False(legacy.AntiKnockback);
	}

	[Fact]
	public void Anti_knockback_and_auto_sprint_are_four_independent_switch_combinations()
	{
		foreach (bool autoSprint in new[] { false, true })
		{
			foreach (bool antiKnockback in new[] { false, true })
			{
				FsdSettings settings = new FsdSettings { AutoSprint = autoSprint, AntiKnockback = antiKnockback };
				DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false);
				DeepDungeonStateSnapshot state = State();
				service.Update(in state);
				FakeAntiKnockbackHook hook = new FakeAntiKnockbackHook();
				AntiKnockbackController controller = new AntiKnockbackController(settings, service, () => hook);
				controller.Update(in state);
				Assert.Equal(antiKnockback ? 1 : 0, hook.InitializeCalls);
				Assert.Equal(autoSprint, settings.AutoSprint);
				Assert.Equal(antiKnockback, settings.AntiKnockback);
				controller.Dispose();
				service.Dispose();
			}
		}
	}

	[Fact]
	public void Anti_knockback_initializes_once_and_disposes_idempotently_without_releasing_scope_service()
	{
		FsdSettings settings = new FsdSettings { AntiKnockback = true };
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false);
		DeepDungeonStateSnapshot state = State();
		service.Update(in state);
		FakeAntiKnockbackHook hook = new FakeAntiKnockbackHook();
		AntiKnockbackController controller = new AntiKnockbackController(settings, service, () => hook);
		controller.Update(in state);
		controller.Update(in state);
		Assert.Equal(1, hook.InitializeCalls);
		Assert.Equal(1, service.ConsumerCount);
		controller.Dispose();
		controller.Dispose();
		Assert.Equal(1, hook.DisposeCalls);
		Assert.Equal(0, service.ConsumerCount);
		Assert.False(service.IsInvalidated);
		DeepDungeonScopeConsumer another = service.AcquireConsumer("another");
		Assert.Equal(1, service.ConsumerCount);
		another.Dispose();
		service.Dispose();
	}

	[Fact]
	public void Anti_knockback_same_state_for_six_hundred_frames_does_not_repeat_logs()
	{
		FsdSettings settings = new FsdSettings { AntiKnockback = false };
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false);
		DeepDungeonStateSnapshot state = State();
		service.Update(in state);
		FakeAntiKnockbackHook hook = new FakeAntiKnockbackHook();
		AntiKnockbackController controller = new AntiKnockbackController(settings, service, () => hook);
		for (int frame = 0; frame < 600; frame++)
		{
			controller.Update(in state);
		}
		Assert.Equal(1, controller.LogCount);
		Assert.Equal(0, hook.InitializeCalls);
		controller.Dispose();
		service.Dispose();
	}

	[Fact]
	public void Anti_knockback_same_instance_re_enables_one_hundred_times_without_recreating_hook()
	{
		FsdSettings settings = new FsdSettings { AntiKnockback = false };
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false);
		DeepDungeonStateSnapshot state = State();
		service.Update(in state);
		FakeAntiKnockbackHook hook = new FakeAntiKnockbackHook();
		AntiKnockbackController controller = new AntiKnockbackController(settings, service, () => hook);
		for (int i = 0; i < 100; i++)
		{
			settings.AntiKnockback = true;
			controller.Update(in state);
			Assert.NotNull(hook.Permission);
			settings.AntiKnockback = false;
			controller.Update(in state);
			Assert.Null(hook.Permission);
		}
		Assert.Equal(1, hook.InitializeCalls);
		Assert.True(hook.SetPermissionCalls >= 200);
		controller.Dispose();
		Assert.Equal(1, hook.DisposeCalls);
		service.Dispose();
	}

	[Fact]
	public void Anti_knockback_callback_executes_native_at_most_once_with_fault_injection()
	{
		int originalCalls = 0;
		int immuneCalls = 0;
		Func<long> original = () =>
		{
			originalCalls++;
			return 7L;
		};
		Func<long> immune = () =>
		{
			immuneCalls++;
			return 8L;
		};
		Assert.Equal(8L, AntiKnockbackHook.ExecuteWithSingleFallback(localPlayerMatches: true, () => true, original, immune, _ => throw new InvalidOperationException("log failure")));
		Assert.Equal(0, originalCalls);
		Assert.Equal(1, immuneCalls);

		originalCalls = 0;
		immuneCalls = 0;
		Assert.Equal(7L, AntiKnockbackHook.ExecuteWithSingleFallback(localPlayerMatches: true, () => throw new InvalidOperationException("permission failure"), original, immune, _ => throw new InvalidOperationException("log failure")));
		Assert.Equal(1, originalCalls);
		Assert.Equal(0, immuneCalls);

		originalCalls = 0;
		immuneCalls = 0;
		Assert.Equal(0L, AntiKnockbackHook.ExecuteWithSingleFallback(localPlayerMatches: true, () => true, original, () =>
		{
			immuneCalls++;
			throw new InvalidOperationException("execute failure");
		}, _ => throw new InvalidOperationException("log failure")));
		Assert.Equal(0, originalCalls);
		Assert.Equal(1, immuneCalls);

		originalCalls = 0;
		immuneCalls = 0;
		Assert.Equal(7L, AntiKnockbackHook.ExecuteWithSingleFallback(localPlayerMatches: false, () => true, original, immune, _ => { }));
		Assert.Equal(1, originalCalls);
		Assert.Equal(0, immuneCalls);
	}

	[Fact]
	public void Anti_knockback_object_scope_only_confirms_the_exact_local_player_pointer()
	{
		Assert.True(AntiKnockbackHook.IsConfirmedLocalPlayer(1234L, 1234L));
		Assert.False(AntiKnockbackHook.IsConfirmedLocalPlayer(1234L, 5678L));
		Assert.False(AntiKnockbackHook.IsConfirmedLocalPlayer(0L, 0L));
		Assert.False(AntiKnockbackHook.IsConfirmedLocalPlayer(1234L, 0L));
	}

	[Fact]
	public void Anti_knockback_initialization_failure_only_disables_this_feature()
	{
		FsdSettings settings = new FsdSettings { AutoSprint = true, AntiKnockback = true };
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false);
		DeepDungeonStateSnapshot state = State();
		service.Update(in state);
		FakeAntiKnockbackHook hook = new FakeAntiKnockbackHook { InitializeSucceeds = false };
		AntiKnockbackController controller = new AntiKnockbackController(settings, service, () => hook);
		controller.Update(in state);
		Assert.True(controller.IsUnavailable);
		Assert.False(settings.AntiKnockback);
		Assert.True(settings.AutoSprint);
		Assert.Equal(1, hook.DisposeCalls);
		controller.Dispose();
		service.Dispose();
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

	private sealed class FakeAntiKnockbackHook : IAntiKnockbackHook
	{
		internal bool InitializeSucceeds { get; set; } = true;

		internal int InitializeCalls { get; private set; }

		internal int DisposeCalls { get; private set; }

		internal int SetPermissionCalls { get; private set; }

		internal Func<bool>? Permission { get; private set; }

		public bool IsAvailable { get; private set; }

		public bool TryInitialize(out string failure)
		{
			InitializeCalls++;
			failure = InitializeSucceeds ? string.Empty : "fake-init-failure";
			IsAvailable = InitializeSucceeds;
			return InitializeSucceeds;
		}

		public void SetPermission(Func<bool>? permission)
		{
			SetPermissionCalls++;
			Permission = permission;
		}

		public void Dispose()
		{
			DisposeCalls++;
			IsAvailable = false;
		}
	}
}
