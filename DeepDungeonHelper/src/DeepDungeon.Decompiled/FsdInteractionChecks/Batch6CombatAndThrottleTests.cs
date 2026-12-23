// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-22.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using Xunit;

namespace FsdInteractionChecks;

public sealed class Batch6CombatAndThrottleTests
{
	[Fact]
	public void Combat_no_progress_tracker_requires_three_out_of_combat_rejections_without_hp_drop()
	{
		CombatAttackNoProgressTracker tracker = new CombatAttackNoProgressTracker();
		tracker.Reset(101uL);

		Assert.False(tracker.RecordRejection(101uL, inCombat: false, targetHpDropped: false, targetChanged: false));
		Assert.False(tracker.RecordRejection(101uL, inCombat: false, targetHpDropped: false, targetChanged: false));
		Assert.True(tracker.RecordRejection(101uL, inCombat: false, targetHpDropped: false, targetChanged: false));
		Assert.Equal(3, tracker.Rejections);
	}

	[Fact]
	public void Combat_no_progress_tracker_does_not_fail_on_combat_hp_drop_or_target_switch()
	{
		CombatAttackNoProgressTracker tracker = new CombatAttackNoProgressTracker();
		tracker.Reset(101uL);
		Assert.False(tracker.RecordRejection(101uL, inCombat: false, targetHpDropped: false, targetChanged: false));
		Assert.False(tracker.RecordRejection(101uL, inCombat: false, targetHpDropped: false, targetChanged: false));

		Assert.False(tracker.RecordRejection(101uL, inCombat: true, targetHpDropped: false, targetChanged: false));
		Assert.Equal(0, tracker.Rejections);

		Assert.False(tracker.RecordRejection(101uL, inCombat: false, targetHpDropped: false, targetChanged: false));
		Assert.False(tracker.RecordRejection(101uL, inCombat: false, targetHpDropped: true, targetChanged: false));
		Assert.Equal(0, tracker.Rejections);

		Assert.False(tracker.RecordRejection(101uL, inCombat: false, targetHpDropped: false, targetChanged: false));
		Assert.False(tracker.RecordRejection(101uL, inCombat: false, targetHpDropped: false, targetChanged: true));
		Assert.Equal(0, tracker.Rejections);
	}

	[Fact]
	public void Coord_tick_throttle_writes_on_state_change_displacement_and_heartbeat_only()
	{
		CoordTickThrottle throttle = new CoordTickThrottle();
		DateTime start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		Vector3 position = new Vector3(0f, 0f, 0f);
		string key = CoordTickThrottle.BuildStateKey(21, 1, "DiscoverHoard", "SiteWorkOp", null, false, false, "Candidate cand:1:2:3 dwell=0.1 nav=0/6", "Candidate:cand:1:2:3 @1,2 d=1.0");

		Assert.True(throttle.ShouldWrite(start, key, position));

		string timerOnlyChanged = CoordTickThrottle.BuildStateKey(21, 1, "DiscoverHoard", "SiteWorkOp", null, false, false, "Candidate cand:1:2:3 dwell=0.5 nav=0/6", "Candidate:cand:1:2:3 @1,2 d=2.5");
		Assert.Equal(key, timerOnlyChanged);
		Assert.False(throttle.ShouldWrite(start.AddSeconds(0.5), timerOnlyChanged, position));

		string stateChanged = CoordTickThrottle.BuildStateKey(21, 1, "DiscoverHoard", "SiteWorkOp", "region-search", false, false, "Candidate cand:1:2:3 dwell=0.6 nav=0/6", "Candidate:cand:1:2:3 @1,2 d=2.6");
		Assert.True(throttle.ShouldWrite(start.AddSeconds(0.6), stateChanged, position));

		string sameState = CoordTickThrottle.BuildStateKey(21, 1, "DiscoverHoard", "SiteWorkOp", "region-search", false, false, "Candidate cand:1:2:3 dwell=0.9 nav=0/6", "Candidate:cand:1:2:3 @1,2 d=3.1");
		Assert.False(throttle.ShouldWrite(start.AddSeconds(1.0), sameState, new Vector3(0.1f, 0f, 0f)));
		Assert.True(throttle.ShouldWrite(start.AddSeconds(1.1), sameState, new Vector3(0.5f, 0f, 0f)));

		Assert.False(throttle.ShouldWrite(start.AddSeconds(2.0), sameState, new Vector3(0.5f, 0f, 0f)));
		Assert.True(throttle.ShouldWrite(start.AddSeconds(2.6), sameState, new Vector3(0.5f, 0f, 0f)));
	}

	[Fact]
	public void Coord_tick_throttle_resets_on_pipeline_restart()
	{
		CoordTickThrottle throttle = new CoordTickThrottle();
		DateTime start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		Vector3 position = new Vector3(1f, 0f, 1f);
		string key = CoordTickThrottle.BuildStateKey(21, 1, "DiscoverHoard", "SiteWorkOp", null, false, false, "same", "same");

		Assert.True(throttle.ShouldWrite(start, key, position));
		Assert.False(throttle.ShouldWrite(start.AddSeconds(0.1), key, position));
		throttle.Reset();
		Assert.True(throttle.ShouldWrite(start.AddSeconds(0.2), key, position));
	}
}
