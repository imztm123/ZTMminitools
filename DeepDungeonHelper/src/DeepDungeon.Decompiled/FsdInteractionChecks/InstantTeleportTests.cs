#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Numerics;
using System.Text.Json;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

[Collection("Language")]
public sealed class InstantTeleportTests
{
	[Fact]
	public void Fresh_and_missing_keys_stay_off_and_both_saved_values_are_preserved()
	{
		Assert.False(new FsdSettings().InstantTeleportEnabled);
		var old = JsonSerializer.Deserialize<FsdSettings>("{}")!;
		Assert.False(old.InstantTeleportEnabled);
		var on = JsonSerializer.Deserialize<FsdSettings>("{\"InstantTeleportEnabled\":true}")!;
		Assert.True(on.InstantTeleportEnabled);
		var off = JsonSerializer.Deserialize<FsdSettings>("{\"InstantTeleportEnabled\":false}")!;
		Assert.False(off.InstantTeleportEnabled);
		var restored = JsonSerializer.Deserialize<FsdSettings>(JsonSerializer.Serialize(off))!;
		Assert.False(restored.InstantTeleportEnabled);
		restored.InstantTeleportEnabled = true;
		Assert.True(JsonSerializer.Deserialize<FsdSettings>(JsonSerializer.Serialize(restored))!.InstantTeleportEnabled);
	}

	[Fact]
	public void Setting_is_global_and_not_forked_by_separate_movement()
	{
		var settings = new FsdSettings { SeparateMovement = true, InstantTeleportEnabled = false };
		for (uint dungeon = 1; dungeon <= 4; dungeon++)
		{
			var movement = settings.MovementFor(dungeon);
			Assert.NotSame(settings, movement);
			movement.AutoSprint = true;
		}
		Assert.False(settings.InstantTeleportEnabled);
		Assert.NotNull(typeof(FsdSettings).GetProperty(nameof(FsdSettings.InstantTeleportEnabled)));
		Assert.Null(typeof(MovementOptions).GetProperty(nameof(FsdSettings.InstantTeleportEnabled)));
		settings.InstantTeleportEnabled = true;
		for (uint dungeon = 1; dungeon <= 4; dungeon++)
			Assert.True(settings.MovementFor(dungeon).AutoSprint);
		Assert.True(settings.InstantTeleportEnabled);
	}

	[Fact]
	public void Disabled_feature_is_a_pure_pass_through()
	{
		var session = new InstantTeleportSession();
		Assert.Equal(InstantTeleportCommandDisposition.PassThrough,
			session.ObserveCommand(InstantTeleportPolicy.TeleportCommand, enabled: false, playerAvailable: true, transitioning: false, 100));
		Assert.False(session.Active);
		Assert.False(InstantTeleportPolicy.ShouldSuppressPositionUpdate(session.Active, false, 123, 123));
		Assert.False(InstantTeleportPolicy.ShouldSuppressTransientAction(session.Active, 1, 5));
		Assert.Equal(0, session.Epoch);
	}

	[Fact]
	public void Manual_and_automatic_entrance_teleports_share_one_intercept_gate()
	{
		// A player clicking the aetheryte UI and EntranceTravel.SendTeleport()
		// both lead to GameMain.ExecuteCommand(Teleport). The same gate handles
		// either origin and only one continuation may be armed.
		var session = new InstantTeleportSession();
		Assert.Equal(InstantTeleportCommandDisposition.Intercept,
			session.ObserveCommand(InstantTeleportPolicy.TeleportCommand, true, true, false, 100));
		int epoch = session.Epoch;
		Assert.True(session.IsCurrent(epoch));
		Assert.True(session.Active);
		Assert.Equal(InstantTeleportCommandDisposition.SuppressDuplicate,
			session.ObserveCommand(InstantTeleportPolicy.TeleportCommand, true, true, false, 150));
		Assert.Equal(epoch, session.Epoch);
		Assert.True(session.IsCurrent(epoch));
	}

	[Fact]
	public void Friend_house_teleport_is_also_guarded()
	{
		var session = new InstantTeleportSession();
		Assert.Equal(InstantTeleportCommandDisposition.Intercept,
			session.ObserveCommand(InstantTeleportPolicy.TeleportToFriendHouseCommand, true, true, false, 1));
		Assert.True(session.Active);
		Assert.Equal(InstantTeleportCommandDisposition.PassThrough,
			session.ObserveCommand(InstantTeleportPolicy.CancelTeleportCommand, true, true, false, 2));
		Assert.False(session.Active);
	}

	[Fact]
	public void Cancel_command_releases_state_and_is_not_swallowed()
	{
		var session = new InstantTeleportSession();
		_ = session.ObserveCommand(InstantTeleportPolicy.TeleportCommand, true, true, false, 10);
		Assert.True(session.Active);
		Assert.Equal(InstantTeleportCommandDisposition.PassThrough,
			session.ObserveCommand(InstantTeleportPolicy.CancelTeleportCommand, true, true, false, 20));
		Assert.False(session.Active);
	}

	[Fact]
	public void StartTerritoryTransport_releases_state_after_success()
	{
		var session = new InstantTeleportSession();
		_ = session.ObserveCommand(InstantTeleportPolicy.TeleportCommand, true, true, false, 10);
		Assert.Equal(InstantTeleportCommandDisposition.PassThrough,
			session.ObserveCommand(InstantTeleportPolicy.StartTerritoryTransportCommand, true, true, false, 20));
		Assert.False(session.Active);
	}

	[Fact]
	public void Refusal_logs_and_transition_clear_only_their_attempt()
	{
		var session = new InstantTeleportSession();
		_ = session.ObserveCommand(InstantTeleportPolicy.TeleportCommand, true, true, false, 10);
		Assert.False(session.ObserveLogMessage(7222));
		Assert.True(session.Active);
		Assert.True(session.ObserveLogMessage(4000));
		Assert.False(session.Active);

		_ = session.ObserveCommand(InstantTeleportPolicy.TeleportCommand, true, true, false, 30);
		Assert.True(session.ObserveState(40, transitioning: true, territoryChanged: false));
		Assert.False(session.Active);
		_ = session.ObserveCommand(InstantTeleportPolicy.TeleportCommand, true, true, false, 50);
		Assert.True(session.ObserveState(60, transitioning: false, territoryChanged: true));
		Assert.False(session.Active);
	}

	[Theory]
	[InlineData(4000u)]
	[InlineData(1661u)]
	[InlineData(1666u)]
	[InlineData(1672u)]
	public void Aetheryte_failure_log_ids_are_recognized(uint id)
	{
		Assert.True(InstantTeleportPolicy.IsTeleportFailureLog(id));
		var session = new InstantTeleportSession();
		_ = session.ObserveCommand(InstantTeleportPolicy.TeleportCommand, true, true, false, 1);
		Assert.True(session.ObserveLogMessage(id));
		Assert.False(session.Active);
	}

	[Fact]
	public void Unrelated_log_ids_do_not_clear_state()
	{
		Assert.False(InstantTeleportPolicy.IsTeleportFailureLog(1660));
		Assert.False(InstantTeleportPolicy.IsTeleportFailureLog(1673));
		var session = new InstantTeleportSession();
		_ = session.ObserveCommand(InstantTeleportPolicy.TeleportCommand, true, true, false, 1);
		Assert.False(session.ObserveLogMessage(7256));
		Assert.True(session.Active);
	}

	[Fact]
	public void Rejected_continuation_releases_state_but_success_does_not()
	{
		var session = new InstantTeleportSession();
		_ = session.ObserveCommand(InstantTeleportPolicy.TeleportCommand, true, true, false, 1);
		Assert.False(session.ObserveCommandResult(accepted: true));
		Assert.True(session.Active);
		Assert.True(session.ObserveCommandResult(accepted: false));
		Assert.False(session.Active);
	}

	[Fact]
	public void Timeout_is_bounded_and_a_new_attempt_gets_a_new_epoch()
	{
		var session = new InstantTeleportSession();
		_ = session.ObserveCommand(InstantTeleportPolicy.TeleportCommand, true, true, false, 100);
		int first = session.Epoch;
		Assert.False(session.ObserveState(100 + InstantTeleportSession.RequestTimeoutMs - 1, false, false));
		Assert.True(session.Active);
		Assert.True(session.ObserveState(100 + InstantTeleportSession.RequestTimeoutMs, false, false));
		Assert.False(session.Active);
		Assert.False(session.IsCurrent(first));
		Assert.Equal(InstantTeleportCommandDisposition.Intercept,
			session.ObserveCommand(InstantTeleportPolicy.TeleportCommand, true, true, false, 9000));
		Assert.NotEqual(first, session.Epoch);
		Assert.False(session.IsCurrent(first));
		Assert.True(session.IsCurrent(session.Epoch));
	}

	[Fact]
	public void Reload_resets_session_and_invalidates_old_continuation()
	{
		var session = new InstantTeleportSession();
		_ = session.ObserveCommand(InstantTeleportPolicy.TeleportCommand, true, true, false, 1);
		int oldEpoch = session.Epoch;
		Assert.True(session.IsCurrent(oldEpoch));
		session.Reset();
		Assert.False(session.Active);
		Assert.False(session.IsCurrent(oldEpoch));
		Assert.Equal(oldEpoch + 1, session.Epoch);
		Assert.Equal(InstantTeleportCommandDisposition.Intercept,
			session.ObserveCommand(InstantTeleportPolicy.TeleportCommand, true, true, false, 2));
		Assert.True(session.IsCurrent(session.Epoch));
	}

	[Fact]
	public void Transitioning_or_missing_player_does_not_intercept()
	{
		var session = new InstantTeleportSession();
		Assert.Equal(InstantTeleportCommandDisposition.PassThrough,
			session.ObserveCommand(InstantTeleportPolicy.TeleportCommand, true, true, transitioning: true, 1));
		Assert.Equal(InstantTeleportCommandDisposition.PassThrough,
			session.ObserveCommand(InstantTeleportPolicy.TeleportCommand, true, playerAvailable: false, false, 2));
		Assert.False(session.Active);
	}

	[Fact]
	public void Suppression_only_covers_the_transient_action_and_position_update()
	{
		Assert.True(InstantTeleportPolicy.ShouldSuppressTransientAction(true, 1, 5));
		Assert.False(InstantTeleportPolicy.ShouldSuppressTransientAction(false, 1, 5));
		Assert.False(InstantTeleportPolicy.ShouldSuppressTransientAction(true, 1, 4));
		Assert.False(InstantTeleportPolicy.ShouldSuppressTransientAction(true, 5, 5));
		Assert.True(InstantTeleportPolicy.ShouldSuppressPositionUpdate(true, false, 345, 345));
		Assert.False(InstantTeleportPolicy.ShouldSuppressPositionUpdate(true, true, 345, 345));
		Assert.False(InstantTeleportPolicy.ShouldSuppressPositionUpdate(true, false, 346, 345));
		Assert.False(InstantTeleportPolicy.ShouldSuppressPositionUpdate(false, false, 345, 345));
	}

	[Fact]
	public void Position_update_packet_layout_and_invalid_inputs()
	{
		byte[] packet = InstantTeleportPolicy.BuildPositionUpdatePacket(0x1234, 1.5f, new Vector3(10f, -20f, 30f), 0x00020000);
		Assert.Equal(InstantTeleportPolicy.PositionUpdatePacketSize, packet.Length);
		Assert.Equal(0x1234, BinaryPrimitives.ReadInt32LittleEndian(packet.AsSpan(0, 4)));
		Assert.Equal((uint)InstantTeleportPolicy.PositionUpdatePayloadLength, BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(8, 4)));
		Assert.Equal(1.5f, BinaryPrimitives.ReadSingleLittleEndian(packet.AsSpan(32, 4)));
		Assert.Equal(0x00020000u, BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(36, 4)));
		Assert.Equal(10f, BinaryPrimitives.ReadSingleLittleEndian(packet.AsSpan(40, 4)));
		Assert.Equal(-20f, BinaryPrimitives.ReadSingleLittleEndian(packet.AsSpan(44, 4)));
		Assert.Equal(30f, BinaryPrimitives.ReadSingleLittleEndian(packet.AsSpan(48, 4)));
		Assert.Empty(InstantTeleportPolicy.BuildPositionUpdatePacket(0, 0f, Vector3.Zero));
		Assert.Empty(InstantTeleportPolicy.BuildPositionUpdatePacket(123, float.NaN, Vector3.Zero));
		Assert.Empty(InstantTeleportPolicy.BuildPositionUpdatePacket(123, 0f, new Vector3(float.NaN, 0f, 0f)));
		byte[] normal = InstantTeleportPolicy.BuildPositionUpdatePacket(123, 0f, Vector3.Zero, 0x00030001);
		Assert.Equal(0x00030000u, BinaryPrimitives.ReadUInt32LittleEndian(normal.AsSpan(36, 4)));
	}

	[Fact]
	public void New_setting_is_searchable_under_movement_in_all_languages()
	{
		Assert.True(DeepDungeon.Fsd.Dalamud.FsdEngine.SearchContains("即刻传送", "移动辅助"));
		Assert.True(DeepDungeon.Fsd.Dalamud.FsdEngine.SearchContains("即刻傳送", "移动辅助"));
		Assert.True(DeepDungeon.Fsd.Dalamud.FsdEngine.SearchContains("instant teleport", "移动辅助"));
		Assert.True(DeepDungeon.Fsd.Dalamud.FsdEngine.SearchContains("免读条", "移动辅助"));
	}
}
