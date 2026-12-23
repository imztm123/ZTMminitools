// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System.Collections.Generic;
using System.Text.Json;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class Batch7AeAssist4RotationTests
{
	[Fact]
	public void Legacy_rotation_provider_values_do_not_shift_after_ae_assist4()
	{
		FsdSettings custom = JsonSerializer.Deserialize<FsdSettings>("{\"Rotation\":{\"Provider\":4}}") ?? throw new System.InvalidOperationException("settings deserialize failed");
		FsdSettings inh3 = JsonSerializer.Deserialize<FsdSettings>("{\"Rotation\":{\"Provider\":5}}") ?? throw new System.InvalidOperationException("settings deserialize failed");
		FsdSettings ae = JsonSerializer.Deserialize<FsdSettings>("{\"Rotation\":{\"Provider\":6}}") ?? throw new System.InvalidOperationException("settings deserialize failed");

		Assert.Equal(FsdRotationProvider.Custom, custom.Rotation.Provider);
		Assert.Equal(FsdRotationProvider.InsertNameHere3, inh3.Rotation.Provider);
		Assert.Equal(FsdRotationProvider.AEAssist4, ae.Rotation.Provider);
		Assert.Equal(4, (int)FsdRotationProvider.Custom);
		Assert.Equal(5, (int)FsdRotationProvider.InsertNameHere3);
		Assert.Equal(6, (int)FsdRotationProvider.AEAssist4);
	}

	[Fact]
	public void Ae_assist4_exposes_start_and_stop_commands_without_changing_other_providers()
	{
		Assert.Equal("/ae start", FsdEngine.GetBuiltInRotationCommand(FsdRotationProvider.AEAssist4, enabled: true));
		Assert.Equal("/ae stop", FsdEngine.GetBuiltInRotationCommand(FsdRotationProvider.AEAssist4, enabled: false));
		Assert.Equal("/wrath auto on", FsdEngine.GetBuiltInRotationCommand(FsdRotationProvider.WrathCombo, enabled: true));
		Assert.Equal("/inh3 off", FsdEngine.GetBuiltInRotationCommand(FsdRotationProvider.InsertNameHere3, enabled: false));
		Assert.Null(FsdEngine.GetBuiltInRotationCommand(FsdRotationProvider.Custom, enabled: true));
	}

	[Fact]
	public void Ae_assist4_rotation_control_does_not_resend_commands_every_tick()
	{
		List<(FsdRotationProvider Provider, bool Enabled, string Command)> calls = new List<(FsdRotationProvider, bool, string)>();
		FsdRotationController controller = new FsdRotationController(
			provider => FsdRotationState.Off,
			(provider, enabled, command) =>
			{
				calls.Add((provider, enabled, command));
				return true;
			});
		FsdRotationSettings settings = new FsdRotationSettings { Provider = FsdRotationProvider.AEAssist4 };
		DeepDungeonStateSnapshot state = new DeepDungeonStateSnapshot(
			IsValid: true,
			IsInDeepDungeonTerritory: true,
			IsInDuty: true,
			DungeonId: 4u,
			Floor: 1,
			FloorKind: DeepDungeonFloorKind.Mob,
			IsTransitioning: false,
			Revision: 1L);

		controller.Update(true, FarmingMode.Hoard, in state, false, settings);
		controller.Update(true, FarmingMode.Hoard, in state, false, settings);
		Assert.Single(calls);
		Assert.Equal(FsdRotationProvider.AEAssist4, calls[0].Provider);
		Assert.True(calls[0].Enabled);

		controller.Update(true, FarmingMode.Hoard, in state, false, settings, suppressOutput: true);
		controller.Update(true, FarmingMode.Hoard, in state, false, settings, suppressOutput: true);
		Assert.Equal(2, calls.Count);
		Assert.Equal(FsdRotationProvider.AEAssist4, calls[1].Provider);
		Assert.False(calls[1].Enabled);
	}

	[Fact]
	public void Ae_assist4_internal_name_recognition_is_exact_and_case_insensitive()
	{
		Assert.True(FsdEngine.MatchesRotationProvider(FsdRotationProvider.AEAssist4, "AEAssist4"));
		Assert.True(FsdEngine.MatchesRotationProvider(FsdRotationProvider.AEAssist4, "aeassist4"));
		Assert.False(FsdEngine.MatchesRotationProvider(FsdRotationProvider.AEAssist4, "AEAssist"));
		Assert.False(FsdEngine.MatchesRotationProvider(FsdRotationProvider.AEAssist4, "AEAssist4X"));
		Assert.True(FsdEngine.MatchesRotationProvider(FsdRotationProvider.RotationSolverReborn, "RotationSolverReborn"));
		Assert.False(FsdEngine.MatchesRotationProvider(FsdRotationProvider.Custom, "AEAssist4"));
	}

	[Fact]
	public void Ae_assist4_is_inserted_before_custom_in_the_provider_options()
	{
		Assert.Equal(
			new[]
			{
				FsdRotationProvider.RotationSolverReborn,
				FsdRotationProvider.WrathCombo,
				FsdRotationProvider.PromeRotation,
				FsdRotationProvider.InsertNameHere3,
				FsdRotationProvider.AEAssist4,
				FsdRotationProvider.Custom
			},
			FsdEngine.RotationProviderOptions);
	}
}
