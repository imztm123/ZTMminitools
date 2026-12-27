#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-24.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Map;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class EurekaOrthosBatch2Tests
{
	private static FarmingPlan UPlan()
	{
		Assert.True(FarmingPlan.TryCreate(FarmingMode.DeepProgression, SaveUse.Create, 1, 1, infinite: false, hoard: false, gold: true, silver: true, bronze: false, out FarmingPlan? plan, out string error, dungeonId: 3u), error);
		return Assert.IsType<FarmingPlan>(plan);
	}

	private static bool IsFree(FloorMap map, int x, int z)
	{
		return (map.Bits[z * map.RowBytes + (x >> 3)] & (128 >> (x & 7))) == 0;
	}

	private static int FreeComponents(FloorMap map)
	{
		int w = map.Width, h = map.Height;
		bool[] seen = new bool[w * h];
		int[] queue = new int[w * h];
		int components = 0;
		for (int start = 0; start < w * h; start++)
		{
			int sx = start % w, sz = start / w;
			if (seen[start] || !IsFree(map, sx, sz)) continue;
			components++;
			int head = 0, tail = 0;
			queue[tail++] = start;
			seen[start] = true;
			while (head < tail)
			{
				int cur = queue[head++];
				int x = cur % w, z = cur / w;
				if (x + 1 < w) { int ni = cur + 1; if (!seen[ni] && IsFree(map, x + 1, z)) { seen[ni] = true; queue[tail++] = ni; } }
				if (x > 0) { int ni = cur - 1; if (!seen[ni] && IsFree(map, x - 1, z)) { seen[ni] = true; queue[tail++] = ni; } }
				if (z + 1 < h) { int ni = cur + w; if (!seen[ni] && IsFree(map, x, z + 1)) { seen[ni] = true; queue[tail++] = ni; } }
				if (z > 0) { int ni = cur - w; if (!seen[ni] && IsFree(map, x, z - 1)) { seen[ni] = true; queue[tail++] = ni; } }
			}
		}
		return components;
	}

	[Fact]
	public void All_U_floor_maps_including_result_deserialize_and_build_navbitmap()
	{
		(uint Territory, int Set)[] sets =
		{
			(1099u, 1), (1100u, 2), (1101u, 3), (1102u, 4), (1103u, 5),
			(1104u, 6), (1105u, 7), (1106u, 8), (1107u, 9), (1108u, 10)
		};
		int normalMaps = 0;
		FloorMap.Reset();
		try
		{
			foreach ((uint territory, int set) in sets)
			{
				for (int layout = 0; layout <= 1; layout++)
				{
					FloorMap.Reset();
					FloorMapKey key = new FloorMapKey(3u, set, territory, layout);
					FloorMap? map = FloorMap.Get(key);
					Assert.NotNull(map);
					Assert.False(FloorMap.Failed, FloorMap.Error);
					FloorMap m = map!;
					Assert.True(m.Width > 0 && m.Height > 0);
					Assert.Equal(((m.Width + 31) / 32) * 4, m.RowBytes);
					Assert.Equal(m.RowBytes * m.Height, m.Bits.Length);
					Assert.Equal(21, m.Centers.Count(c => c.HasValue));
					int expectedDoors = (set >= 9) ? 56 : 28;
					Assert.Equal(expectedDoors, m.Doors.Length);
					Assert.All(m.Doors, door =>
					{
						Assert.InRange(door.Cell, 0, 24);
						Assert.Contains(door.Connection, new[] { 1, 2, 4, 8 });
						Assert.True(m.Centers[door.Cell].HasValue);
						int target = door.Cell + (door.Connection == 1 ? -5 : door.Connection == 2 ? 5 : door.Connection == 4 ? -1 : 1);
						Assert.InRange(target, 0, 24);
						Assert.True(m.Centers[target].HasValue);
						Assert.True(float.IsFinite(door.Box.M41) && float.IsFinite(door.Box.M43));
					});
					int centerFree = 0;
					foreach (Vector3? center in m.Centers)
					{
						if (!center.HasValue) continue;
						int gx = (int)MathF.Floor((center.Value.X - m.Origin.X) / m.PixelSize);
						int gz = (int)MathF.Floor((center.Value.Z - m.Origin.Z) / m.PixelSize);
						Assert.InRange(gx, 0, m.Width - 1);
						Assert.InRange(gz, 0, m.Height - 1);
						if (IsFree(m, gx, gz)) centerFree++;
					}
					Assert.Equal(21, centerFree);
					Assert.True(m.Centers.Count(c => c.HasValue) == 21);
					ushort[] openFlags = new ushort[25];
					Array.Fill(openFlags, (ushort)15);
					NavBitmap open = new NavBitmap(m, key, openFlags);
					Assert.Equal(21, open.RoomAnchors.Count);
					Assert.Equal(0, open.ClosedBoxes);
					NavBitmap closed = new NavBitmap(m, key, new ushort[25]);
					Assert.Equal(expectedDoors, closed.ClosedBoxes);
					Assert.Empty(closed.RoomAnchors);
					normalMaps++;
				}
			}
			Assert.Equal(20, normalMaps);
			FloorMap.Reset();
			FloorMapKey resultKey = new FloorMapKey(3u, 10, 1108u, 4);
			FloorMap? resultMap = FloorMap.Get(resultKey);
			Assert.NotNull(resultMap);
			Assert.False(FloorMap.Failed, FloorMap.Error);
			FloorMap result = resultMap!;
			Assert.Equal(0, result.Centers.Count(c => c.HasValue));
			Assert.Empty(result.Doors);
			Assert.Equal(1, FreeComponents(result));
			NavBitmap resultOpen = new NavBitmap(result, resultKey, new ushort[25]);
			Assert.Equal(0, resultOpen.ClosedBoxes);
			Assert.Empty(resultOpen.RoomAnchors);
		}
		finally
		{
			FloorMap.Reset();
		}
	}

	[Fact]
	public void U_plan_is_unlocked_to_100_with_standard_delete_and_recovery_policy()
	{
		Assert.Equal(100, EurekaOrthosPolicy.LastFloor);
		Assert.True(EurekaOrthosPolicy.AllowsSaveDeletion(3u));
		Assert.True(EurekaOrthosPolicy.AllowsProgressionPause(3u));
		FarmingPlan plan = UPlan();
		Assert.Equal(100, plan.MaxFloor);
		Assert.Equal(91, plan.TerminalEntryFloor);
		Assert.Null(plan.StopAfterFloor);
		Assert.False(plan.HoldOnFailure);
		Assert.False(plan.StopsForTerminalReview);
		Assert.True((plan with { StopAfterFloor = 100 }).StopsForTerminalReview);
		for (int entry = 1; entry <= 81; entry += 10)
		{
			FarmingSessionDecision progress = FarmingSessionPolicy.Decide(plan, new FarmingAttemptResult(entry, true, false, false, false));
			Assert.False(progress.CountCycle);
			Assert.Equal(entry + 10, progress.NextFloor);
			Assert.False(progress.DeleteOwnedSave);
		}
		FarmingSessionDecision terminal = FarmingSessionPolicy.Decide(plan, new FarmingAttemptResult(91, true, false, false, false));
		Assert.True(terminal.CountCycle);
		Assert.True(terminal.DeleteOwnedSave);
		FarmingSessionDecision failure = FarmingSessionPolicy.Decide(plan, new FarmingAttemptResult(21, false, true, false, false));
		Assert.True(failure.DeleteOwnedSave);
		Assert.True(failure.RecoverFailure);
		FarmingSessionDecision hold = FarmingSessionPolicy.Decide(plan with { HoldOnFailure = true }, new FarmingAttemptResult(21, false, true, false, false));
		Assert.False(hold.DeleteOwnedSave);
		Assert.False(hold.RecoverFailure);
		Assert.True(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(3u, 2u));
		Assert.False(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(3u, 6u));
		Assert.True(EurekaOrthosPolicy.SuppressesLegacyHoardEvent(3u, "hoard-acquired"));
	}

	private static object ReadCheckpoint(uint dungeonId, int planStartFloor, int slotStartFloor, int targetCycles = 1, bool infinite = false)
	{
		FarmingPlan plan = UPlan() with
		{
			DungeonId = dungeonId,
			StartFloor = planStartFloor,
			TargetCycles = targetCycles,
			Infinite = infinite,
			StopAfterFloor = null,
			HoldAfterClear = false
		};
		SaveSlotSnapshot slot = new SaveSlotSnapshot(0, false, slotStartFloor, "10", string.Empty, true)
		{
			RowFingerprint = new string('c', 64)
		};
		string json = JsonSerializer.Serialize(new
		{
			Character = 1UL,
			Plan = plan,
			Slot = slot,
			CompletedCycles = 0,
			Failures = 0,
			SettingsFingerprint = new string('d', 64)
		});
		string path = Path.Combine(Path.GetTempPath(), "ddh-u-pause-" + Guid.NewGuid().ToString("N") + ".json");
		File.WriteAllText(path, json);
		try
		{
			FsdEngine engine = (FsdEngine)RuntimeHelpers.GetUninitializedObject(typeof(FsdEngine));
			typeof(FsdEngine).GetField("_checkpointPath", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(engine, path);
			MethodInfo method = typeof(FsdEngine).GetMethod("ReadProgressionCheckpoint", BindingFlags.Instance | BindingFlags.NonPublic)!;
			try
			{
				return method.Invoke(engine, null)!;
			}
			catch (TargetInvocationException ex) when (ex.InnerException != null)
			{
				throw ex.InnerException;
			}
		}
		finally
		{
			if (File.Exists(path)) File.Delete(path);
		}
	}

	[Fact]
	public void U_progression_checkpoint_accepts_legal_group_floors_and_rejects_invalid()
	{
		foreach (int slotFloor in new[] { 11, 21, 31, 41, 51, 61, 71, 81, 91 })
		{
			Assert.NotNull(ReadCheckpoint(3u, 1, slotFloor));
		}
		Assert.Throws<InvalidDataException>(() => ReadCheckpoint(3u, 1, 1));
		Assert.Throws<InvalidDataException>(() => ReadCheckpoint(3u, 1, 12));
		Assert.Throws<InvalidDataException>(() => ReadCheckpoint(3u, 1, 101));
		Assert.NotNull(ReadCheckpoint(2u, 1, 91));
		Assert.NotNull(ReadCheckpoint(4u, 1, 91));
	}

	[Fact]
	public void Orthos_terminal_policy_matches_client_godstone_and_eo99_guard()
	{
		Assert.True(ResultAltarPolicy.TryGet(3u, 100, out ResultAltarProfile profile));
		Assert.Equal(2013285u, profile.BaseId);
		Assert.Equal(ResultAltarEvidence.FreshDutyCompletion, profile.Evidence);
		Assert.Equal(ResultAltarPolicy.OrthosAltarBaseId, profile.BaseId);
		Assert.False(ResultAltarPolicy.TryGet(3u, 99, out _));
		Assert.True(ResultAltarPolicy.TryGet(2u, 100, out ResultAltarProfile hoh));
		Assert.Equal(ResultAltarEvidence.NewExit, hoh.Evidence);
		Assert.True(ResultAltarPolicy.TryGet(4u, 100, out ResultAltarProfile pt));
		Assert.Equal(ResultAltarEvidence.FreshDutyCompletion, pt.Evidence);

		Assert.Equal(2013287u, Eo99TransitionPolicy.PassageBaseId);
		Assert.True(Eo99TransitionPolicy.CanApproach(3u, 99, inCombat: false, passageOpen: true));
		Assert.False(Eo99TransitionPolicy.CanApproach(3u, 99, inCombat: true, passageOpen: true));
		Assert.False(Eo99TransitionPolicy.CanApproach(3u, 99, inCombat: false, passageOpen: false));
		Assert.False(Eo99TransitionPolicy.CanApproach(3u, 98, inCombat: false, passageOpen: true));
		Assert.False(Eo99TransitionPolicy.CanApproach(3u, 100, inCombat: false, passageOpen: true));
		Assert.False(Eo99TransitionPolicy.CanApproach(4u, 99, inCombat: false, passageOpen: true));
		Assert.False(Eo99TransitionPolicy.CanApproach(2u, 99, inCombat: false, passageOpen: true));
		Assert.True(Eo99TransitionPolicy.ShouldDeferDutyCompletion(terminalRewardsRequired: true, 99));
		Assert.True(Eo99TransitionPolicy.ShouldDeferDutyCompletion(terminalRewardsRequired: true, 91));
		Assert.False(Eo99TransitionPolicy.ShouldDeferDutyCompletion(terminalRewardsRequired: true, 100));
		Assert.False(Eo99TransitionPolicy.ShouldDeferDutyCompletion(terminalRewardsRequired: false, 99));
	}

	[Fact]
	public void U_floor_classification_and_spin_policy_and_ui_copy_are_finalized()
	{
		for (int floor = 10; floor <= 90; floor += 10)
		{
			Assert.Equal(DeepDungeonFloorKind.Boss, DeepDungeonFloorClassifier.Classify(3u, floor));
			Assert.False(DeepDungeonBossPolicy.UsesSpin(3u, floor));
		}
		for (int floor = 91; floor <= 98; floor++)
		{
			Assert.Equal(DeepDungeonFloorKind.Mob, DeepDungeonFloorClassifier.Classify(3u, floor));
			Assert.False(DeepDungeonBossPolicy.UsesSpin(3u, floor));
		}
		Assert.Equal(DeepDungeonFloorKind.Boss, DeepDungeonFloorClassifier.Classify(3u, 99));
		Assert.Equal(DeepDungeonFloorKind.Result, DeepDungeonFloorClassifier.Classify(3u, 100));
		Assert.False(DeepDungeonBossPolicy.UsesSpin(3u, 99));
		for (int floor = 1; floor <= 100; floor++) Assert.False(DeepDungeonBossPolicy.UsesSpin(3u, floor));
		Assert.Equal("正统优雷卡", GenericRecoveryPotionCatalog.GetOption(38956u).Hint);
		Assert.Equal("殊级恢复药", GenericRecoveryPotionCatalog.GetOption(38956u).Name);
		PropertyInfo? labels = typeof(FsdEngine).GetProperty("FarmingDungeonLabels", BindingFlags.NonPublic | BindingFlags.Static);
		Assert.NotNull(labels);
		string[] values = Assert.IsType<string[]>(labels!.GetValue(null));
		Assert.Equal("正统优雷卡", values[3]);
		Assert.DoesNotContain(values, value => value.Contains("测试", StringComparison.Ordinal));
	}
}
