using System;
using System.Reflection;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Actions;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

[Collection("Batch5StatefulControllers")]
public sealed class Batch5MovementSafetyTests
{
	private static readonly uint[] GuardStatuses =
	{
		14u, 67u, 181u, 240u, 436u, 484u, 502u, 623u, 674u, 709u, 1073u, 1107u, 1114u, 1141u,
		1147u, 1259u, 1344u, 1394u, 1595u, 1790u, 1796u, 1935u, 2099u, 2158u, 2391u, 2551u, 2662u, 2731u,
		3167u, 3284u, 3472u, 3473u, 4341u, 3548u, 3943u, 3948u, 4334u
	};

	[Fact]
	public void Movement_object_identity_tracker_changes_session_on_absence_reuse_and_address_change()
	{
		MovementObjectIdentityTracker tracker = new MovementObjectIdentityTracker();
		MovementObjectToken? first = tracker.Observe(0x5000L, 0x50UL, present: true);
		Assert.True(first.HasValue);
		Assert.Null(tracker.Observe(0L, 0UL, present: false));
		MovementObjectToken? reused = tracker.Observe(0x5000L, 0x50UL, present: true, scopeSession: 1L);
		Assert.True(reused.HasValue);
		Assert.NotEqual(first.Value.Session, reused.Value.Session);

		MovementObjectToken? sameIdentityNextSession = tracker.Observe(0x5000L, 0x50UL, present: true, scopeSession: 2L);
		Assert.True(sameIdentityNextSession.HasValue);
		Assert.NotEqual(reused.Value.Session, sameIdentityNextSession.Value.Session);

		MovementObjectToken? changed = tracker.Observe(0x6000L, 0x60UL, present: true);
		Assert.True(changed.HasValue);
		Assert.NotEqual(reused.Value.Session, changed.Value.Session);
	}

	[Fact]
	public void Movement_guard_statuses_cover_all_37_and_do_not_use_auto_sprint_list_as_authority()
	{
		Assert.Equal(37, GuardStatuses.Length);
		foreach (uint status in GuardStatuses)
		{
			Assert.True(MovementSpeedHook.IsMovementGuardStatus(status));
		}
		Assert.False(MovementSpeedHook.IsMovementGuardStatus(0u));
		Assert.False(MovementSpeedHook.IsMovementGuardStatus(50u));
	}

	[Fact]
	public void Real_scope_service_with_fake_live_source_allows_deep_dungeon_and_pauses_outside_and_transition()
	{
		DeepDungeonStateSnapshot valid = State(4u, 21, DeepDungeonFloorKind.Mob);
		FakeLiveSource live = new FakeLiveSource(valid, 1283u);
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false, liveSource: live);
		service.Update(in valid);
		FsdSettings settings = new FsdSettings { MovementSpeedEnabled = true };
		FakeMovementHook hook = new FakeMovementHook();
		MovementSpeedController controller = new MovementSpeedController(settings, service, () => hook);
		controller.Update(in valid);
		Assert.True(controller.IsScopeAllowed);
		Assert.NotNull(hook.Permission);
		Func<bool>? grantedPermission = hook.Permission;
		Assert.NotNull(grantedPermission);
		Assert.True(grantedPermission());

		DeepDungeonStateSnapshot outside = valid with { IsInDeepDungeonTerritory = false, IsInDuty = false, IsValid = false };
		live.Snapshot = outside;
		Assert.False(grantedPermission());
		controller.Update(in valid);
		Assert.False(controller.IsScopeAllowed);
		Assert.Null(hook.Permission);
		controller.Update(in valid);
		Assert.False(controller.IsScopeAllowed);
		Assert.Null(hook.Permission);

		live.Snapshot = valid;
		service.Invalidate("territory-changed");
		service.NoteSessionEvent();
		DeepDungeonStateSnapshot floor = State(4u, 22, DeepDungeonFloorKind.Mob);
		live.Snapshot = floor;
		service.Update(in floor);
		controller.Update(in floor);
		Assert.True(controller.IsScopeAllowed);
		controller.Dispose();
		service.Dispose();
	}

	[Fact]
	public void All_eight_switches_share_one_service_without_cross_consumer_release()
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
						FsdSettings settings = new FsdSettings
						{
							AutoSprint = autoSprint,
							AntiKnockback = antiKnockback,
							MovementSpeedEnabled = movementSpeed
						};
						DeepDungeonStateSnapshot state = State(4u, 21, DeepDungeonFloorKind.Mob);
						DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false, liveSource: new FakeLiveSource(state, 1283u));
						service.Update(in state);
						AutoSprintController auto = new AutoSprintController(settings, null, service);
						AntiKnockbackController anti = new AntiKnockbackController(settings, service, () => new FakeAntiKnockbackHook());
						MovementSpeedController movement = new MovementSpeedController(settings, service, () => new FakeMovementHook());
						auto.Update(in state, priorityOperationActive: false);
						anti.Update(in state);
						movement.Update(in state);
						Assert.Equal(3, service.ConsumerCount);
						Assert.Equal(movementSpeed, movement.IsScopeAllowed);
						movement.Dispose();
						Assert.Equal(2, service.ConsumerCount);
						anti.Dispose();
						Assert.Equal(1, service.ConsumerCount);
						auto.Dispose();
						Assert.Equal(0, service.ConsumerCount);
						service.Dispose();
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
	public void Shared_service_keeps_three_controllers_isolated()
	{
		DeepDungeonStateSnapshot state = State(4u, 21, DeepDungeonFloorKind.Mob);
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false, liveSource: new FakeLiveSource(state, 1283u));
		service.Update(in state);
		FsdSettings settings = new FsdSettings();
		AutoSprintController auto = new AutoSprintController(settings, null, service);
		AntiKnockbackController anti = new AntiKnockbackController(settings, service, () => new FakeAntiKnockbackHook());
		MovementSpeedController movement = new MovementSpeedController(settings, service, () => new FakeMovementHook());
		Assert.Equal(3, service.ConsumerCount);
		movement.Dispose();
		Assert.Equal(2, service.ConsumerCount);
		anti.Dispose();
		Assert.Equal(1, service.ConsumerCount);
		auto.Dispose();
		Assert.Equal(0, service.ConsumerCount);
		service.Dispose();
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

	private sealed class FakeMovementHook : IMovementSpeedHook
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
		public bool IsAvailable => true;

		public bool TryInitialize(out string failure)
		{
			failure = string.Empty;
			return true;
		}

		public void SetPermission(Func<bool>? permission)
		{
		}

		public void Dispose()
		{
		}
	}
}
