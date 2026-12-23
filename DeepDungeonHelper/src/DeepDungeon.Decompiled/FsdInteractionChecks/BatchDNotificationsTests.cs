// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
#nullable enable
using System;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Runtime;
using NewFolder3;
using Xunit;

namespace FsdInteractionChecks;

public sealed class BatchDNotificationsTests
{
	[Fact]
	public void Notification_defaults_are_locked()
	{
		FsdNotificationSettings settings = new FsdNotificationSettings();
		Assert.False(settings.PlaySound);
		Assert.False(settings.FlashTaskbarInBackground);
		Assert.True(settings.NotifyOnErrorStop);
		Assert.True(settings.NotifyOnAllLoopsCompleted);
		Assert.False(settings.NotifyOnPlayerDeath);
	}

	[Fact]
	public void Double_off_makes_no_adapter_calls_and_channels_are_independent()
	{
		FsdNotificationSettings settings = new FsdNotificationSettings();
		FakeSoundPlayer sound = new FakeSoundPlayer();
		FakeWindowFlasher flash = new FakeWindowFlasher();
		RunNotificationController controller = new RunNotificationController(settings, sound, flash);
		controller.NotifyStop(RunNotificationKind.ErrorStopped, 1L);
		Assert.Equal(0, sound.Calls);
		Assert.Equal(0, flash.Calls);

		settings.PlaySound = true;
		controller.NotifyStop(RunNotificationKind.ErrorStopped, 2L);
		Assert.Equal(1, sound.Calls);
		Assert.Equal(1u, sound.LastSoundId);
		Assert.Equal(0, flash.Calls);

		settings.PlaySound = false;
		settings.FlashTaskbarInBackground = true;
		controller.NotifyStop(RunNotificationKind.ErrorStopped, 3L);
		Assert.Equal(1, sound.Calls);
		Assert.Equal(1, flash.Calls);

		settings.PlaySound = true;
		controller.NotifyStop(RunNotificationKind.ErrorStopped, 4L);
		Assert.Equal(2, sound.Calls);
		Assert.Equal(2, flash.Calls);
	}

	[Fact]
	public void One_channel_exception_does_not_break_the_other()
	{
		FsdNotificationSettings settings = new FsdNotificationSettings
		{
			PlaySound = true,
			FlashTaskbarInBackground = true
		};
		FakeSoundPlayer sound = new FakeSoundPlayer { Throw = new InvalidOperationException("sound fail") };
		FakeWindowFlasher flash = new FakeWindowFlasher();
		RunNotificationController controller = new RunNotificationController(settings, sound, flash);
		controller.NotifyStop(RunNotificationKind.ErrorStopped, 1L);
		Assert.Equal(1, sound.Calls);
		Assert.Equal(1, flash.Calls);

		sound.Throw = null;
		flash.Throw = new InvalidOperationException("flash fail");
		controller.NotifyStop(RunNotificationKind.AllLoopsCompleted, 2L);
		Assert.Equal(2, sound.Calls);
		Assert.Equal(2, flash.Calls);
	}

	[Fact]
	public void Test_buttons_bypass_channel_switches_but_dispose_is_safe()
	{
		FsdNotificationSettings settings = new FsdNotificationSettings();
		FakeSoundPlayer sound = new FakeSoundPlayer();
		FakeWindowFlasher flash = new FakeWindowFlasher();
		RunNotificationController controller = new RunNotificationController(settings, sound, flash);
		Assert.True(controller.TestSound(out string message));
		Assert.Contains("已播放", message);
		Assert.Contains("已触发", controller.TestFlash());
		Assert.Equal(1, sound.Calls);
		Assert.Equal(1, flash.Calls);

		controller.Dispose();
		Assert.False(controller.TestSound(out string disposedMessage));
		Assert.Contains("卸载", disposedMessage);
		controller.NotifyStop(RunNotificationKind.ErrorStopped, 3L);
		controller.NotifyPlayerDeath(3L, 4L);
		Assert.Equal(1, sound.Calls);
		Assert.Equal(1, flash.Calls);
	}

	[Fact]
	public void Win32_flasher_validates_own_process_handle_and_foreground_before_flash()
	{
		int flashes = 0;
		Win32WindowFlasher background = new Win32WindowFlasher(
			processId: 100u,
			getForegroundWindow: () => (IntPtr)200,
			getWindowProcessId: hwnd => hwnd == (IntPtr)100 ? 100u : 200u,
			isWindow: _ => true,
			isWindowVisible: _ => true,
			findOwnWindow: () => (IntPtr)100,
			flash: hwnd => flashes++);
		Assert.True(background.TryFlash(out string status));
		Assert.Contains("已触发", status);
		Assert.Equal(1, flashes);

		flashes = 0;
		Win32WindowFlasher foreground = new Win32WindowFlasher(
			processId: 100u,
			getForegroundWindow: () => (IntPtr)200,
			getWindowProcessId: _ => 100u,
			isWindow: _ => true,
			isWindowVisible: _ => true,
			findOwnWindow: () => (IntPtr)100,
			flash: hwnd => flashes++);
		Assert.False(foreground.TryFlash(out string foregroundStatus));
		Assert.Contains("前台", foregroundStatus);
		Assert.Equal(0, flashes);

		Win32WindowFlasher zero = new Win32WindowFlasher(
			processId: 100u,
			getForegroundWindow: () => IntPtr.Zero,
			getWindowProcessId: _ => 100u,
			isWindow: _ => true,
			isWindowVisible: _ => true,
			findOwnWindow: () => (IntPtr)100,
			flash: hwnd => flashes++);
		Assert.False(zero.TryFlash(out string zeroStatus));
		Assert.Contains("无法确认", zeroStatus);

		Win32WindowFlasher invalid = new Win32WindowFlasher(
			processId: 100u,
			getForegroundWindow: () => (IntPtr)200,
			getWindowProcessId: hwnd => hwnd == (IntPtr)100 ? 100u : 200u,
			isWindow: hwnd => hwnd != (IntPtr)200,
			isWindowVisible: _ => true,
			findOwnWindow: () => (IntPtr)100,
			flash: hwnd => flashes++);
		Assert.False(invalid.TryFlash(out string invalidStatus));
		Assert.Contains("无效", invalidStatus);

		Win32WindowFlasher otherProcess = new Win32WindowFlasher(
			processId: 100u,
			getForegroundWindow: () => (IntPtr)200,
			getWindowProcessId: _ => 999u,
			isWindow: _ => true,
			isWindowVisible: _ => true,
			findOwnWindow: () => (IntPtr)100,
			flash: hwnd => flashes++);
		Assert.False(otherProcess.TryFlash(out string otherStatus));
		Assert.Contains("不属于当前进程", otherStatus);
		Assert.Equal(0, flashes);
	}

	[Fact]
	public void Foreground_skip_still_allows_sound_channel()
	{
		FsdNotificationSettings settings = new FsdNotificationSettings
		{
			PlaySound = true,
			FlashTaskbarInBackground = true
		};
		FakeSoundPlayer sound = new FakeSoundPlayer();
		FakeWindowFlasher flash = new FakeWindowFlasher
		{
			Succeed = false,
			Status = "当前游戏位于前台，已跳过闪烁"
		};
		RunNotificationController controller = new RunNotificationController(settings, sound, flash);
		controller.NotifyStop(RunNotificationKind.ErrorStopped, 1L);
		Assert.Equal(1, sound.Calls);
		Assert.Equal(1, flash.Calls);
	}

	[Fact]
	public void Stop_classification_keeps_intermediate_and_silent_cases_silent_and_distinguishes_completion()
	{
		Assert.Equal(RunNotificationKind.None, RunNotificationPolicy.ClassifyStop("fsd-loop-complete", "UpdateFsdMode", false, false, false, false));
		Assert.Equal(RunNotificationKind.None, RunNotificationPolicy.ClassifyStop("requested", "UpdateFsdMode", false, false, false, false));
		Assert.Equal(RunNotificationKind.None, RunNotificationPolicy.ClassifyStop("requested", "StopDeepDungeonFsd", true, true, false, false));
		Assert.Equal(RunNotificationKind.None, RunNotificationPolicy.ClassifyStop("requested", "StopFullSelfDelving", true, true, false, false));
		Assert.Equal(RunNotificationKind.None, RunNotificationPolicy.ClassifyStop("requested", "Dispose", true, true, false, false));
		Assert.Equal(RunNotificationKind.None, RunNotificationPolicy.ClassifyStop("requested", "StartFsd", false, false, false, false));
		Assert.Equal(RunNotificationKind.ErrorStopped, RunNotificationPolicy.ClassifyStop("start-exception", "StartFsd", false, false, false, false));
		Assert.Equal(RunNotificationKind.AllLoopsCompleted, RunNotificationPolicy.ClassifyStop("fsd-final-loop-complete", "UpdateFsdMode", false, false, false, false));
		Assert.Equal(RunNotificationKind.None, RunNotificationPolicy.ClassifyStop("fsd-final-loop-complete", "UpdateFsdMode", false, false, true, false));
		Assert.Equal(RunNotificationKind.ErrorStopped, RunNotificationPolicy.ClassifyStop("fsd-final-loop-complete", "UpdateFsdMode", false, false, false, true));
		Assert.Equal(RunNotificationKind.AllLoopsCompleted, RunNotificationPolicy.ClassifyStop("terminal-reward-confirmed", "UpdateFsdMode", false, false, false, false));
		Assert.Equal(RunNotificationKind.None, RunNotificationPolicy.ClassifyStop("terminal-reward-confirmed", "UpdateFsdMode", false, false, true, false));
		foreach (string reason in new[] { "rotation-control-failure", "update-exception", "start-exception", "duty-observation-incompatible" })
		{
			Assert.Equal(RunNotificationKind.ErrorStopped, RunNotificationPolicy.ClassifyStop(reason, "UpdateFsdMode", false, false, false, false));
		}
		Assert.Equal(RunNotificationKind.ErrorStopped, RunNotificationPolicy.ClassifyStop("requested", "UpdateFsdMode", true, false, false, false));
	}

	[Fact]
	public void Same_session_error_is_spaced_by_event_identity_and_new_sessions_are_independent()
	{
		FsdNotificationSettings settings = new FsdNotificationSettings { PlaySound = true };
		FakeSoundPlayer sound = new FakeSoundPlayer();
		FakeWindowFlasher flash = new FakeWindowFlasher();
		RunNotificationController controller = new RunNotificationController(settings, sound, flash);
		controller.NotifyStop(RunNotificationKind.ErrorStopped, 1L);
		controller.NotifyStop(RunNotificationKind.ErrorStopped, 1L);
		Assert.Equal(1, sound.Calls);
		controller.NotifyStop(RunNotificationKind.ErrorStopped, 2L);
		Assert.Equal(2, sound.Calls);
		controller.NotifyStop(RunNotificationKind.AllLoopsCompleted, 2L);
		Assert.Equal(3, sound.Calls);
	}

	[Fact]
	public void Player_death_edge_handles_confirmation_continuous_death_and_revival()
	{
		FsdPlayerDeathEdge edge = new FsdPlayerDeathEdge();
		Assert.False(edge.Observe(isDead: true));
		Assert.False(edge.Observe(isDead: false));
		Assert.True(edge.Observe(isDead: true));
		Assert.False(edge.Observe(isDead: true));
		Assert.False(edge.Observe(isDead: false));
		Assert.True(edge.Observe(isDead: true));
		Assert.False(edge.Observe(isDead: true));
	}

	[Fact]
	public void Death_and_fatal_stop_only_alert_once_but_disabled_death_does_not_consume_error()
	{
		FsdNotificationSettings settings = new FsdNotificationSettings
		{
			PlaySound = true,
			NotifyOnPlayerDeath = true,
			NotifyOnErrorStop = true
		};
		FakeSoundPlayer sound = new FakeSoundPlayer();
		FakeWindowFlasher flash = new FakeWindowFlasher();
		RunNotificationController controller = new RunNotificationController(settings, sound, flash);
		controller.NotifyPlayerDeath(1L, 1L);
		Assert.Equal(1, sound.Calls);
		controller.NotifyPlayerDeath(1L, 1L);
		Assert.Equal(1, sound.Calls);
		controller.NotifyStop(RunNotificationKind.ErrorStopped, 1L);
		Assert.Equal(1, sound.Calls);
		controller.NotifyStop(RunNotificationKind.ErrorStopped, 1L);
		Assert.Equal(1, sound.Calls);

		FsdNotificationSettings deathOff = new FsdNotificationSettings
		{
			PlaySound = true,
			NotifyOnPlayerDeath = false,
			NotifyOnErrorStop = true
		};
		FakeSoundPlayer sound2 = new FakeSoundPlayer();
		RunNotificationController controller2 = new RunNotificationController(deathOff, sound2, flash);
		controller2.NotifyPlayerDeath(2L, 2L);
		Assert.Equal(0, sound2.Calls);
		controller2.NotifyStop(RunNotificationKind.ErrorStopped, 2L);
		Assert.Equal(1, sound2.Calls);
	}

	[Fact]
	public void Revived_death_does_not_swallow_following_independent_error()
	{
		FsdNotificationSettings settings = new FsdNotificationSettings
		{
			PlaySound = true,
			NotifyOnPlayerDeath = true,
			NotifyOnErrorStop = true
		};
		FakeSoundPlayer sound = new FakeSoundPlayer();
		FakeWindowFlasher flash = new FakeWindowFlasher();
		RunNotificationController controller = new RunNotificationController(settings, sound, flash);
		controller.NotifyPlayerDeath(1L, 1L);
		Assert.Equal(1, sound.Calls);
		controller.NotifyPlayerAlive();
		controller.NotifyStop(RunNotificationKind.ErrorStopped, 1L);
		Assert.Equal(2, sound.Calls);
	}

	[Fact]
	public void Revived_second_death_is_notified_again_in_same_session()
	{
		FsdNotificationSettings settings = new FsdNotificationSettings
		{
			PlaySound = true,
			NotifyOnPlayerDeath = true
		};
		FakeSoundPlayer sound = new FakeSoundPlayer();
		FakeWindowFlasher flash = new FakeWindowFlasher();
		RunNotificationController controller = new RunNotificationController(settings, sound, flash);
		controller.NotifyPlayerDeath(1L, 1L);
		controller.NotifyPlayerDeath(1L, 2L);
		Assert.Equal(2, sound.Calls);
	}

	[Fact]
	public void Missing_notifications_node_falls_back_to_defaults_and_notification_changes_do_not_change_fsd_fingerprint()
	{
		Configuration source = new Configuration();
		string json = JsonSerializer.Serialize(source);
		JsonObject root = JsonNode.Parse(json)!.AsObject();
		root.Remove("Notifications");
		Configuration loaded = JsonSerializer.Deserialize<Configuration>(root.ToJsonString())!;
		Assert.NotNull(loaded.Notifications);
		Assert.False(loaded.Notifications.PlaySound);
		Assert.False(loaded.Notifications.FlashTaskbarInBackground);
		Assert.True(loaded.Notifications.NotifyOnErrorStop);
		Assert.True(loaded.Notifications.NotifyOnAllLoopsCompleted);
		Assert.False(loaded.Notifications.NotifyOnPlayerDeath);

		FsdSettings settings = new FsdSettings();
		string before = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(settings)));
		loaded.Notifications.PlaySound = true;
		loaded.Notifications.FlashTaskbarInBackground = true;
		loaded.Notifications.NotifyOnPlayerDeath = true;
		string after = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(settings)));
		Assert.Equal(before, after);
	}

	[Fact]
	public void Notifications_dispatch_when_both_windows_are_hidden()
	{
		FsdNotificationSettings settings = new FsdNotificationSettings { PlaySound = true };
		FakeSoundPlayer sound = new FakeSoundPlayer();
		FakeWindowFlasher flash = new FakeWindowFlasher();
		FakeWindowState main = new FakeWindowState { IsOpen = false };
		FakeWindowState mini = new FakeWindowState { IsOpen = false };
		FsdWindowModeCoordinator coordinator = new FsdWindowModeCoordinator(main, mini);
		RunNotificationController controller = new RunNotificationController(settings, sound, flash);
		Assert.False(main.IsOpen);
		Assert.False(mini.IsOpen);
		controller.NotifyStop(RunNotificationKind.AllLoopsCompleted, 5L);
		Assert.Equal(1, sound.Calls);
		Assert.Equal(0, flash.Calls);
		coordinator.OpenMain();
		Assert.True(main.IsOpen);
	}

	private sealed class FakeSoundPlayer : IFsdSoundPlayer
	{
		public int Calls { get; private set; }

		public uint LastSoundId { get; private set; }

		public bool Succeed { get; set; } = true;

		public Exception? Throw { get; set; }

		public bool TryPlay(uint soundId, out string error)
		{
			Calls++;
			LastSoundId = soundId;
			if (Throw != null)
			{
				throw Throw;
			}
			error = Succeed ? string.Empty : "sound failed";
			return Succeed;
		}
	}

	private sealed class FakeWindowFlasher : IFsdWindowFlasher
	{
		public int Calls { get; private set; }

		public bool Succeed { get; set; } = true;

		public string Status { get; set; } = "已触发后台闪烁";

		public Exception? Throw { get; set; }

		public bool TryFlash(out string status)
		{
			Calls++;
			if (Throw != null)
			{
				throw Throw;
			}
			status = Status;
			return Succeed;
		}
	}

	private sealed class FakeWindowState : IFsdWindowOpenState
	{
		public bool IsOpen { get; set; }
	}
}
