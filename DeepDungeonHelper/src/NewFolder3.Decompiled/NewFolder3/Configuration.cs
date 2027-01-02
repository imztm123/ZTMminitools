// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Security.Cryptography;
using Dalamud.Configuration;
using Dalamud.Plugin;
using DeepDungeon.Fsd.Runtime;

namespace NewFolder3;

[Serializable]
public sealed class Configuration : IPluginConfiguration, IFsdSettingsStore
{
	[NonSerialized]
	private IDalamudPluginInterface? _pluginInterface;

	public int Version { get; set; } = 1;

	public FsdSettings Fsd { get; set; } = new FsdSettings();

	public FsdNotificationSettings Notifications { get; set; } = new FsdNotificationSettings();

	public float MovementYSubtract { get; set; }

	public float PresetHeight { get; set; } = -7f;

	public int HeightKey { get; set; }

	public int HeightModifiers { get; set; }

    public int ManualKey { get; set; }
    public int ManualModifiers { get; set; }

	public int ScreenshotKey { get; set; }

	public int ScreenshotModifiers { get; set; }

	public bool AutoYAxisAdjustment { get; set; }

	public bool MovementYDisableInParty { get; set; }

	public string CommunityEvidenceInstallationToken { get; set; } = string.Empty;

	public void Initialize(IDalamudPluginInterface pluginInterface)
	{
		_pluginInterface = pluginInterface ?? throw new ArgumentNullException("pluginInterface");
	}

	public FsdSettings Load()
	{
		return Fsd ?? throw new InvalidOperationException("Standalone DDH settings are missing.");
	}

	public void Refresh(FsdSettings settings)
	{
		if (settings != Fsd)
		{
			throw new InvalidOperationException("Standalone DDH settings store received an unknown settings instance.");
		}
	}

	public void Save(FsdSettings settings)
	{
		if (settings != Fsd)
		{
			throw new InvalidOperationException("Standalone DDH settings store received an unknown settings instance.");
		}
		(_pluginInterface ?? throw new InvalidOperationException("Standalone configuration is not initialized.")).SavePluginConfig(this);
	}

	public void SaveNotifications()
	{
		(_pluginInterface ?? throw new InvalidOperationException("Standalone configuration is not initialized.")).SavePluginConfig(this);
	}

	public string GetOrCreateCommunityEvidenceInstallationToken()
	{
		if (IsLowerHex(CommunityEvidenceInstallationToken, 32))
		{
			return CommunityEvidenceInstallationToken;
		}
		CommunityEvidenceInstallationToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
		(_pluginInterface ?? throw new InvalidOperationException("Standalone configuration is not initialized.")).SavePluginConfig(this);
		return CommunityEvidenceInstallationToken;
	}

	private static bool IsLowerHex(string value, int expectedLength)
	{
		if (value.Length != expectedLength)
		{
			return false;
		}
		for (int i = 0; i < value.Length; i++)
		{
			bool flag;
			switch (value[i])
			{
			default:
				flag = true;
				break;
			case '0':
			case '1':
			case '2':
			case '3':
			case '4':
			case '5':
			case '6':
			case '7':
			case '8':
			case '9':
			case 'a':
			case 'b':
			case 'c':
			case 'd':
			case 'e':
			case 'f':
				flag = false;
				break;
			}
			if (flag)
			{
				return false;
			}
		}
		return true;
	}
}
