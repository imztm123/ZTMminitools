using System;
using DeepDungeon.Fsd.Dalamud.Actions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

public sealed class PomanderManager
{
	// A single manager survives floor changes. Use monotonic time, not the system clock.
	private long? _lastStormsConfirmedMs;

	internal bool StormsOnCooldown(long nowMs, int seconds = 30) =>
		seconds > 0 && _lastStormsConfirmedMs is long last && nowMs - last < seconds * 1000L;

	internal void ConfirmStorms(long nowMs) => _lastStormsConfirmedMs = nowMs;

	private static readonly TimeSpan FailureLogInterval = TimeSpan.FromSeconds(5L);

	private DateTime _nextFailureLogAtUtc = DateTime.MinValue;

	public unsafe static bool CanDispatchItemRequest()
	{
		ActionManager* ptr = ActionManager.Instance();
		if (!MechanicExecutionState.ActionsBlocked && ptr != null)
		{
			return ptr->AnimationLock <= 0f;
		}
		return false;
	}

	public unsafe bool Use(uint pomanderSlotIndex)
	{
		if (!CanDispatchItemRequest() || !TryGetDeepDungeon("Use", out var dd))
		{
			return false;
		}
		return FsdItemExecutor.UsePomander(dd, pomanderSlotIndex);
	}

	public unsafe bool IsUsable(uint pomanderSlotIndex)
	{
		if (!TryGetDeepDungeon("IsUsable", out var dd))
		{
			return false;
		}
		Span<InstanceContentDeepDungeon.DeepDungeonItemInfo> items = dd->Items;
		if (pomanderSlotIndex >= items.Length)
		{
			return false;
		}
		if (items[(int)pomanderSlotIndex].IsUsable)
		{
			return items[(int)pomanderSlotIndex].Count > 0;
		}
		return false;
	}

	public bool IsActive(uint pomanderSlotIndex)
	{
		bool isActive;
		return TryIsActive(pomanderSlotIndex, out isActive) & isActive;
	}

	public unsafe bool TryIsActive(uint pomanderSlotIndex, out bool isActive)
	{
		isActive = false;
		if (!TryGetDeepDungeon("TryIsActive", out var dd))
		{
			return false;
		}
		Span<InstanceContentDeepDungeon.DeepDungeonItemInfo> items = dd->Items;
		if (pomanderSlotIndex >= items.Length)
		{
			LogFailure("TryIsActive", $"slot {pomanderSlotIndex} is outside the native item array");
			return false;
		}
		isActive = items[(int)pomanderSlotIndex].IsActive;
		return true;
	}

	public unsafe int GetCount(uint pomanderSlotIndex)
	{
		if (!TryGetDeepDungeon("GetCount", out var dd))
		{
			return 0;
		}
		Span<InstanceContentDeepDungeon.DeepDungeonItemInfo> items = dd->Items;
		if (pomanderSlotIndex >= items.Length)
		{
			return 0;
		}
		return items[(int)pomanderSlotIndex].Count;
	}

	public unsafe int GetStoneCount(byte stoneId)
	{
		if (!TryGetDeepDungeon("GetStoneCount", out var dd))
		{
			return 0;
		}
		int num = 0;
		Span<byte> magicite = dd->Magicite;
		for (int i = 0; i < magicite.Length; i++)
		{
			if (magicite[i] == stoneId)
			{
				num++;
			}
		}
		return num;
	}

	public unsafe bool UseStone(byte stoneId)
	{
		if (!CanDispatchItemRequest() || !TryGetDeepDungeon("UseStone", out var dd))
		{
			return false;
		}
		Span<byte> magicite = dd->Magicite;
		for (int i = 0; i < magicite.Length; i++)
		{
			if (magicite[i] == stoneId)
			{
				return FsdItemExecutor.UseStone(dd, (uint)i);
			}
		}
		return false;
	}

	private unsafe bool TryGetDeepDungeon(string operation, out InstanceContentDeepDungeon* dd)
	{
		dd = null;
		try
		{
			EventFramework* ptr = EventFramework.Instance();
			dd = ((ptr != null) ? ptr->GetInstanceContentDeepDungeon() : null);
			if (dd != null)
			{
				return true;
			}
			LogFailure(operation, "native deep-dungeon state is unavailable");
			return false;
		}
		catch (Exception ex)
		{
			LogFailure(operation, ex);
			return false;
		}
	}

	private void LogFailure(string operation, Exception ex)
	{
		LogFailure(operation, ex.ToString());
	}

	private void LogFailure(string operation, string reason)
	{
		DateTime utcNow = DateTime.UtcNow;
		if (!(utcNow < _nextFailureLogAtUtc))
		{
			_nextFailureLogAtUtc = utcNow.Add(FailureLogInterval);
			Service.Log.Error("[PomanderManager] " + operation + " failed: " + reason);
		}
	}
}
