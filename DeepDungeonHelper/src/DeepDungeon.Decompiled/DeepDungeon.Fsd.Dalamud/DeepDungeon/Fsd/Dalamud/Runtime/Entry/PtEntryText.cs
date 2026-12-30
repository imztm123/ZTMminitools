using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game;
using DeepDungeon.Fsd.Dalamud.GameState;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

internal sealed class PtEntryText
{
	private sealed record EntrySheetSpec(uint DungeonId, string SheetName, string Prefix, IReadOnlyDictionary<string, string> CanonicalKeys, IReadOnlyDictionary<int, string> FloorKeys, string FloorBackKey);

	private static readonly EntrySheetSpec[] Specs = new EntrySheetSpec[4]
	{
		new EntrySheetSpec(1u, "custom/008/CtsDdd1Entrance_00821", "TEXT_CTSDDD1ENTRANCE_00821_", new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["START_MENU_ENTER"] = "TEST_START_MENU_ENTER",
			["START_MENU_RESET"] = "TEST_START_MENU_RESET",
			["ENTER_MENU_TITLE"] = "TEST_ENTER_MENU_TITLE",
			["ENTER_MENU_FIXED"] = "TEST_ENTER_MENU_FIXED",
			["ENTER_MENU_MATCHING"] = "TEST_ENTER_MENU_MATCHING",
			["ENTER_MENU_BACK"] = "TEST_ENTER_MENU_BACK",
			["ENTER_FIXED_Q"] = "TEST_ENTER_FIXED_Q",
			["ENTER_SOLO"] = "TEST_ENTER_SOLO",
			["SOLO_EXPLAIN"] = "WOODWAILERCAPTAIN01556_000_050",
			["ENTER_WHICH_Q"] = "ENTER_WHICH_Q"
		}, new Dictionary<int, string>
		{
			[1] = "ENTER_A1",
			[51] = "ENTER_A2"
		}, "ENTER_MENU_BACK"),
		new EntrySheetSpec(2u, "custom/008/CtsDdd2Entrance_00824", "TEXT_CTSDDD2ENTRANCE_00824_", new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["START_MENU_ENTER"] = "TEST_START_MENU_ENTER",
			["START_MENU_RESET"] = "TEST_START_MENU_RESET",
			["ENTER_MENU_TITLE"] = "TEST_ENTER_MENU_TITLE",
			["ENTER_MENU_FIXED"] = "TEST_ENTER_MENU_FIXED",
			["ENTER_MENU_MATCHING"] = "TEST_ENTER_MENU_MATCHING",
			["ENTER_MENU_BACK"] = "TEST_ENTER_MENU_BACK",
			["ENTER_FIXED_Q"] = "TEST_ENTER_FIXED_Q",
			["ENTER_SOLO"] = "TEST_ENTER_SOLO",
			["SOLO_EXPLAIN"] = "KYUSEI_000_010",
			["ENTER_WHICH_Q"] = "ENTER_WHICH_Q"
		}, new Dictionary<int, string>
		{
			[1] = "ENTER_A1",
			[21] = "ENTER_A2"
		}, "ENTER_MENU_BACK"),
		new EntrySheetSpec(3u, "custom/008/CtsDdd3Entrance_00817", "TEXT_CTSDDD3ENTRANCE_00817_", new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["START_MENU_ENTER"] = "START_MENU_ENTER",
			["START_MENU_RESET"] = "START_MENU_RESET",
			["ENTER_MENU_TITLE"] = "ENTER_MENU_TITLE",
			["ENTER_MENU_FIXED"] = "ENTER_MENU_FIXED",
			["ENTER_MENU_MATCHING"] = "ENTER_MENU_MATCHING",
			["ENTER_MENU_BACK"] = "ENTER_MENU_BACK",
			["ENTER_FIXED_Q"] = "ENTER_FIXED_Q",
			["ENTER_SOLO"] = "ENTER_SOLO",
			["SOLO_EXPLAIN"] = "KHATUN_000_010",
			["ENTER_WHICH_Q"] = "ENTER_WHICH_Q"
		}, new Dictionary<int, string>
		{
			[1] = "ENTER_A1",
			[21] = "ENTER_A2"
		}, "ENTER_A3"),
		new EntrySheetSpec(4u, "custom/009/CtsDdd4Entrance_00942", "TEXT_CTSDDD4ENTRANCE_00942_", new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["START_MENU_ENTER"] = "START_MENU_ENTER",
			["START_MENU_RESET"] = "START_MENU_RESET",
			["ENTER_MENU_TITLE"] = "ENTER_MENU_TITLE",
			["ENTER_MENU_FIXED"] = "ENTER_MENU_FIXED",
			["ENTER_MENU_MATCHING"] = "ENTER_MENU_MATCHING",
			["ENTER_MENU_BACK"] = "ENTER_MENU_BACK",
			["ENTER_FIXED_Q"] = "ENTER_FIXED_Q",
			["ENTER_SOLO"] = "ENTER_SOLO",
			["SOLO_EXPLAIN"] = "VANTHAU_000_010",
			["ENTER_WHICH_Q"] = "ENTER_WHICH_Q"
		}, new Dictionary<int, string>
		{
			[1] = "ENTER_A1",
			[21] = "ENTER_A2",
			[31] = "ENTER_A4",
			[51] = "ENTER_A5",
			[71] = "ENTER_A6"
		}, "ENTER_A3")
	};

	private static readonly Dictionary<uint, PtEntryText> CachedByDungeon = new Dictionary<uint, PtEntryText>();

	private static ClientLanguage? _cachedLanguage;

	private readonly EntrySheetSpec _spec;

	private readonly Dictionary<string, string> _raw = new Dictionary<string, string>(StringComparer.Ordinal);

	private readonly Dictionary<string, string> _text = new Dictionary<string, string>(StringComparer.Ordinal);

	private readonly Dictionary<int, (uint Id, string Name)> _duties = new Dictionary<int, (uint, string)>();

	private readonly string[] _soloExplainLines;

	public static PtEntryText Current => ForDungeon(PilgrimsTraverseAvailability.IsAvailable ? 4u : 3u);

	public static IReadOnlyList<PtEntryText> AllSupported
	{
		get
		{
			EnsureCache();
			List<PtEntryText> list = new List<PtEntryText>(Specs.Length);
			EntrySheetSpec[] specs = Specs;
			foreach (EntrySheetSpec entrySheetSpec in specs)
			{
				if (entrySheetSpec.DungeonId == 4u && !PilgrimsTraverseAvailability.IsAvailable)
					continue;
				try
				{
					list.Add(ForDungeon(entrySheetSpec.DungeonId));
				}
				catch (Exception ex)
				{
					// A missing or changed raw entrance sheet must not disable entry cleanup
					// for the other three deep dungeons (P0 for TW 7.3).
					try { Service.Log?.Warning($"[PtEntryText] entry text unavailable for dungeon {entrySheetSpec.DungeonId}; skipped: {ex.Message}"); } catch { }
				}
			}
			return list;
		}
	}

	public uint DungeonId => _spec.DungeonId;

	public string ReadSaveTitle { get; }

	public string DeleteSaveTitle { get; }

	public string NpcName { get; }

	public string this[string key] => _text[key];

	public static PtEntryText ForDungeon(uint dungeonId)
	{
        if (TwTrace.Enabled && !PilgrimsTraverseAvailability.CanEnter(dungeonId))
            throw new InvalidOperationException("朝聖巡禮路資料尚未確認，保留存檔。");
		EnsureCache();
		if (CachedByDungeon.TryGetValue(dungeonId, out PtEntryText value))
		{
			return value;
		}
		value = new PtEntryText(Specs.FirstOrDefault((EntrySheetSpec s) => s.DungeonId == dungeonId) ?? throw new InvalidOperationException("此地宫尚未提供内容识别契约。"));
		CachedByDungeon[dungeonId] = value;
		return value;
	}

	public static bool TryForDungeon(uint dungeonId, out PtEntryText text)
	{
		if (dungeonId == 4u && !PilgrimsTraverseAvailability.IsAvailable)
		{
			text = null;
			return false;
		}
		if (Specs.Any((EntrySheetSpec s) => s.DungeonId == dungeonId))
		{
			try
			{
				text = ForDungeon(dungeonId);
				return true;
			}
			catch (Exception ex)
			{
				try { Service.Log?.Warning($"[PtEntryText] entry text unavailable for dungeon {dungeonId}: {ex.Message}"); } catch { }
				text = null;
				return false;
			}
		}
		text = null;
		return false;
	}

	private static void EnsureCache()
	{
		ClientLanguage language = Service.DataManager.Language;
		if (_cachedLanguage != language)
		{
			CachedByDungeon.Clear();
			_cachedLanguage = language;
		}
	}

	public PtEntryText()
		: this(Specs[^1])
	{
	}

	private PtEntryText(EntrySheetSpec spec)
	{
		_spec = spec;
		if (!DungeonCatalog.TryGetByDungeonId(spec.DungeonId, out DungeonData dungeon))
		{
			throw new InvalidOperationException($"Unknown dungeon id: {spec.DungeonId}");
		}
		DungeonData dungeonData = dungeon;
		ExcelModule excel = Service.DataManager.Excel;
		string key = spec.SheetName;
		foreach (RawRow item in excel.GetSheet<RawRow>(null, key))
		{
			string text = item.ReadStringColumn(0).ExtractText();
			if (text.StartsWith(spec.Prefix, StringComparison.Ordinal))
			{
				string key2 = text.Substring(spec.Prefix.Length);
				string value = item.ReadStringColumn(1).ExtractText();
				_raw[key2] = value;
				_text.Add(key2, Normalize(value));
			}
		}
		foreach (KeyValuePair<string, string> canonicalKey in spec.CanonicalKeys)
		{
			canonicalKey.Deconstruct(out key, out var value2);
			string key3 = key;
			string text2 = value2;
			if (!_text.TryGetValue(text2, out string value3) || value3.Length == 0)
			{
				throw new InvalidOperationException($"Dungeon {spec.DungeonId} entry text unavailable: {text2}");
			}
			_text[key3] = value3;
		}
		foreach (string item2 in spec.FloorKeys.Values.Append(spec.FloorBackKey))
		{
			if (!_text.TryGetValue(item2, out string value4) || value4.Length == 0)
			{
				throw new InvalidOperationException($"Dungeon {spec.DungeonId} floor text unavailable: {item2}");
			}
		}
		string key4 = spec.CanonicalKeys["SOLO_EXPLAIN"];
		_soloExplainLines = (from l in _raw[key4].Split(new char[2] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(Normalize)
			where l.Length > 0
			select l).ToArray();
		ExcelSheet<Addon> excelSheet = Service.DataManager.GetExcelSheet<Addon>();
		ReadSaveTitle = Normalize(excelSheet.GetRow(10463u).Text.ExtractText());
		DeleteSaveTitle = Normalize(excelSheet.GetRow(10464u).Text.ExtractText());
		NpcName = Normalize(Service.DataManager.GetExcelSheet<ENpcResident>().GetRow(dungeonData.NpcDataId).Singular.ExtractText());
		foreach (ContentFinderCondition item3 in Service.DataManager.GetExcelSheet<ContentFinderCondition>())
		{
			if (dungeonData.TerritoryFloorRanges.TryGetValue(item3.TerritoryType.RowId, out (int, int) value5) && value5.Item2 > value5.Item1)
			{
				_duties.TryAdd(value5.Item1, (item3.RowId, Normalize(item3.Name.ExtractText())));
			}
		}
		if (ReadSaveTitle.Length == 0 || DeleteSaveTitle.Length == 0 || NpcName.Length == 0)
		{
			throw new InvalidOperationException($"Dungeon {spec.DungeonId} entry/save vocabulary is incomplete.");
		}
	}

	public bool SupportsStartFloor(int floor)
	{
		return _spec.FloorKeys.ContainsKey(floor);
	}

	public string FloorLabel(int floor)
	{
		if (!_spec.FloorKeys.TryGetValue(floor, out string value))
		{
			throw new InvalidOperationException($"Unsupported new-save starting floor: {floor}");
		}
		return this[value];
	}

	public bool MatchesDuty(uint id, int floor)
	{
		if (_duties.TryGetValue(floor, out (uint, string) value))
		{
			return value.Item1 == id;
		}
		return false;
	}

	public bool MatchesDutyTitle(string title, int floor)
	{
		if (_duties.TryGetValue(floor, out (uint, string) value) && value.Item2.Length > 0)
		{
			return value.Item2 == Normalize(title);
		}
		return false;
	}

	public bool IsKnownFloorLabel(string label)
	{
		if (!_spec.FloorKeys.Values.Any((string key) => this[key] == label))
		{
			return this[_spec.FloorBackKey] == label;
		}
		return true;
	}

	public bool MatchesSoloExplanation(IReadOnlyList<string> strings)
	{
		if (!strings.Contains(NpcName))
		{
			return false;
		}
		string value = this["SOLO_EXPLAIN"];
		if (strings.Contains(value))
		{
			return true;
		}
		if (_soloExplainLines.Length < 2)
		{
			return false;
		}
		foreach (string @string in strings)
		{
			int num = 0;
			int startIndex = 0;
			string[] soloExplainLines = _soloExplainLines;
			foreach (string text in soloExplainLines)
			{
				int num2 = @string.IndexOf(text, startIndex, StringComparison.Ordinal);
				if (num2 >= 0)
				{
					num++;
					startIndex = num2 + text.Length;
				}
			}
			if (num >= _soloExplainLines.Length - 1)
			{
				return true;
			}
		}
		return false;
	}

	public static string Normalize(string value)
	{
		return string.Concat(value.Where((char c) => !char.IsWhiteSpace(c)));
	}
}
