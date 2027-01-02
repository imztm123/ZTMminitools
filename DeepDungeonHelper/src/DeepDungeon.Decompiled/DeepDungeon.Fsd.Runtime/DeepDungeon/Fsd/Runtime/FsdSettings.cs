// Theme preview modification, 2026-12-26. Original license applies.
using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace DeepDungeon.Fsd.Runtime;

public enum DeepDungeonTravelMode
{
    Normal = 0,
    SmartDiveTp = 1
}

public sealed class FsdSettings : MovementOptions
{
#if DDH_GLOBAL
	public bool UseEnglishUi { get; set; } = true;
#else
	public bool UseEnglishUi { get; set; }
#endif

#if DDH_TW
	public bool UseTraditionalChineseUi { get; set; } = true;
#else
	public bool UseTraditionalChineseUi { get; set; }
#endif

	public string UiThemeId { get; set; } = "starlight-gold";

	public bool PauseBackgroundRendering { get; set; }

	public bool LauncherEnabled { get; set; } = true;
    public const int MinLauncherScale=60, MaxLauncherScale=200;
    private int _launcherScale=100;
    public int LauncherScalePercent
    {
        get => _launcherScale;
        set => _launcherScale=Math.Clamp(value,MinLauncherScale,MaxLauncherScale);
    }
    public float LauncherX { get; set; } = -1;
    public float LauncherY { get; set; } = -1;

	public bool DesktopOverlayEnabled { get; set; }
	public bool DesktopBackgroundOnly { get; set; } = true;
	public bool DesktopRunningOnly { get; set; } = true;
	public bool DesktopClickThrough { get; set; }
	public bool DesktopShowTime { get; set; } = true;
	public bool DesktopShowRate { get; set; } = true;
	public int DesktopOpacity { get; set; } = 85;
	public int? DesktopX { get; set; }
	public int? DesktopY { get; set; }

	public bool UseFixedUiTheme { get; set; }

    // Missing in existing configs: begin with the guide. This preference never changes run settings.
    public bool QuickRunSetup { get; set; }

	[JsonIgnore]
	private IFsdSettingsStore? _store;

	public StrategyBook Strategies { get; set; } = new();

	public bool SmartProtectPartyFromRanged { get; set; }

	public bool PartyMonitor { get; set; }

	public FarmingSettings Farming { get; set; } = new FarmingSettings();

	public FsdRotationSettings Rotation { get; set; } = new FsdRotationSettings();

	public bool AutoTravelToEntrance { get; set; } = true;

	// Opt-in and shared by all dungeons. Missing keys stay off, explicit
	// settings keep their stored value when switching movement profiles.
	public bool InstantTeleportEnabled { get; set; } = false;

    // Login selection only. Do not store launcher credentials or session data.
    public bool KeepClientOnLobbyError { get; set; }
    public bool AutoLoginOnTitle { get; set; }
    public string LobbyCharacterId { get; set; } = string.Empty;

	public bool PreventDutyInactivity { get; set; } = true;

	// Independent of the run-owned movement channel and the forced-movement setting.
	public bool ManualBossMovement { get; set; }

	public DeepDungeonTravelMode EntranceTravelMode { get; set; } = DeepDungeonTravelMode.Normal;

	public bool SmartDiveTpEnabled { get; set; }

	public bool SmartDiveTpBlockInCombat { get; set; } = true;

    public bool EntranceTravelTipDismissed { get; set; }

    // The previous inline tip was also dismissed by starting a run.
    // Only explicit acknowledgement of the new notice writes this value.
    public bool EntranceTravelNoticeAcknowledged { get; set; }

    public bool AutoExchangeGrips { get; set; }

	private int _gripReserve = 50;
	public int GripReserve
	{
		get => _gripReserve;
		set => _gripReserve = Math.Clamp(value, 0, 99);
	}

	public bool AutoUseRecoveryPotion { get; set; }

	public int RecoveryPotionHpThresholdPercent { get; set; } = 90;

	public bool AutoUseGenericRecoveryPotion { get; set; }

	private uint _genericRecoveryPotionItemId = GenericRecoveryPotionCatalog.DefaultGenericRecoveryPotionItemId;

	public uint GenericRecoveryPotionItemId
	{
		get => _genericRecoveryPotionItemId;
		set => _genericRecoveryPotionItemId = GenericRecoveryPotionCatalog.NormalizeGenericRecoveryPotionItemId(value);
	}

	public int CustomDungeonPotionHp { get; set; }
	public int CustomGeneralPotionHp { get; set; }

	[JsonIgnore]
	public bool HasPotionPreset => CustomDungeonPotionHp is >= 1 and <= 99 && CustomGeneralPotionHp is >= 1 and <= 99;

	public void SavePotionPreset()
	{
		CustomDungeonPotionHp = RecoveryPotionHpThresholdPercent;
		CustomGeneralPotionHp = GenericRecoveryPotionHpThresholdPercent;
	}

	public void ApplyPotionPreset(bool hoard)
	{
		AutoUseRecoveryPotion = true;
		RecoveryPotionHpThresholdPercent = hoard ? 45 : 75;
		GenericRecoveryPotionHpThresholdPercent = hoard ? 75 : 50;
	}

	public void ApplyCustomPotionPreset()
	{
		if (!HasPotionPreset) return;
		RecoveryPotionHpThresholdPercent = CustomDungeonPotionHp;
		GenericRecoveryPotionHpThresholdPercent = CustomGeneralPotionHp;
	}

	public bool AutoUseFood { get; set; }

	public uint FoodItemId { get; set; }

	public bool FoodIsHq { get; set; }

	public bool ShowRunSummary { get; set; }
	public bool AutoShowRunSummary { get; set; } = true;
	public bool SuppressBackgroundSummary { get; set; } = true;

	public bool WarnDedicatedPotion { get; set; }
	public bool WarnGenericPotion { get; set; }
	public int DedicatedPotionMinimum { get; set; } = 10;
	public int GenericPotionMinimum { get; set; } = 25;
	public bool StopWhenPotionsEmpty { get; set; }

	public int GenericRecoveryPotionHpThresholdPercent { get; set; } = 75;

	public bool PreferSightOverIntuition { get; set; } = true;

    public bool SearchHoardWithIntuitionOnly { get; set; }

	public int SightPriorityHotkey { get; set; }

	public bool FlexibleDynamicOffsetEnabled { get; set; }

	public bool NecromancerAutoOpenGoldChest { get; set; }

	public bool NecromancerAutoOpenSilverChest { get; set; }

	public bool NecromancerAutoOpenBronzeChest { get; set; } = true;

	public bool AggressiveChestInteraction { get; set; }

	public float NecromancerChestInteractDistance { get; set; } = 2f;

	public bool NecromancerShowRoomCenterOverlay { get; set; } = true;

	public bool NecromancerShowTrapOverlay { get; set; } = true;

	public bool NecromancerShowRoomPathOverlay { get; set; } = true;

	public bool NecromancerShowWaypointOverlay { get; set; } = true;

	public bool NecromancerShowBgCollisionOverlay { get; set; } = true;

	public bool NecromancerAutoBandedFarmEnabled { get; set; } = true;

	public float NecromancerBandedScanRadius { get; set; } = 30f;

	public float NecromancerBandedStandSeconds { get; set; } = 2.5f;

	public int NecromancerAutoLeaveMode { get; set; }

	public int NecromancerAutoLeaveAfterMinutes { get; set; }

	public int NecromancerFsdScenarioIndex { get; set; } = 1;

	public static float NormalizeMovementSpeedIncrease(float value)
	{
		if (!float.IsFinite(value))
		{
			return 0.70f;
		}
		return MathF.Round(Math.Clamp(value, 0f, 5f), 2, MidpointRounding.AwayFromZero);
	}

    public bool SeparateMovement { get; set; }
    public Dictionary<uint, MovementOptions> MovementByDungeon { get; set; } = new();
    private uint _movementDungeon;
    private bool _orthosGuard;

    public MovementOptions MovementFor(uint dungeon)
    {
        if (!SeparateMovement || dungeon is < 1 or > 4) return this;
        MovementByDungeon ??= new();
        if (!MovementByDungeon.TryGetValue(dungeon, out var options) || options == null)
            MovementByDungeon[dungeon] = options = Snapshot();
        return options;
    }

    internal bool PilgrimKnockbackGuard { get; private set; }

    public void SelectMovementScope(uint dungeon, bool orthosGuard, bool pilgrimGuard=false)
    {
        _movementDungeon = dungeon;
        _orthosGuard = dungeon == 3 && orthosGuard;
        PilgrimKnockbackGuard = dungeon == 4 && pilgrimGuard;
    }

    internal (uint Area,bool Guard,MovementOptions Selected) InspectMovement()
    {
        var selected=SeparateMovement && _movementDungeon is >=1 and <=4 && MovementByDungeon!=null &&
            MovementByDungeon.TryGetValue(_movementDungeon,out var configured) ? configured : null;
        return (_movementDungeon,_orthosGuard,selected??this);
    }

    public MovementOptions ActiveMovement() => MovementFor(_movementDungeon);
    public bool UseAntiKnockback() => _orthosGuard || PilgrimKnockbackGuard || ActiveMovement().AntiKnockback;
    public bool UseForceMovement() => _orthosGuard || ActiveMovement().ForceMovementEnabled;

	public bool UseDetailedMap { get; set; }

	public bool UseBuiltInFloorMaps { get; set; }

	public int NecromancerFsdEndMode { get; set; }

	public bool NecromancerFsdLoopInfinite { get; set; }

	public int NecromancerFsdLoopCount { get; set; } = 1;

	public int NecromancerFsdPotdPotsherdTarget { get; set; }

	public int NecromancerFsdHoHPotsherdTarget { get; set; }

	public int NecromancerFsdEOPotsherdTarget { get; set; }

	public int NecromancerFsdPTPotsherdTarget { get; set; }

	public int NecromancerFsdPotdHoard16170Target { get; set; }

	public int NecromancerFsdPotdHoard16171Target { get; set; }

	public int NecromancerFsdPotdHoard16172Target { get; set; }

	public int NecromancerFsdPotdHoard16173Target { get; set; }

	public int NecromancerFsdHoHHoard23223Target { get; set; }

	public int NecromancerFsdHoHHoard23224Target { get; set; }

	public int NecromancerFsdHoHHoard23225Target { get; set; }

	public int NecromancerFsdEOHoard38945Target { get; set; }

	public int NecromancerFsdEOHoard38946Target { get; set; }

	public int NecromancerFsdEOHoard38947Target { get; set; }

	public int NecromancerFsdPTHoard47104Target { get; set; }

	public int NecromancerFsdPTHoard47105Target { get; set; }

	public int NecromancerFsdPTHoard47106Target { get; set; }

	public void AttachStore(IFsdSettingsStore store)
	{
		ArgumentNullException.ThrowIfNull(store, "store");
		if (_store != null && _store != store)
		{
			throw new InvalidOperationException("DDH settings are already attached to a different store.");
		}
		_store = store;
	}

	public void Refresh()
	{
		(_store ?? throw new InvalidOperationException("DDH settings store is not attached.")).Refresh(this);
	}

	public void Save()
	{
		FsdSettingsValidator.ValidateOrThrow(this);
		(_store ?? throw new InvalidOperationException("DDH settings store is not attached.")).Save(this);
	}
}
