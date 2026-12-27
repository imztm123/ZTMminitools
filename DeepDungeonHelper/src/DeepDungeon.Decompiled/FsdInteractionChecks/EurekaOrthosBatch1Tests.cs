#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-24.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Map;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using Xunit;

namespace FsdInteractionChecks;

public sealed class EurekaOrthosBatch1Tests
{
	private const BindingFlags PrivateStatic = BindingFlags.NonPublic | BindingFlags.Static;

	private static FarmingPlan UPlan()
	{
		Assert.True(FarmingPlan.TryCreate(FarmingMode.DeepProgression, SaveUse.Create, 1, 1, infinite: false, hoard: false, gold: true, silver: true, bronze: false, out FarmingPlan? plan, out string error, dungeonId: 3u), error);
		return Assert.IsType<FarmingPlan>(plan);
	}

	[Fact]
	public void U_plan_unlocks_1_through_100_without_forced_hold_or_stop()
	{
		FarmingPlan plan = UPlan();
		Assert.True(plan.IsEurekaOrthos);
		Assert.Equal(3u, plan.DungeonId);
		Assert.Equal(1, plan.StartFloor);
		Assert.Equal(100, plan.MaxFloor);
		Assert.Null(plan.StopAfterFloor);
		Assert.Equal(91, plan.TerminalEntryFloor);
		Assert.False(plan.HoldOnFailure);
		Assert.False(plan.StopsForTerminalReview);
		Assert.True((plan with { StopAfterFloor = 100 }).StopsForTerminalReview);
		Assert.False(plan.ReusesSave);
	}

	[Theory]
	[InlineData(FarmingMode.Hoard, SaveUse.Create, 31)]
	[InlineData(FarmingMode.Hoard, SaveUse.Prepared, 1)]
	[InlineData(FarmingMode.Aetherpool, SaveUse.Prepared, 1)]
	[InlineData(FarmingMode.HoardDiscovery, SaveUse.Create, 1)]
	[InlineData(FarmingMode.DeepProgression, SaveUse.Create, 0)]
	[InlineData(FarmingMode.DeepProgression, SaveUse.Create, 21)]
	[InlineData(FarmingMode.DeepProgression, SaveUse.Prepared, 1)]
	public void U_plan_rejects_non_deep_progression_or_invalid_start(FarmingMode mode, SaveUse saveUse, int startFloor)
	{
		bool ok = FarmingPlan.TryCreate(mode, saveUse, startFloor, 1, infinite: false, hoard: false, gold: true, silver: true, bronze: false, out FarmingPlan? plan, out string error, dungeonId: 3u);
		Assert.False(ok);
		Assert.Null(plan);
		Assert.NotEmpty(error);
	}

	[Theory]
	[InlineData(1u, 200, false)]
	[InlineData(2u, 100, false)]
	[InlineData(4u, 100, false)]
	public void Legacy_dungeons_keep_their_plan_limits(uint dungeonId, int maxFloor, bool expectedHold)
	{
		Assert.True(FarmingPlan.TryCreate(FarmingMode.DeepProgression, SaveUse.Create, 1, 1, infinite: false, hoard: false, gold: true, silver: true, bronze: false, out FarmingPlan? plan, out string error, dungeonId), error);
		Assert.NotNull(plan);
		Assert.Equal(maxFloor, plan!.MaxFloor);
		Assert.Equal(expectedHold, plan.IsEurekaOrthos);
		Assert.Null(plan.StopAfterFloor);
		Assert.False(plan.HoldOnFailure);
	}

	[Fact]
	public void U_standard_deep_progression_recovery_and_clear_follow_standard_delete_policy()
	{
		FarmingPlan plan = UPlan();
		FarmingAttemptResult failure = new(1, false, true, false, false);
		FarmingSessionDecision failed = FarmingSessionPolicy.Decide(plan, in failure);
		Assert.True(failed.DeleteOwnedSave);
		Assert.True(failed.RecoverFailure);
		FarmingAttemptResult clear = new(91, true, false, false, false);
		FarmingSessionDecision cleared = FarmingSessionPolicy.Decide(plan, in clear);
		Assert.True(cleared.CountCycle);
		Assert.True(cleared.DeleteOwnedSave);
		FarmingSessionDecision held = FarmingSessionPolicy.Decide(plan with { HoldOnFailure = true }, in failure);
		Assert.False(held.DeleteOwnedSave);
		Assert.False(held.RecoverFailure);
	}

	[Fact]
	public void U_stop_boundary_at_100_and_legacy_deep_progression_still_can_recover()
	{
		FarmingPlan u = UPlan() with { StopAfterFloor = 100 };
		FarmingAttemptResult clear = new(1, true, false, false, false);
		Assert.False(FarmingSessionPolicy.ReachedStopBoundary(u, in clear));
		FarmingAttemptResult terminalClear = new(91, true, false, false, false);
		Assert.True(FarmingSessionPolicy.ReachedStopBoundary(u, in terminalClear));
		FarmingAttemptResult fail = new(1, false, true, false, false);
		Assert.False(FarmingSessionPolicy.ReachedStopBoundary(u, in fail));

		Assert.True(FarmingPlan.TryCreate(FarmingMode.DeepProgression, SaveUse.Create, 1, 1, infinite: false, hoard: false, gold: true, silver: true, bronze: false, out FarmingPlan? pt, out string error, dungeonId: 4u), error);
		FarmingSessionDecision legacyFailure = FarmingSessionPolicy.Decide(pt!, in fail);
		Assert.True(legacyFailure.DeleteOwnedSave);
		Assert.True(legacyFailure.RecoverFailure);
	}

	[Fact]
	public void Orthos_policy_isolates_delete_pause_items_and_legacy_events()
	{
		Assert.True(EurekaOrthosPolicy.IsEurekaOrthos(3u));
		Assert.False(EurekaOrthosPolicy.IsEurekaOrthos(4u));
		Assert.True(EurekaOrthosPolicy.AllowsSaveDeletion(3u));
		Assert.True(EurekaOrthosPolicy.AllowsProgressionPause(3u));
		Assert.True(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(3u, 2u));
		Assert.True(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(3u, 3u));
		Assert.False(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(3u, 6u));
		Assert.True(EurekaOrthosPolicy.AllowsAutomaticStone(3u, EurekaOrthosPolicy.DemicloneUno, EurekaOrthosStonePurpose.BossDemiclone));
		Assert.False(EurekaOrthosPolicy.AllowsAutomaticStone(3u, EurekaOrthosPolicy.DemicloneUno, EurekaOrthosStonePurpose.None));
		Assert.True(EurekaOrthosPolicy.AllowsAutomaticBossBuffs(3u));
		Assert.True(EurekaOrthosPolicy.AllowsSaveDeletion(1u));
		Assert.True(EurekaOrthosPolicy.AllowsProgressionPause(2u));
		Assert.True(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(4u, 6u));
		Assert.True(EurekaOrthosPolicy.AllowsAutomaticStone(4u, 4, EurekaOrthosStonePurpose.None));
		Assert.True(EurekaOrthosPolicy.AllowsAutomaticStone(4u, 3, EurekaOrthosStonePurpose.BossDemiclone));
		Assert.True(EurekaOrthosPolicy.AllowsAutomaticBossBuffs(4u));
		Assert.True(EurekaOrthosPolicy.SuppressesLegacyHoardEvent(3u, "hoard-acquired"));
		Assert.True(EurekaOrthosPolicy.SuppressesLegacyHoardEvent(3u, "hoard-abandoned"));
		Assert.False(EurekaOrthosPolicy.SuppressesLegacyHoardEvent(3u, "floor-changed"));
		Assert.False(EurekaOrthosPolicy.SuppressesLegacyHoardEvent(4u, "hoard-acquired"));
	}

	[Fact]
	public void U_entry_spec_uses_client_raw_keys_and_both_floor_labels()
	{
		Type type = typeof(PtEntryText);
		FieldInfo? specsField = type.GetField("Specs", PrivateStatic);
		Assert.NotNull(specsField);
		Array? specs = specsField!.GetValue(null) as Array;
		Assert.NotNull(specs);
		object? spec = null;
		foreach (object? item in specs!)
		{
			if (item != null && (uint)item.GetType().GetProperty("DungeonId")!.GetValue(item)! == 3u)
			{
				spec = item;
				break;
			}
		}
		Assert.NotNull(spec);
		Type specType = spec!.GetType();
		Assert.Equal("custom/008/CtsDdd3Entrance_00817", specType.GetProperty("SheetName")!.GetValue(spec));
		Assert.Equal("TEXT_CTSDDD3ENTRANCE_00817_", specType.GetProperty("Prefix")!.GetValue(spec));
		IDictionary canonical = Assert.IsAssignableFrom<IDictionary>(specType.GetProperty("CanonicalKeys")!.GetValue(spec));
		Assert.Equal(10, canonical.Count);
		Assert.Equal("KHATUN_000_010", canonical["SOLO_EXPLAIN"]);
		foreach (string key in new[] { "START_MENU_ENTER", "START_MENU_RESET", "ENTER_MENU_TITLE", "ENTER_MENU_FIXED", "ENTER_MENU_MATCHING", "ENTER_MENU_BACK", "ENTER_FIXED_Q", "ENTER_SOLO", "ENTER_WHICH_Q" })
		{
			Assert.Equal(key, canonical[key]);
		}
		IDictionary floors = Assert.IsAssignableFrom<IDictionary>(specType.GetProperty("FloorKeys")!.GetValue(spec));
		Assert.Equal(2, floors.Count);
		Assert.Equal("ENTER_A1", floors[1]);
		Assert.Equal("ENTER_A2", floors[21]);
		Assert.Equal("ENTER_A3", specType.GetProperty("FloorBackKey")!.GetValue(spec));
	}

	[Theory]
	[InlineData(0, 1264, 1242)]
	[InlineData(1, 1276, 1264)]
	public void Embedded_U_maps_deserialize_and_build_navbitmap_safely(int layout, int width, int height)
	{
		FloorMap.Reset();
		try
		{
			FloorMapKey key = new FloorMapKey(3u, 1, 1099u, layout);
			FloorMap? map = FloorMap.Get(key);
			Assert.NotNull(map);
			Assert.False(FloorMap.Failed, FloorMap.Error);
			FloorMap m = map!;
			Assert.Equal(width, m.Width);
			Assert.Equal(height, m.Height);
			Assert.Equal(((width + 31) / 32) * 4, m.RowBytes);
			Assert.Equal(m.RowBytes * m.Height, m.Bits.Length);
			Assert.Equal(21, m.Centers.Count(c => c.HasValue));
			Assert.Equal(28, m.Doors.Length);
			Assert.All(m.Doors, d =>
			{
				Assert.InRange(d.Cell, 0, 24);
				Assert.Contains(d.Connection, new[] { 1, 2, 4, 8 });
				Assert.True(float.IsFinite(d.Box.M41));
				Assert.True(float.IsFinite(d.Box.M43));
			});
			ushort[] openFlags = new ushort[25];
			Array.Fill(openFlags, (ushort)15);
			NavBitmap open = new NavBitmap(m, key, openFlags);
			Assert.Equal(21, open.RoomAnchors.Count);
			Assert.Equal(0, open.ClosedBoxes);
			NavBitmap closed = new NavBitmap(m, key, new ushort[25]);
			Assert.Equal(28, closed.ClosedBoxes);
			Assert.Empty(closed.RoomAnchors);
			if (layout == 0)
			{
				Assert.True(IsBlockedWorld(m, -305.25f, 249.0f));
				Assert.False(IsBlockedWorld(m, -300.0f, 244.0f));
			}
			else
			{
				Assert.True(IsBlockedWorld(m, 284.75f, -227.0f));
				Assert.True(IsBlockedWorld(m, 267.0f, -245.0f));
				Assert.True(IsBlockedWorld(m, 243.75f, -291.0f));
				Assert.True(IsBlockedWorld(m, 340.75f, -383.0f));
				Assert.False(IsBlockedWorld(m, 300.0f, -300.0f));
			}
		}
		finally
		{
			FloorMap.Reset();
		}
	}

	[Fact]
	public void U_floor_map_key_is_routable_for_layout_a_and_b()
	{
		Assert.True(FloorMapKey.TryCreate(3u, 1, 1099u, 0, out FloorMapKey a));
		Assert.True(FloorMapKey.TryCreate(3u, 10, 1099u, 1, out FloorMapKey b));
		Assert.Equal(3u, a.Dungeon);
		Assert.Equal(1, a.Set);
		Assert.Equal(0, a.Layout);
		Assert.Equal(1099u, a.Territory);
		Assert.Equal(1, b.Set);
		Assert.Equal(1, b.Layout);
	}

	private static FsdEngine? UninitializedEngine(uint dungeonId)
	{
		FsdEngine? engine = (FsdEngine?)RuntimeHelpers.GetUninitializedObject(typeof(FsdEngine));
		if (engine == null) return null;
		FsdSettings settings = new FsdSettings();
		settings.Farming.DungeonId = dungeonId;
		typeof(FsdEngine).GetField("_configuration", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(engine, settings);
		return engine;
	}

	[Fact]
	public void Engine_effective_scenario_does_not_fallback_u_to_pt()
	{
		FsdEngine? engine = UninitializedEngine(3u);
		Assert.NotNull(engine);
		MethodInfo method = typeof(FsdEngine).GetMethod("GetEffectiveScenarioIndex", BindingFlags.Instance | BindingFlags.NonPublic)!;
		int result = (int)method.Invoke(engine, null)!;
		Assert.Equal(1, result);
		FsdSettings settings = (FsdSettings)typeof(FsdEngine).GetField("_configuration", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(engine)!;
		Assert.Equal(3u, settings.Farming.DungeonId);
		string[] labels = (string[])typeof(FsdEngine).GetProperty("FarmingDungeonLabels", PrivateStatic)!.GetValue(null)!;
		Assert.Equal(4, labels.Length);
		Assert.Contains(labels, label => label.Contains("正统优雷卡"));
	}

	[Fact]
	public void Engine_pause_request_for_u_is_not_blocked_by_batch1_policy()
	{
		FsdEngine? engine = UninitializedEngine(3u);
		Assert.NotNull(engine);
		MethodInfo method = typeof(FsdEngine).GetMethod("RequestProgressionPause", BindingFlags.Instance | BindingFlags.NonPublic)!;
		method.Invoke(engine, null);
		string? error = (string?)typeof(FsdEngine).GetField("_farmingError", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(engine);
		Assert.Null(error);
		Assert.True(EurekaOrthosPolicy.AllowsProgressionPause(3u));
	}

	[Fact]
	public unsafe void U_automatic_pomander_whitelist_allows_ten_slots_and_blocks_prototypes()
	{
		InstanceContentDeepDungeon dd = default;
		dd.DeepDungeonId = 3;
		dd.DeepDungeonBanId = 0;
		dd.Floor = 1;
		uint[] allowed = { 1u, 2u, 3u, 4u, 5u, 7u, 8u, 10u, 13u, 14u };
		uint[] blocked = { 0u, 6u, 9u, 11u, 12u, 15u };
		foreach (uint slot in allowed)
		{
			Assert.True(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(3u, slot));
			Assert.True(FloorItemExecutor.CanUsePomanderOnFloor(slot, &dd));
		}
		foreach (uint slot in blocked)
		{
			Assert.False(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(3u, slot));
			Assert.False(FloorItemExecutor.CanUsePomanderOnFloor(slot, &dd));
			FloorItemExecutor? blockedExecutor = (FloorItemExecutor?)RuntimeHelpers.GetUninitializedObject(typeof(FloorItemExecutor));
			Assert.NotNull(blockedExecutor);
			Assert.False(blockedExecutor!.TryUsePomander(slot, &dd, "unit-test"));
		}
		FloorItemExecutor? executor = (FloorItemExecutor?)RuntimeHelpers.GetUninitializedObject(typeof(FloorItemExecutor));
		Assert.NotNull(executor);
		for (byte stoneId = 0; stoneId < 16; stoneId++)
		{
			bool legalDemiclone = stoneId is 1 or 2 or 3;
			Assert.Equal(legalDemiclone, EurekaOrthosPolicy.AllowsAutomaticStone(3u, stoneId, EurekaOrthosStonePurpose.BossDemiclone));
			Assert.Equal(legalDemiclone, EurekaOrthosPolicy.AllowsAutomaticStone(3u, stoneId, EurekaOrthosStonePurpose.SilverChestOvercap));
			Assert.False(EurekaOrthosPolicy.AllowsAutomaticStone(3u, stoneId, FloorItemExecutor.ToOrthosStonePurpose(FloorItemUsePurpose.Automatic)));
			Assert.False(executor!.TryDispatchFloorStone(stoneId, &dd, "unit-test", FloorItemUsePurpose.Automatic));
		}
		Assert.True(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(4u, 6u));
		Assert.True(EurekaOrthosPolicy.AllowsAutomaticStone(4u, 4, EurekaOrthosStonePurpose.None));
	}

	[Fact]
	public void U_boss_buff_policy_allows_only_whitelisted_support_slots()
	{
		Assert.True(EurekaOrthosPolicy.AllowsAutomaticBossBuffs(3u));
		Assert.True(EurekaOrthosPolicy.AllowsAutomaticBossBuffs(4u));
		Assert.True(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(3u, 2u));
		Assert.True(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(3u, 3u));
		Assert.False(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(3u, 11u));
		Assert.False(EurekaOrthosPolicy.AllowsAutomaticStone(3u, EurekaOrthosPolicy.DemicloneUno, EurekaOrthosStonePurpose.None));
		Assert.True(EurekaOrthosPolicy.AllowsAutomaticStone(3u, EurekaOrthosPolicy.DemicloneUno, EurekaOrthosStonePurpose.BossDemiclone));
		Assert.False(EurekaOrthosPolicy.AllowsAutomaticStone(3u, 4, EurekaOrthosStonePurpose.BossDemiclone));
	}

	private static bool IsBlockedWorld(FloorMap map, float worldX, float worldZ)
	{
		int gx = (int)MathF.Floor((worldX - map.Origin.X) / map.PixelSize);
		int gz = (int)MathF.Floor((worldZ - map.Origin.Z) / map.PixelSize);
		Assert.InRange(gx, 0, map.Width - 1);
		Assert.InRange(gz, 0, map.Height - 1);
		return (map.Bits[gz * map.RowBytes + (gx >> 3)] & (128 >> (gx & 7))) != 0;
	}

	[Fact]
	public void U_boss_demiclone_priority_is_uno_then_onion_then_doga()
	{
		Assert.Equal(EurekaOrthosPolicy.DemicloneUno, EurekaOrthosPolicy.SelectBossDemiclone(3u, new byte[] { 1, 2, 3 }, 0, anyDemicloneConfirmed: false, hasPending: false, friendlyDemiclonePresent: false, IsNeverBlocked));
		Assert.Equal(EurekaOrthosPolicy.DemicloneOnion, EurekaOrthosPolicy.SelectBossDemiclone(3u, new byte[] { 2, 3 }, 0, anyDemicloneConfirmed: false, hasPending: false, friendlyDemiclonePresent: false, IsNeverBlocked));
		Assert.Equal(EurekaOrthosPolicy.DemicloneDoga, EurekaOrthosPolicy.SelectBossDemiclone(3u, new byte[] { 2 }, 0, anyDemicloneConfirmed: false, hasPending: false, friendlyDemiclonePresent: false, IsNeverBlocked));
		Assert.Equal(0, EurekaOrthosPolicy.SelectBossDemiclone(3u, new byte[] { 0, 4 }, 0, anyDemicloneConfirmed: false, hasPending: false, friendlyDemiclonePresent: false, IsNeverBlocked));
		Assert.True(EurekaOrthosPolicy.IsDemicloneTypeId(1) && EurekaOrthosPolicy.IsDemicloneTypeId(2) && EurekaOrthosPolicy.IsDemicloneTypeId(3));
		Assert.False(EurekaOrthosPolicy.IsDemicloneTypeId(0));
		Assert.False(EurekaOrthosPolicy.IsDemicloneTypeId(4));
		Assert.True(EurekaOrthosPolicy.IsDemicloneFriendlyNameId(12319u) && EurekaOrthosPolicy.IsDemicloneFriendlyNameId(12320u) && EurekaOrthosPolicy.IsDemicloneFriendlyNameId(12321u));
		Assert.False(EurekaOrthosPolicy.IsDemicloneFriendlyNameId(12322u));
	}

	[Fact]
	public void U_boss_demiclone_mutex_blocks_after_confirmed_pending_friendly_or_ban()
	{
		byte[] all = new byte[] { 1, 2, 3 };
		Assert.Equal(EurekaOrthosPolicy.DemicloneUno, EurekaOrthosPolicy.SelectBossDemiclone(3u, all, 0, anyDemicloneConfirmed: true, hasPending: false, friendlyDemiclonePresent: false, IsNeverBlocked));
		Assert.Equal(0, EurekaOrthosPolicy.SelectBossDemiclone(3u, all, 0, anyDemicloneConfirmed: false, hasPending: true, friendlyDemiclonePresent: false, IsNeverBlocked));
		Assert.Equal(0, EurekaOrthosPolicy.SelectBossDemiclone(3u, all, 0, anyDemicloneConfirmed: false, hasPending: false, friendlyDemiclonePresent: true, IsNeverBlocked));
		Assert.Equal(0, EurekaOrthosPolicy.SelectBossDemiclone(3u, all, 6, anyDemicloneConfirmed: false, hasPending: false, friendlyDemiclonePresent: false, IsNeverBlocked));
		Assert.Equal(EurekaOrthosPolicy.DemicloneOnion, EurekaOrthosPolicy.SelectBossDemiclone(3u, all, 0, anyDemicloneConfirmed: false, hasPending: false, friendlyDemiclonePresent: false, id => id == EurekaOrthosPolicy.DemicloneUno));
	}

	[Fact]
	public void U_silver_overcap_priority_is_doga_onion_uno_and_requires_full_stock()
	{
		Assert.Equal(EurekaOrthosPolicy.DemicloneDoga, EurekaOrthosPolicy.SelectSilverOvercapDemiclone(3u, new byte[] { 1, 2, 3 }, 0, 3, false, false, false, IsNeverBlocked));
		Assert.Equal(EurekaOrthosPolicy.DemicloneOnion, EurekaOrthosPolicy.SelectSilverOvercapDemiclone(3u, new byte[] { 1, 3 }, 0, 3, false, false, false, IsNeverBlocked));
		Assert.Equal(EurekaOrthosPolicy.DemicloneUno, EurekaOrthosPolicy.SelectSilverOvercapDemiclone(3u, new byte[] { 1 }, 0, 3, false, false, false, IsNeverBlocked));
		Assert.Equal(0, EurekaOrthosPolicy.SelectSilverOvercapDemiclone(3u, new byte[] { 1, 2, 3 }, 0, 2, false, false, false, IsNeverBlocked));
		Assert.Equal(0, EurekaOrthosPolicy.SelectSilverOvercapDemiclone(3u, new byte[] { 1, 2, 3 }, 6, 3, false, false, false, IsNeverBlocked));
		Assert.Equal(0, EurekaOrthosPolicy.SelectSilverOvercapDemiclone(3u, new byte[] { 0, 4 }, 0, 3, false, false, false, IsNeverBlocked));
		Assert.Equal(EurekaOrthosPolicy.DemicloneOnion, EurekaOrthosPolicy.SelectSilverOvercapDemiclone(3u, new byte[] { 1, 2, 3 }, 0, 3, false, false, false, id => id == EurekaOrthosPolicy.DemicloneDoga));
		Assert.Equal(0, EurekaOrthosPolicy.SelectSilverOvercapDemiclone(3u, new byte[] { 1, 2, 3 }, 0, 3, true, false, false, IsNeverBlocked));
		Assert.Equal(0, EurekaOrthosPolicy.SelectSilverOvercapDemiclone(3u, new byte[] { 1, 2, 3 }, 0, 3, false, true, false, IsNeverBlocked));
		Assert.Equal(0, EurekaOrthosPolicy.SelectSilverOvercapDemiclone(3u, new byte[] { 1, 2, 3 }, 0, 3, false, false, true, IsNeverBlocked));
	}

	[Fact]
	public void U_stone_policy_limits_legal_ids_and_purposes_while_legacy_stays_open()
	{
		foreach (byte id in new byte[] { 1, 2, 3 })
		{
			Assert.True(EurekaOrthosPolicy.AllowsAutomaticStone(3u, id, EurekaOrthosStonePurpose.BossDemiclone));
			Assert.True(EurekaOrthosPolicy.AllowsAutomaticStone(3u, id, EurekaOrthosStonePurpose.SilverChestOvercap));
			foreach (FloorItemUsePurpose purpose in new[] { FloorItemUsePurpose.Automatic, FloorItemUsePurpose.GoldChestOvercap, FloorItemUsePurpose.NaturalReveal, FloorItemUsePurpose.NaturalPassageMazeroot, FloorItemUsePurpose.BossSerenity, FloorItemUsePurpose.FloorClear })
			{
				Assert.False(EurekaOrthosPolicy.AllowsAutomaticStone(3u, id, FloorItemExecutor.ToOrthosStonePurpose(purpose)));
			}
		}
		Assert.False(EurekaOrthosPolicy.AllowsAutomaticStone(3u, 0, EurekaOrthosStonePurpose.BossDemiclone));
		Assert.False(EurekaOrthosPolicy.AllowsAutomaticStone(3u, 4, EurekaOrthosStonePurpose.BossDemiclone));
		Assert.True(EurekaOrthosPolicy.AllowsAutomaticStone(4u, 3, FloorItemExecutor.ToOrthosStonePurpose(FloorItemUsePurpose.BossSerenity)));
		Assert.Equal(EurekaOrthosStonePurpose.BossDemiclone, FloorItemExecutor.ToOrthosStonePurpose(FloorItemUsePurpose.BossDemiclone));
		Assert.Equal(EurekaOrthosStonePurpose.SilverChestOvercap, FloorItemExecutor.ToOrthosStonePurpose(FloorItemUsePurpose.SilverChestOvercap));
		Assert.Equal(EurekaOrthosStonePurpose.None, FloorItemExecutor.ToOrthosStonePurpose(FloorItemUsePurpose.Automatic));
	}

	private static bool IsNeverBlocked(byte _)
	{
		return false;
	}

	private static unsafe FloorExplorationController CreateControllerForOvercap(InstanceContentDeepDungeon* dd)
	{
		FloorExplorationController controller = (FloorExplorationController)RuntimeHelpers.GetUninitializedObject(typeof(FloorExplorationController));
		typeof(FloorExplorationController).GetField("_scopeDd", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(controller, Pointer.Box(dd, typeof(InstanceContentDeepDungeon*)));
		return controller;
	}

	private static ChestInteractionAttempt CreateOvercapAttempt(uint? gold, uint? silver)
	{
		ChestInteractionAttempt attempt = (ChestInteractionAttempt)RuntimeHelpers.GetUninitializedObject(typeof(ChestInteractionAttempt));
		attempt.PendingGoldOvercapSlotIndex = gold;
		attempt.PendingSilverOvercapStoneRowId = silver;
		return attempt;
	}

	private static ChestOvercapProgress ResolveOvercap(FloorExplorationController controller, ChestInteractionAttempt attempt)
	{
		MethodInfo method = typeof(FloorExplorationController).GetMethod("ResolveCoordChestOvercap", BindingFlags.Instance | BindingFlags.NonPublic)!;
		return (ChestOvercapProgress)method.Invoke(controller, new object[] { attempt })!;
	}

	[Theory]
	[InlineData(1, 1)]
	[InlineData(2, 1)]
	[InlineData(3, 1)]
	[InlineData(4, 1)]
	[InlineData(5, 1)]
	[InlineData(0, 1)]
	[InlineData(6, 1)]
	[InlineData(2, 0)]
	public unsafe void DemicloneOverflowRecognizesOrthosAndIncense(uint incoming, byte count)
	{
		var source = (NativeDeepDungeonLogMessageSource)RuntimeHelpers.GetUninitializedObject(typeof(NativeDeepDungeonLogMessageSource));
		using var watcher = new ChatWatchers(source);
		ChatWatchers.StateChangedInfo? observed = null;
		watcher.StateChanged += e => observed = e;
		typeof(NativeDeepDungeonLogMessageSource).GetMethod("Publish", BindingFlags.Instance | BindingFlags.NonPublic)!
			.Invoke(source, new object[] { new NativeDeepDungeonLogMessage(10287, incoming, 0, count) });
		if (count == 0 || incoming is 0 or > 5)
		{
			Assert.Null(observed);
			return;
		}
		Assert.Equal("SilverChestOvercapObserved", observed?.Reason);
		Assert.Equal(incoming, observed!.SilverChestOvercapRowId);
		if (incoming > 3) return;

		InstanceContentDeepDungeon dd = default;
		dd.DeepDungeonId = 3;
		dd.Magicite[0] = 1;
		dd.Magicite[1] = dd.Magicite[2] = 2;
		var attempt = CreateOvercapAttempt(null, observed.SilverChestOvercapRowId);
		Assert.Equal(EurekaOrthosPolicy.DemicloneDoga, EurekaOrthosPolicy.SelectSilverOvercapDemiclone(
			3, dd.Magicite, 0, 3, false, false, false, IsNeverBlocked));
		dd.Magicite[2] = 0;
		attempt.NextInteractAt = DateTime.MaxValue;
		Assert.Equal(ChestOvercapProgress.Ready, ResolveOvercap(CreateControllerForOvercap(&dd), attempt));
		Assert.Null(attempt.PendingSilverOvercapStoneRowId);
		Assert.Equal(DateTime.MinValue, attempt.NextInteractAt);
	}

	[Fact]
	public unsafe void U_overcap_without_pending_is_ready_and_non_whitelist_is_policy_skipped()
	{
		InstanceContentDeepDungeon dd = default;
		dd.DeepDungeonId = 3;
		FloorExplorationController controller = CreateControllerForOvercap(&dd);
		Assert.Equal(ChestOvercapProgress.Ready, ResolveOvercap(controller, CreateOvercapAttempt(null, null)));
		dd.Magicite[0] = 1;
		dd.Magicite[1] = 2;
		ChestInteractionAttempt depletedSilver = CreateOvercapAttempt(null, 1u);
		Assert.Equal(ChestOvercapProgress.Ready, ResolveOvercap(controller, depletedSilver));
		Assert.Null(depletedSilver.PendingSilverOvercapStoneRowId);
		Assert.Equal(DateTime.MinValue, depletedSilver.NextInteractAt);
		dd.Magicite[2] = 3;
		dd.DeepDungeonBanId = 6;
		ChestInteractionAttempt bannedSilver = CreateOvercapAttempt(null, 1u);
		Assert.Equal(ChestOvercapProgress.PolicySkipped, ResolveOvercap(controller, bannedSilver));
		Assert.Equal(1u, bannedSilver.PendingSilverOvercapStoneRowId);
		Assert.Equal(ChestOvercapProgress.PolicySkipped, ResolveOvercap(controller, CreateOvercapAttempt(11u, null)));
		Assert.Equal(ChestOvercapProgress.PolicySkipped, ResolveOvercap(controller, CreateOvercapAttempt(12u, null)));
	}

	[Fact]
	public void Activity_dungeon_name_has_u_mapping_and_preserves_legacy()
	{
		Assert.Equal("正统优雷卡", FsdEngine.ResolveActivityDungeonName(3u));
		Assert.Equal("死者宫殿", FsdEngine.ResolveActivityDungeonName(1u));
		Assert.Equal("天之御柱", FsdEngine.ResolveActivityDungeonName(2u));
		Assert.Equal("朝圣交错路", FsdEngine.ResolveActivityDungeonName(4u));
		Assert.Null(FsdEngine.ResolveActivityDungeonName(5u));
	}

	[Fact]
	public void Resolve_replay_dungeon_id_uses_first_nonzero_source()
	{
		Assert.Equal(3u, FloorPhaseController.ResolveReplayDungeonId(null, 0u, 3u));
		Assert.Equal(3u, FloorPhaseController.ResolveReplayDungeonId(3u, 0u, 0u));
		Assert.Equal(3u, FloorPhaseController.ResolveReplayDungeonId(0u, 3u, 0u));
		Assert.Equal(2u, FloorPhaseController.ResolveReplayDungeonId(null, 2u, 3u));
		Assert.Equal(0u, FloorPhaseController.ResolveReplayDungeonId(null, 0u, 0u));
	}

	private static FloorPhaseController CreateReplayController(out SessionStatsTracker stats)
	{
		FloorPhaseController controller = (FloorPhaseController)RuntimeHelpers.GetUninitializedObject(typeof(FloorPhaseController));
		stats = new SessionStatsTracker();
		typeof(FloorPhaseController).GetField("<SessionStats>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(controller, stats);
		return controller;
	}

	private static RunContext CreateReplayContext(FarmingPlan plan)
	{
		RunContext context = (RunContext)RuntimeHelpers.GetUninitializedObject(typeof(RunContext));
		typeof(RunContext).GetField("FarmingPlan", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(context, plan);
		return context;
	}

	[Fact]
	public void Replay_event_blocks_u_legacy_hoard_stats_from_plan_or_floor_runtime()
	{
		FloorPhaseController planController = CreateReplayController(out SessionStatsTracker planStats);
		typeof(FloorPhaseController).GetField("_ctx", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(planController, CreateReplayContext(UPlan()));
		planController.RecordReplayEvent("hoard-acquired", new { });
		planController.RecordReplayEvent("hoard-abandoned", new { });
		Assert.Equal(0, planStats.HoardsAcquired);
		Assert.Equal(0, planStats.HoardsSkipped);

		FloorPhaseController runtimeController = CreateReplayController(out SessionStatsTracker runtimeStats);
		FloorExplorationController runtime = (FloorExplorationController)RuntimeHelpers.GetUninitializedObject(typeof(FloorExplorationController));
		typeof(FloorExplorationController).GetField("<DungeonId>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(runtime, 3u);
		typeof(FloorPhaseController).GetField("_floorRuntime", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(runtimeController, runtime);
		runtimeController.RecordReplayEvent("hoard-acquired", new { });
		runtimeController.RecordReplayEvent("hoard-abandoned", new { });
		Assert.Equal(0, runtimeStats.HoardsAcquired);
		Assert.Equal(0, runtimeStats.HoardsSkipped);

		FloorPhaseController ptController = CreateReplayController(out SessionStatsTracker ptStats);
		FarmingPlan pt = new FarmingPlan(FarmingMode.DeepProgression, SaveUse.Create, 1, 1, false, false, true, true, false) { DungeonId = 4u };
		typeof(FloorPhaseController).GetField("_ctx", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(ptController, CreateReplayContext(pt));
		ptController.RecordReplayEvent("hoard-acquired", new { });
		ptController.RecordReplayEvent("hoard-abandoned", new { });
		Assert.Equal(1, ptStats.HoardsAcquired);
		Assert.Equal(1, ptStats.HoardsSkipped);
	}

	[Fact]
	public void Recovery_potions_stay_available_and_sustained_buff_is_recognized()
	{
		Assert.Equal(38944u, DungeonCatalog.EurekaOrthos.RecoveryPotionItemId);
		Assert.Equal(47102u, DungeonCatalog.PilgrimsTraverse.RecoveryPotionItemId);
		Assert.True(RecoveryPotionHelper.IsRecoveryBuffStatus(648u, 3f));
		Assert.True(RecoveryPotionHelper.IsRecoveryBuffStatus(648u, 30f));
		Assert.False(RecoveryPotionHelper.IsRecoveryBuffStatus(648u, 2.9f));
		Assert.False(RecoveryPotionHelper.IsRecoveryBuffStatus(999u, 30f));
		Assert.Equal(47701u, GenericRecoveryPotionCatalog.DefaultGenericRecoveryPotionItemId);
		Assert.Equal(47701u, new FsdSettings().GenericRecoveryPotionItemId);
	}

	[Fact]
	public void Generic_recovery_catalog_contains_eight_unique_official_ids_and_normalizes_invalid()
	{
		uint[] expectedIds = { 4551u, 4552u, 4553u, 4554u, 13637u, 23167u, 38956u, 47701u };
		string[] expectedNames = { "恢复药", "高级恢复药", "超级恢复药", "特级恢复药", "顶级恢复药", "上级恢复药", "殊级恢复药", "逸级恢复药" };
		Assert.Equal(8, GenericRecoveryPotionCatalog.Options.Count);
		Assert.Equal(expectedIds, GenericRecoveryPotionCatalog.Options.Select(option => option.ItemId).ToArray());
		Assert.Equal(expectedNames, GenericRecoveryPotionCatalog.Options.Select(option => option.Name).ToArray());
		Assert.Equal(8, GenericRecoveryPotionCatalog.Options.Select(option => option.ItemId).Distinct().Count());
		Assert.Equal(47701u, GenericRecoveryPotionCatalog.NormalizeGenericRecoveryPotionItemId(0u));
		Assert.Equal(47701u, GenericRecoveryPotionCatalog.NormalizeGenericRecoveryPotionItemId(4u));
		Assert.Equal(47701u, GenericRecoveryPotionCatalog.NormalizeGenericRecoveryPotionItemId(12345u));
		for (int i = 0; i < expectedIds.Length; i++)
		{
			Assert.Equal(expectedIds[i], GenericRecoveryPotionCatalog.NormalizeGenericRecoveryPotionItemId(expectedIds[i]));
			Assert.Equal(i, GenericRecoveryPotionCatalog.IndexOf(expectedIds[i]));
			Assert.Equal(expectedNames[i], GenericRecoveryPotionCatalog.GetOption(expectedIds[i]).Name);
		}
	}

	[Fact]
	public void Generic_recovery_settings_deserialize_compatibly_and_normalize()
	{
		Assert.Equal(47701u, new FsdSettings().GenericRecoveryPotionItemId);
		FsdSettings missing = JsonSerializer.Deserialize<FsdSettings>("{}") ?? throw new InvalidOperationException("settings deserialize failed");
		Assert.Equal(47701u, missing.GenericRecoveryPotionItemId);
		FsdSettings zero = JsonSerializer.Deserialize<FsdSettings>("{\"GenericRecoveryPotionItemId\":0}") ?? throw new InvalidOperationException("settings deserialize failed");
		Assert.Equal(47701u, zero.GenericRecoveryPotionItemId);
		FsdSettings invalid = JsonSerializer.Deserialize<FsdSettings>("{\"GenericRecoveryPotionItemId\":12345}") ?? throw new InvalidOperationException("settings deserialize failed");
		Assert.Equal(47701u, invalid.GenericRecoveryPotionItemId);
		FsdSettings selected = JsonSerializer.Deserialize<FsdSettings>("{\"GenericRecoveryPotionItemId\":4551}") ?? throw new InvalidOperationException("settings deserialize failed");
		Assert.Equal(4551u, selected.GenericRecoveryPotionItemId);
		selected.GenericRecoveryPotionItemId = 13637u;
		FsdSettingsValidator.ValidateOrThrow(selected);
		Assert.Equal(13637u, selected.GenericRecoveryPotionItemId);
		selected.GenericRecoveryPotionItemId = 0u;
		FsdSettingsValidator.ValidateOrThrow(selected);
		Assert.Equal(47701u, selected.GenericRecoveryPotionItemId);
	}
}
