using System;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

namespace DeepDungeon.Fsd.Dalamud.GameState;

public sealed class DutyState
{
	private byte _lastKnownFloor;

	private uint _lastKnownDungeonId;

	private DateTime _lastFloorChangeAt = DateTime.MinValue;

	private DateTime _lastStateReadFailureLogAt = DateTime.MinValue;

	private bool _floorTypeClassified;

	private const int FloorChangeStabilizationMs = 2000;

	public bool IsInDuty { get; private set; }

	public uint DungeonId { get; private set; }

	public byte Floor { get; private set; }

	public int HoardCount { get; private set; }
    internal int ReturnProgress { get; private set; }
    internal long DutyStarted { get; private set; }

    internal uint? SummitBonusItem { get; private set; }

	public bool PassageOpen { get; private set; }

    internal FloorEffectIds FloorEffects { get; private set; }

    internal static unsafe FloorEffectIds ReadFloorEffects(InstanceContentDeepDungeon* dd) =>
        dd == null || DeepDungeonFloorClassifier.Classify(dd->DeepDungeonId, dd->Floor) != DeepDungeonFloorKind.Mob
            ? default : new(dd->DeepDungeonStatusId, dd->DeepDungeonBanId, dd->DeepDungeonDangerId);

	public bool IsBossFloor { get; private set; }

	public bool IsTransporting { get; private set; }

	public bool IsTransitioning { get; private set; }

	public bool StateReadFailed => LastStateReadError.Length != 0;

	internal bool StateReadIncompatible { get; private set; }

	public string LastStateReadError { get; private set; } = string.Empty;

	public DeepDungeonFloorKind CurrentFloorKind { get; private set; }

	public static bool IsClientTransitioning
	{
		get
		{
			if (Service.LocalPlayer != null && !Service.Condition[ConditionFlag.BetweenAreas])
			{
				return Service.Condition[ConditionFlag.BetweenAreas51];
			}
			return true;
		}
	}

	public unsafe bool Update(IFramework _)
	{
		try
		{
			IPlayerCharacter localPlayer = Service.LocalPlayer;
			EventFramework* ptr = EventFramework.Instance();
			InstanceContentDeepDungeon* ptr2 = ((ptr != null) ? ptr->GetInstanceContentDeepDungeon() : null);
			bool flag = IsInTransportState(localPlayer, ptr2);
			if (ptr2 == null)
			{
				MarkStateReadFailure("暂未取得深宫副本控制器。");
				return false;
			}
			uint deepDungeonId = ptr2->DeepDungeonId;
			byte floor = ptr2->Floor;
			if (!flag && deepDungeonId == 0)
			{
				MarkStateReadFailure("深宫副本控制器尚未提供地宫编号。");
				return false;
			}
			if (!flag && (DeepDungeonFloorClassifier.Classify(deepDungeonId, floor) == DeepDungeonFloorKind.Unknown || (DungeonCatalog.TryGetByTerritoryId(Service.ClientState.TerritoryType, out DungeonData dungeon) && dungeon.DutyDungeonId != deepDungeonId)))
			{
				MarkStateReadFailure($"副本控制器资料与目前区域不相容（区域 {Service.ClientState.TerritoryType}、地宫 {deepDungeonId}、楼层 {floor}）。", incompatible: true);
				return false;
			}
			int hoardCount = ptr2->HoardCount;
			bool passageOpen = DeepDungeonHelper.IsPassageOpen(ptr2);
			bool flag2 = DeepDungeonHelper.IsBossFloor(deepDungeonId, floor);
			IsInDuty = true;
			DungeonId = deepDungeonId;
			Floor = floor;
			HoardCount = hoardCount;
            ReturnProgress = flag ? 0 : ptr2->ReturnProgress;
            DutyStarted = flag ? 0 : ptr2->DirectorStartTimestamp;
            SummitBonusItem = !flag && (floor==100 || floor==200) ? ptr2->BonusLootItemId : null;
			PassageOpen = passageOpen;
            FloorEffects = flag ? default : ReadFloorEffects(ptr2);
			IsBossFloor = flag2;
			IsTransporting = flag;
			IsTransitioning = flag;
			if (Floor > 0)
			{
				DeepDungeonFloorsetTracker.Update(ptr2, IsTransitioning);
			}
			if (Floor > 0)
			{
				UpdateFloorType(deepDungeonId, floor, flag2);
			}
			else
			{
				CurrentFloorKind = DeepDungeonFloorKind.Unknown;
			}
			ClearStateReadFailure();
			return true;
		}
		catch (Exception ex)
		{
			MarkStateReadFailure(ex.Message, ex is MissingMethodException || ex is TypeLoadException);
			if ((DateTime.UtcNow - _lastStateReadFailureLogAt).TotalSeconds >= 2.0)
			{
				_lastStateReadFailureLogAt = DateTime.UtcNow;
				Service.Log.Error($"[DutyState] Deep dungeon state read failed: {ex}");
			}
			return false;
		}
	}

	private void ClearStateReadFailure()
	{
		StateReadIncompatible = false;
		LastStateReadError = string.Empty;
	}

	private void MarkStateReadFailure(string reason, bool incompatible = false)
	{
		StateReadIncompatible = incompatible;
		LastStateReadError = reason;
		ResetDutyFields(isTransporting: true, isTransitioning: true);
	}

	private void UpdateFloorType(uint dungeonId, byte floor, bool isBoss)
	{
		int startFloor;
		int endFloor;
		if (floor != _lastKnownFloor || dungeonId != _lastKnownDungeonId)
		{
			_lastKnownFloor = floor;
			_lastKnownDungeonId = dungeonId;
			_lastFloorChangeAt = DateTime.UtcNow;
			_floorTypeClassified = false;
		}
		else if (!_floorTypeClassified && (!(_lastFloorChangeAt != DateTime.MinValue) || !((DateTime.UtcNow - _lastFloorChangeAt).TotalMilliseconds < 350.0)) && (!DeepDungeonHelper.TryGetFloorRangeForCurrentTerritory(out startFloor, out endFloor) || (floor >= startFloor && floor <= endFloor)))
		{
			CurrentFloorKind = DeepDungeonFloorClassifier.Classify(dungeonId, floor);
			_floorTypeClassified = true;
		}
	}

	private unsafe bool IsInTransportState(ICharacter? player, InstanceContentDeepDungeon* dd)
	{
		if (player == null)
		{
			return true;
		}
		if (Service.Condition[ConditionFlag.BetweenAreas] || Service.Condition[ConditionFlag.BetweenAreas51])
		{
			return true;
		}
		if (dd == null)
		{
			return true;
		}
		if (dd->Floor == 0)
		{
			return true;
		}
		return false;
	}

	public bool IsPlayerPositionStable()
	{
		if (_lastFloorChangeAt == DateTime.MinValue)
		{
			return true;
		}
		return (DateTime.UtcNow - _lastFloorChangeAt).TotalMilliseconds >= 2000.0;
	}

	public void MarkOutsideDuty()
	{
		bool isClientTransitioning = IsClientTransitioning;
		ResetDutyFields(isClientTransitioning, isClientTransitioning);
		_lastKnownFloor = 0;
		_lastKnownDungeonId = 0u;
		_lastFloorChangeAt = DateTime.MinValue;
		ClearStateReadFailure();
	}

	public double GetStabilizationTimeRemaining()
	{
		if (_lastFloorChangeAt == DateTime.MinValue)
		{
			return 0.0;
		}
		double totalMilliseconds = (DateTime.UtcNow - _lastFloorChangeAt).TotalMilliseconds;
		double num = 2000.0 - totalMilliseconds;
		return Math.Max(0.0, num / 1000.0);
	}

	private void ResetDutyFields(bool isTransporting, bool isTransitioning)
	{
		IsInDuty = false;
		DungeonId = 0u;
		Floor = 0;
		HoardCount = 0;
        ReturnProgress = 0;
        DutyStarted = 0;
        SummitBonusItem = null;
		PassageOpen = false;
        FloorEffects = default;
		IsBossFloor = false;
		IsTransporting = isTransporting;
		IsTransitioning = isTransitioning;
		CurrentFloorKind = DeepDungeonFloorKind.Unknown;
		_floorTypeClassified = false;
	}
}
