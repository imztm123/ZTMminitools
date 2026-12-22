using System;
using System.Collections.Generic;
using Lumina.Excel.Sheets;

namespace DeepDungeon.Fsd.Dalamud.Items;

public static class ItemManager
{
	private static readonly Dictionary<uint, ItemInfo> _items = new Dictionary<uint, ItemInfo>();

	private static bool _initialized;

	public static bool TryGet(uint id, out ItemInfo info)
	{
		return _items.TryGetValue(id, out info);
	}

	public static ItemInfo Get(uint id)
	{
		if (!_items.TryGetValue(id, out var value))
		{
			return default;
		}
		return value;
	}

	public static ItemInfo GetOrRegister(uint id)
	{
		if (_items.TryGetValue(id, out var value))
		{
			return value;
		}
		try
		{
			Item? item = Service.DataManager.GetExcelSheet<Item>()?.GetRow(id);
			if (item.HasValue)
			{
				ItemInfo itemInfo = new ItemInfo(id, item.Value.Name.ToString(), item.Value.Icon);
				_items[id] = itemInfo;
				return itemInfo;
			}
		}
		catch (Exception value2)
		{
			Service.Log.Error($"[ItemManager] Failed to load item {id}: {value2}");
		}
		return default;
	}

	public static void Initialize()
	{
		if (!_initialized)
		{
			_initialized = true;
		}
	}
}
