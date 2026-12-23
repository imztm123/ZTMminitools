// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
#nullable enable
using System;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal interface IFsdSoundPlayer
{
	bool TryPlay(uint soundId, out string error);
}

internal interface IFsdWindowFlasher
{
	bool TryFlash(out string status);
}

internal sealed class RunNotificationController : IDisposable
{
	internal const uint NotificationSoundId = 1u;

	private readonly FsdNotificationSettings _settings;
	private readonly IFsdSoundPlayer _soundPlayer;
	private readonly IFsdWindowFlasher _windowFlasher;
	private readonly Action<string>? _logWarning;
	private readonly RunNotificationState _state = new RunNotificationState();
	private DateTime _lastWarningAt = DateTime.MinValue;
	private bool _disposed;

	internal RunNotificationController(FsdNotificationSettings settings, IFsdSoundPlayer soundPlayer, IFsdWindowFlasher windowFlasher, Action<string>? logWarning = null)
	{
		_settings = settings ?? throw new ArgumentNullException(nameof(settings));
		_soundPlayer = soundPlayer ?? throw new ArgumentNullException(nameof(soundPlayer));
		_windowFlasher = windowFlasher ?? throw new ArgumentNullException(nameof(windowFlasher));
		_logWarning = logWarning;
	}

	internal bool IsDisposed => _disposed;

	internal void NotifyStop(RunNotificationKind kind, long sessionGeneration)
	{
		if (_disposed || kind is not (RunNotificationKind.ErrorStopped or RunNotificationKind.AllLoopsCompleted) || !RunNotificationPolicy.ShouldNotify(_settings, kind))
		{
			return;
		}
		if (!HasAnyChannel() || !RunNotificationPolicy.TryBeginStop(_state, kind, sessionGeneration))
		{
			return;
		}
		DispatchChannels();
	}

	internal void NotifyPlayerAlive()
	{
		if (_disposed)
		{
			return;
		}
		RunNotificationPolicy.ClearDeathSuppression(_state);
	}

	internal void NotifyPlayerDeath(long sessionGeneration, long deathEventId)
	{
		if (_disposed || !RunNotificationPolicy.ShouldNotify(_settings, RunNotificationKind.PlayerDeath) || !HasAnyChannel())
		{
			return;
		}
		if (!RunNotificationPolicy.TryBeginDeath(_state, sessionGeneration, deathEventId))
		{
			return;
		}
		DispatchChannels();
	}

	internal bool TestSound(out string message)
	{
		if (_disposed)
		{
			message = "通知已卸载。";
			return false;
		}
		try
		{
			if (_soundPlayer.TryPlay(NotificationSoundId, out string error))
			{
				message = "已播放提示音。";
				return true;
			}
			message = string.IsNullOrWhiteSpace(error) ? "提示音播放失败。" : "提示音播放失败：" + error;
			return false;
		}
		catch (Exception ex)
		{
			message = "提示音播放失败：" + ex.Message;
			return false;
		}
	}

	internal string TestFlash()
	{
		if (_disposed)
		{
			return "通知已卸载。";
		}
		try
		{
			_windowFlasher.TryFlash(out string status);
			return string.IsNullOrWhiteSpace(status) ? "已触发后台闪烁" : status;
		}
		catch (Exception ex)
		{
			return "后台闪烁失败：" + ex.Message;
		}
	}

	private bool HasAnyChannel()
	{
		return _settings.PlaySound || _settings.FlashTaskbarInBackground;
	}

	private void DispatchChannels()
	{
		if (_settings.PlaySound)
		{
			try
			{
				if (!_soundPlayer.TryPlay(NotificationSoundId, out string error))
				{
					LogWarning("提示音播放失败：" + (string.IsNullOrWhiteSpace(error) ? "未知原因" : error));
				}
			}
			catch (Exception ex)
			{
				LogWarning("提示音播放异常：" + ex.Message);
			}
		}
		if (_settings.FlashTaskbarInBackground)
		{
			try
			{
				if (!_windowFlasher.TryFlash(out string status))
				{
					LogWarning("后台闪烁未触发：" + (string.IsNullOrWhiteSpace(status) ? "未知原因" : status));
				}
			}
			catch (Exception ex)
			{
				LogWarning("后台闪烁异常：" + ex.Message);
			}
		}
	}

	private void LogWarning(string message)
	{
		DateTime now = DateTime.UtcNow;
		if (now - _lastWarningAt < TimeSpan.FromSeconds(5))
		{
			return;
		}
		_lastWarningAt = now;
		try
		{
			_logWarning?.Invoke("[Notification] " + message);
		}
		catch
		{
		}
	}

	public void Dispose()
	{
		_disposed = true;
	}
}
