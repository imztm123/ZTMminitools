using System;
using System.Collections.Generic;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using Xunit;

namespace FsdInteractionChecks;

public sealed class OffsetSyncFinalTests
{
	[Fact]
	public void ComputeAppliedOffset_clamps_and_respects_hook_and_zero_lease()
	{
		TemporaryOffsetLeaseSet leases = new TemporaryOffsetLeaseSet();
		Assert.Equal(0f, TemporaryOffsetLeaseSet.ComputeAppliedOffset(-7f, leases, hookActive: false));
		Assert.Equal(-7f, TemporaryOffsetLeaseSet.ComputeAppliedOffset(-7f, leases, hookActive: true));
		leases.Acquire("combat:raise", -3.5f, DateTime.UtcNow);
		Assert.Equal(0f, TemporaryOffsetLeaseSet.ComputeAppliedOffset(0f, leases, hookActive: true));
		Assert.Equal(-3.5f, TemporaryOffsetLeaseSet.ComputeAppliedOffset(-7f, leases, hookActive: true));
		leases.Acquire("zero", 0f, DateTime.UtcNow);
		Assert.Equal(0f, leases.EffectiveOffset(5f));
		leases.Clear();
		leases.Acquire("deep", -3.5f, DateTime.UtcNow);
		Assert.Equal(-2f, leases.EffectiveOffset(-2f));
		Assert.Equal(0f, leases.EffectiveOffset(0f));
		leases.Acquire("bad", float.NaN, DateTime.UtcNow);
		Assert.Equal(0f, leases.EffectiveOffset(-7f));
		leases.Clear();
		leases.Acquire("over", -99f, DateTime.UtcNow);
		Assert.Equal(-15f, leases.EffectiveOffset(-15f));
		Assert.Equal(0f, leases.EffectiveOffset(float.PositiveInfinity));
	}

	[Fact]
	public void Offset_pulse_machine_retains_casting_then_starts_and_runs_two_frames()
	{
		OffsetSyncPulseMachine machine = new OffsetSyncPulseMachine();
		DateTime t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		Vector3 p = Vector3.Zero;
		machine.Request(-7f, -3.2f, t0);
		Assert.Equal(OffsetSyncPulseTickAction.None, machine.Tick(p, false, false, false, false, false, t0));
		Assert.Equal(OffsetSyncPulseTickAction.None, machine.Tick(p, true, false, false, false, false, t0.AddMilliseconds(20)));
		Assert.True(machine.HasPending);
		Assert.Equal(OffsetSyncPulseTickAction.Start, machine.Tick(p, false, false, false, false, false, t0.AddMilliseconds(30)));
		Assert.True(machine.IsActive);
		Assert.Equal(OffsetSyncPulseTickAction.Continue, machine.Tick(p, false, false, false, false, false, t0.AddMilliseconds(40)));
		Assert.Equal(OffsetSyncPulseTickAction.Stop, machine.Tick(p, false, false, false, false, false, t0.AddMilliseconds(50)));
		Assert.False(machine.IsActive);
	}

	[Fact]
	public void Offset_pulse_machine_rejects_moving_first_frame_and_expires_waiting_requests()
	{
		OffsetSyncPulseMachine machine = new OffsetSyncPulseMachine();
		DateTime t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		machine.Request(-7f, -3.2f, t0);
		Assert.Equal(OffsetSyncPulseTickAction.None, machine.Tick(Vector3.Zero, false, false, false, false, false, t0));
		Assert.Equal(OffsetSyncPulseTickAction.None, machine.Tick(new Vector3(1f, 0f, 0f), false, false, false, false, false, t0.AddMilliseconds(20)));
		Assert.False(machine.HasPending);
		machine.Request(-7f, -3.2f, t0.AddSeconds(10));
		machine.Tick(Vector3.Zero, false, false, false, false, false, t0.AddSeconds(10));
		Assert.Equal(OffsetSyncPulseTickAction.None, machine.Tick(Vector3.Zero, true, false, false, false, false, t0.AddSeconds(11)));
		Assert.Equal(OffsetSyncPulseTickAction.None, machine.Tick(Vector3.Zero, false, false, false, false, false, t0.AddSeconds(12.1)));
		Assert.False(machine.HasPending);
		machine.Stop();
		Assert.False(machine.IsActive);
		Assert.False(machine.HasPending);
	}

	[Fact]
	public void Offset_pulse_machine_cooldown_and_interrupts()
	{
		OffsetSyncPulseMachine machine = new OffsetSyncPulseMachine();
		DateTime t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		Vector3 p = Vector3.Zero;
		machine.Request(-7f, -3.2f, t0);
		machine.Tick(p, false, false, false, false, false, t0);
		Assert.Equal(OffsetSyncPulseTickAction.Start, machine.Tick(p, false, false, false, false, false, t0.AddMilliseconds(10)));
		machine.Request(-3.2f, -2.8f, t0.AddMilliseconds(20));
		machine.Stop();
		Assert.Equal(OffsetSyncPulseTickAction.None, machine.Tick(p, false, false, false, false, false, t0.AddMilliseconds(200)));
		Assert.False(machine.HasPending);
		machine.Request(-7f, -3.2f, t0.AddMilliseconds(360));
		Assert.Equal(OffsetSyncPulseTickAction.Start, machine.Tick(p, false, false, false, false, false, t0.AddMilliseconds(360)));
		Assert.Equal(OffsetSyncPulseTickAction.Continue, machine.Tick(p, false, false, false, false, false, t0.AddMilliseconds(370)));
		Assert.Equal(OffsetSyncPulseTickAction.Stop, machine.Tick(p, false, true, false, false, false, t0.AddMilliseconds(380)));
	}

	[Fact]
	public void Bridge_refcounts_rolls_back_errors_and_updates_atomically()
	{
		int acquireCalls = 0;
		int releaseCalls = 0;
		bool throwOnAcquire = false;
		FixedPartyOffsetBridge.Register((lease, target) =>
		{
			if (throwOnAcquire) throw new InvalidOperationException("test");
			acquireCalls++;
		}, lease => releaseCalls++);
		try
		{
			FixedPartyOffsetBridge.AcquireOnce("test:lease", -3.2f);
			FixedPartyOffsetBridge.AcquireOnce("test:lease", -3.2f);
			Assert.Equal(1, acquireCalls);
			FixedPartyOffsetBridge.Acquire("test:lease", -3.2f);
			Assert.Equal(2, acquireCalls);
			FixedPartyOffsetBridge.Release("test:lease");
			Assert.Equal(0, releaseCalls);
			FixedPartyOffsetBridge.Release("test:lease");
			Assert.Equal(1, releaseCalls);
			Assert.False(FixedPartyOffsetBridge.IsActive("test:lease"));
			throwOnAcquire = true;
			Assert.Throws<InvalidOperationException>(() => FixedPartyOffsetBridge.AcquireOnce("test:bad", -3f));
			Assert.False(FixedPartyOffsetBridge.IsActive("test:bad"));
			throwOnAcquire = false;
			acquireCalls = releaseCalls = 0;
			FixedPartyOffsetBridge.AcquireOnce("test:update", -4f);
			FixedPartyOffsetBridge.AcquireOrUpdate("test:update", -3.6f);
			Assert.Equal(2, acquireCalls);
			Assert.Equal(0, releaseCalls);
			FixedPartyOffsetBridge.ForceRelease("test:update");
			Assert.Equal(1, releaseCalls);
		}
		finally
		{
			FixedPartyOffsetBridge.Unregister((lease, target) => { }, lease => { });
		}
	}
}
