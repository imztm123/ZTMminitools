using System;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Runtime;

public static class FsdSettingsValidator
{
	public static void ValidateOrThrow(FsdSettings settings)
	{
		ArgumentNullException.ThrowIfNull(settings, "settings");
		if (!float.IsFinite(settings.NecromancerChestInteractDistance) || settings.NecromancerChestInteractDistance <= 0f)
		{
			throw new InvalidOperationException("Chest interaction distance must be finite and greater than zero.");
		}
		if (!float.IsFinite(settings.NecromancerBandedScanRadius) || settings.NecromancerBandedScanRadius <= 0f)
		{
			throw new InvalidOperationException("Banded scan radius must be finite and greater than zero.");
		}
		if (!float.IsFinite(settings.NecromancerBandedStandSeconds) || settings.NecromancerBandedStandSeconds <= 0f)
		{
			throw new InvalidOperationException("Banded stand duration must be finite and greater than zero.");
		}
		int recoveryPotionHpThresholdPercent = settings.RecoveryPotionHpThresholdPercent;
		if (recoveryPotionHpThresholdPercent < 1 || recoveryPotionHpThresholdPercent > 100)
		{
			throw new InvalidOperationException("Recovery potion HP threshold must be between 1 and 100.");
		}
		int genericRecoveryPotionHpThresholdPercent = settings.GenericRecoveryPotionHpThresholdPercent;
		if (genericRecoveryPotionHpThresholdPercent < 1 || genericRecoveryPotionHpThresholdPercent > 100)
		{
			throw new InvalidOperationException("Generic recovery potion HP threshold must be between 1 and 100.");
		}
		settings.GenericRecoveryPotionItemId = GenericRecoveryPotionCatalog.NormalizeGenericRecoveryPotionItemId(settings.GenericRecoveryPotionItemId);
		if (settings.SightPriorityHotkey < 0 || settings.SightPriorityHotkey > 255)
		{
			throw new InvalidOperationException("Sight priority hotkey code must be between 0 and 255.");
		}
		if (settings.Farming == null || !Enum.IsDefined(settings.Farming.Mode) || settings.Farming.Preferences == null)
		{
			throw new InvalidOperationException("Farming configuration is invalid.");
		}
		if (settings.Farming.TeamEnabled && (settings.Farming.Mode is not (FarmingMode.DeepProgression or FarmingMode.Hoard)
			|| !Enum.IsDefined(settings.Farming.PartyFor(settings.Farming.Mode).Role)))
			throw new InvalidOperationException("组队模式或职责不正确。");
		if (settings.Farming.Mode == FarmingMode.SpeedLeveling && settings.Farming.SpeedLevelingFixedPartyEnabled
			&& !Enum.IsDefined(settings.Farming.SpeedLevelingFixedPartyRole))
		{
			throw new InvalidOperationException("Fixed-party role is invalid.");
		}
		foreach (FarmingPreferences value in settings.Farming.Preferences.Values)
		{
			if (value == null || value.Cycles < 1)
			{
				throw new InvalidOperationException("Farming cycle count is invalid.");
			}
		}
		if (settings.NecromancerFsdLoopCount < 1)
		{
			throw new InvalidOperationException("DDH loop count must be at least one.");
		}
		// The setter already normalizes input. Recheck in-place edits without normalizing twice.
		var custom = settings.AutoSprintCustomSkipStatusIds;
		if (custom.Count != 0)
		{
			settings.AutoSprintCustomSkipStatusIds = custom;
		}
	}
}
