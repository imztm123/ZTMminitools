#nullable enable
using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class ProgressionPauseCompatibilityTests
{
	[Fact]
	public void Legacy_checkpoint_from_older_version_passes_validation_despite_new_and_unrelated_settings()
	{
		// Simulate a v1.0.1.5 checkpoint JSON: no FixedParty on Plan, arbitrary legacy full-object SHA-256.
		string legacyJson = JsonSerializer.Serialize(new
		{
			Character = 123456789UL,
			Plan = new
			{
				Mode = (int)FarmingMode.DeepProgression,
				SaveUse = (int)SaveUse.Create,
				StartFloor = 1,
				TargetCycles = 1,
				Infinite = false,
				BandedEnabled = false,
				OpenGold = true,
				OpenSilver = true,
				OpenBronze = false,
				DungeonId = 3u
			},
			Slot = new SaveSlotSnapshot(0, Empty: false, StartFloor: 31, "30", string.Empty, Enterable: true)
			{
				RowFingerprint = new string('a', 64)
			},
			CompletedCycles = 0,
			Failures = 0,
			SettingsFingerprint = new string('f', 64)
		});

		string path = Path.Combine(Path.GetTempPath(), "ddh-legacy-pause-" + Guid.NewGuid().ToString("N") + ".json");
		File.WriteAllText(path, legacyJson);
		try
		{
			FsdEngine engine = (FsdEngine)RuntimeHelpers.GetUninitializedObject(typeof(FsdEngine));
			typeof(FsdEngine).GetField("_checkpointPath", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(engine, path);
			MethodInfo readMethod = typeof(FsdEngine).GetMethod("ReadProgressionCheckpoint", BindingFlags.Instance | BindingFlags.NonPublic)!;
			object checkpoint = readMethod.Invoke(engine, null)!;
			FarmingPlan deserializedPlan = (FarmingPlan)checkpoint.GetType().GetProperty("Plan")!.GetValue(checkpoint)!;

			// Current v1.0.2.0 settings with all newer/unrelated fields modified.
			FsdSettings current = new FsdSettings
			{
				PreferSightOverIntuition = false,
				AutoUseGenericRecoveryPotion = true,
				GenericRecoveryPotionHpThresholdPercent = 60,
				MovementSpeedEnabled = true,
				MovementSpeedIncrease = 1.50f,
				AutoSprint = true,
				AntiKnockback = true,
				NecromancerShowTrapOverlay = false,
				UseDetailedMap = true,
				Farming = new FarmingSettings
				{
					DungeonId = 3u,
					Mode = FarmingMode.DeepProgression,
					SpeedLevelingStartFloor = 21,
					HoardStartFloor = 21,
					SpeedLevelingFixedPartyEnabled = true,
					SpeedLevelingFixedPartyRole = FixedPartyRole.Member
				}
			};
			current.Farming.Preferences["DeepProgression:Create"] = new FarmingPreferences
			{
				BandedEnabled = false,
				OpenGold = true,
				OpenSilver = true,
				OpenBronze = false,
				Cycles = 1,
				Infinite = false
			};
			current.Farming.Preferences["SpeedLeveling:Create"] = new FarmingPreferences
			{
				OpenGold = true,
				OpenSilver = true,
				OpenBronze = true,
				Cycles = 99,
				Infinite = true
			};

			ProgressionPauseValidationResult result = ProgressionPauseResumePolicy.Validate(deserializedPlan, current);
			Assert.True(result.IsCompatible, result.ErrorMessage);
			Assert.Empty(result.Mismatches);
			Assert.Equal(string.Empty, result.ErrorMessage);
			Assert.Equal(64, ProgressionPauseResumePolicy.ComputeCoreFingerprint(deserializedPlan).Length);
		}
		finally
		{
			if (File.Exists(path)) File.Delete(path);
		}
	}

	[Fact]
	public void Core_setting_changes_are_blocked_with_specific_mismatch_details()
	{
		FarmingPlan pausedPlan = new FarmingPlan(
			FarmingMode.DeepProgression, SaveUse.Create, StartFloor: 1, TargetCycles: 3, Infinite: false,
			BandedEnabled: false, OpenGold: true, OpenSilver: true, OpenBronze: false)
		{
			DungeonId = 3u
		};

		// Changing dungeon + mode reports both exact fields with paused vs current labels.
		FsdSettings wrongDungeonAndMode = new FsdSettings
		{
			Farming = new FarmingSettings
			{
				DungeonId = 4u,
				Mode = FarmingMode.SpeedLeveling
			}
		};
		ProgressionPauseValidationResult r1 = ProgressionPauseResumePolicy.Validate(pausedPlan, wrongDungeonAndMode);
		Assert.False(r1.IsCompatible);
		Assert.Contains(r1.Mismatches, m => m.Contains("地宫", StringComparison.Ordinal) && m.Contains("正统优雷卡", StringComparison.Ordinal) && m.Contains("朝圣交错路", StringComparison.Ordinal));
		Assert.Contains(r1.Mismatches, m => m.Contains("探索模式", StringComparison.Ordinal) && m.Contains("死灵术士", StringComparison.Ordinal) && m.Contains("速刷练级", StringComparison.Ordinal));
		Assert.Contains("地宫", r1.ErrorMessage, StringComparison.Ordinal);
		Assert.Contains("探索模式", r1.ErrorMessage, StringComparison.Ordinal);
		Assert.Contains("清除暂停状态", r1.ErrorMessage, StringComparison.Ordinal);

		// Same dungeon and mode, but cycle count / legacy loop flags changed during DeepProgression must NOT falsely block resume.
		FsdSettings tweakedCycles = new FsdSettings
		{
			NecromancerFsdLoopInfinite = true,
			NecromancerFsdLoopCount = 9,
			NecromancerAutoOpenGoldChest = false,
			NecromancerAutoOpenSilverChest = false,
			NecromancerAutoOpenBronzeChest = true,
			Farming = new FarmingSettings
			{
				DungeonId = 3u,
				Mode = FarmingMode.DeepProgression
			}
		};
		tweakedCycles.Farming.Preferences["DeepProgression:Create"] = new FarmingPreferences
		{
			BandedEnabled = false,
			OpenGold = false,
			OpenSilver = false,
			OpenBronze = true,
			Cycles = 9,
			Infinite = true
		};
		ProgressionPauseValidationResult r2 = ProgressionPauseResumePolicy.Validate(pausedPlan, tweakedCycles);
		Assert.True(r2.IsCompatible, r2.ErrorMessage);
		Assert.Empty(r2.Mismatches);

		// Switching mode to Hoard in the same dungeon is still blocked with exact mode mismatch.
		FsdSettings wrongMode = new FsdSettings
		{
			Farming = new FarmingSettings
			{
				DungeonId = 3u,
				Mode = FarmingMode.Hoard
			}
		};
		ProgressionPauseValidationResult r3 = ProgressionPauseResumePolicy.Validate(pausedPlan, wrongMode);
		Assert.False(r3.IsCompatible);
		Assert.Contains(r3.Mismatches, m => m.Contains("探索模式", StringComparison.Ordinal) && m.Contains("死灵术士", StringComparison.Ordinal) && m.Contains("挖宝藏", StringComparison.Ordinal));
		Assert.Contains("探索模式", r3.ErrorMessage, StringComparison.Ordinal);
	}

	[Theory]
	[InlineData(1u, 11)]
	[InlineData(1u, 61)]
	[InlineData(3u, 11)]
	[InlineData(3u, 61)]
	public void Mid_climb_pause_at_higher_floorsets_keeps_plan_start_floor_consistent_and_restores_slot_floor(uint dungeonId, int pausedSlotStartFloor)
	{
		// In real climbs, Plan.StartFloor remains 1 while Slot.StartFloor advances to 11/61/...
		Assert.True(FarmingPlan.TryCreate(
			FarmingMode.DeepProgression, SaveUse.Create, 1, 1, infinite: false,
			hoard: false, gold: true, silver: true, bronze: false,
			out FarmingPlan? plan, out string error, dungeonId), error);
		FarmingPlan pausedPlan = Assert.IsType<FarmingPlan>(plan);
		SaveSlotSnapshot slot = new SaveSlotSnapshot(0, Empty: false, StartFloor: pausedSlotStartFloor, $"地下{pausedSlotStartFloor}层", "机工士", Enterable: true)
		{
			RowFingerprint = new string('9', 64)
		};

		FsdSettings current = new FsdSettings
		{
			Farming = new FarmingSettings
			{
				DungeonId = dungeonId,
				Mode = FarmingMode.DeepProgression
			}
		};
		ProgressionPauseValidationResult validation = ProgressionPauseResumePolicy.Validate(pausedPlan, current);
		Assert.True(validation.IsCompatible, validation.ErrorMessage);

		FarmingSession session = new FarmingSession(pausedPlan);
		session.RestoreCheckpoint(slot, failures: 1, character: 42UL, () => null, _ => { });
		Assert.Equal(1, session.Plan.StartFloor);
		Assert.Equal(pausedSlotStartFloor, session.NextFloor);
		Assert.Equal(0, session.OwnedSlot);
	}

	[Fact]
	public void Raw_v1_0_1_0_json_checkpoint_and_legacy_settings_deserialize_and_validate_cleanly()
	{
		// Exact raw JSON format written by v1.0.1.0 / v1.0.1.3 (no FixedParty, old full-config SHA-256).
		const string rawLegacyCheckpointJson = """
		{
		  "Character": 18014449510696351,
		  "Plan": {
		    "Mode": 3,
		    "SaveUse": 0,
		    "StartFloor": 1,
		    "TargetCycles": 1,
		    "Infinite": false,
		    "BandedEnabled": false,
		    "OpenGold": true,
		    "OpenSilver": true,
		    "OpenBronze": false,
		    "DisplayName": "\u6B7B\u7075\u672F\u58EB",
		    "DungeonId": 3,
		    "IsEurekaOrthos": true,
		    "MaxFloor": 100,
		    "TerminalEntryFloor": 91,
		    "StopAfterFloor": null,
		    "HoldOnFailure": false,
		    "HoldAfterClear": false,
		    "StopsForTerminalReview": false,
		    "ReusesSave": false,
		    "ShowsDetailedMap": false,
		    "CycleUnit": "\u767B\u9876\u6B21\u6570"
		  },
		  "Slot": {
		    "Index": 0,
		    "Empty": false,
		    "StartFloor": 61,
		    "Progress": "\u5730\u4E0B61\u5C42",
		    "Identity": "\u767D\u9B54\u6CD5\u5E08",
		    "Enterable": true,
		    "RowFingerprint": "432EB6B2C25A0234748585DB41BD990236334ACC8B939BCF98A7EFD309F44886"
		  },
		  "CompletedCycles": 0,
		  "Failures": 1,
		  "SettingsFingerprint": "2AC3689A214F97B6A409263355484F148139267BEACE674B8CBEAEC39DA2DCB9",
		  "InvalidSourceReason": null
		}
		""";

		// Raw legacy FsdSettings JSON missing SpeedLevelingStartFloor, HoardStartFloor,
		// SpeedLevelingFixedPartyEnabled, SpeedLevelingFixedPartyRole, AutoUseGenericRecoveryPotion, etc.
		const string rawLegacySettingsJson = """
		{
		  "Farming": {
		    "DungeonId": 3,
		    "Mode": 3,
		    "Preferences": {}
		  },
		  "NecromancerFsdLoopInfinite": true,
		  "NecromancerFsdLoopCount": 5,
		  "NecromancerAutoOpenGoldChest": false,
		  "NecromancerAutoOpenSilverChest": false,
		  "NecromancerAutoOpenBronzeChest": true
		}
		""";

		string path = Path.Combine(Path.GetTempPath(), "ddh-raw-legacy-" + Guid.NewGuid().ToString("N") + ".json");
		File.WriteAllText(path, rawLegacyCheckpointJson);
		try
		{
			FsdEngine engine = (FsdEngine)RuntimeHelpers.GetUninitializedObject(typeof(FsdEngine));
			typeof(FsdEngine).GetField("_checkpointPath", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(engine, path);
			MethodInfo readMethod = typeof(FsdEngine).GetMethod("ReadProgressionCheckpoint", BindingFlags.Instance | BindingFlags.NonPublic)!;
			object checkpoint = readMethod.Invoke(engine, null)!;
			FarmingPlan plan = (FarmingPlan)checkpoint.GetType().GetProperty("Plan")!.GetValue(checkpoint)!;
			SaveSlotSnapshot slot = (SaveSlotSnapshot)checkpoint.GetType().GetProperty("Slot")!.GetValue(checkpoint)!;

			Assert.Equal(3u, plan.DungeonId);
			Assert.Equal(FarmingMode.DeepProgression, plan.Mode);
			Assert.Equal(1, plan.StartFloor);
			Assert.Equal(FixedPartyOptions.Disabled, plan.FixedParty);
			Assert.Equal(61, slot.StartFloor);

			FsdSettings legacySettings = JsonSerializer.Deserialize<FsdSettings>(rawLegacySettingsJson)!;
			ProgressionPauseValidationResult result = ProgressionPauseResumePolicy.Validate(plan, legacySettings);
			Assert.True(result.IsCompatible, result.ErrorMessage);
		}
		finally
		{
			if (File.Exists(path)) File.Delete(path);
		}
	}

	[Fact]
	public void Discarding_local_pause_checkpoint_clears_file_memory_and_errors_without_touching_game_saves()
	{
		string path = Path.Combine(Path.GetTempPath(), "ddh-discard-pause-" + Guid.NewGuid().ToString("N") + ".json");
		string tmpPath = path + ".tmp";
		File.WriteAllText(path, "{\"legacy\":true}");
		File.WriteAllText(tmpPath, "{\"tmp\":true}");
		try
		{
			FsdEngine engine = (FsdEngine)RuntimeHelpers.GetUninitializedObject(typeof(FsdEngine));
			FieldInfo checkpointPathField = typeof(FsdEngine).GetField("_checkpointPath", BindingFlags.Instance | BindingFlags.NonPublic)!;
			FieldInfo checkpointField = typeof(FsdEngine).GetField("_checkpoint", BindingFlags.Instance | BindingFlags.NonPublic)!;
			FieldInfo checkpointIssueField = typeof(FsdEngine).GetField("_checkpointIssue", BindingFlags.Instance | BindingFlags.NonPublic)!;
			FieldInfo farmingErrorField = typeof(FsdEngine).GetField("_farmingError", BindingFlags.Instance | BindingFlags.NonPublic)!;
			PropertyInfo lockedProp = typeof(FsdEngine).GetProperty("ProgressionPauseLocked", BindingFlags.Instance | BindingFlags.NonPublic)!;

			// Construct a real ProgressionCheckpoint instance via reflection.
			Type checkpointType = typeof(FsdEngine).GetNestedType("ProgressionCheckpoint", BindingFlags.NonPublic)!;
			FarmingPlan plan = new FarmingPlan(FarmingMode.DeepProgression, SaveUse.Create, 1, 1, false, false, true, true, false) { DungeonId = 3u };
			SaveSlotSnapshot slot = new SaveSlotSnapshot(0, false, 31, "30", string.Empty, true) { RowFingerprint = new string('b', 64) };
			object fakeCheckpoint = Activator.CreateInstance(checkpointType, 1UL, plan, slot, 0, 0, new string('e', 64), null)!;

			checkpointPathField.SetValue(engine, path);
			checkpointField.SetValue(engine, fakeCheckpoint);
			checkpointIssueField.SetValue(engine, ValueTuple.Create("旧暂停记录失效", true));
			farmingErrorField.SetValue(engine, "探索设定与暂停时不同");
			Assert.True((bool)lockedProp.GetValue(engine)!);

			FsdControlResult res = engine.DiscardProgressionPauseCheckpoint();
			Assert.True(res.Ok, res.Error);
			Assert.False(File.Exists(path));
			Assert.False(File.Exists(tmpPath));
			Assert.Null(checkpointField.GetValue(engine));
			Assert.Null(checkpointIssueField.GetValue(engine));
			Assert.Null(farmingErrorField.GetValue(engine));
			Assert.False((bool)lockedProp.GetValue(engine)!);
		}
		finally
		{
			if (File.Exists(path)) File.Delete(path);
			if (File.Exists(tmpPath)) File.Delete(tmpPath);
		}
	}
}
