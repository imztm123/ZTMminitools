#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace DeepDungeon.Fsd.Core;

// MenuIndex is zero-based. A slot number alone never authorizes a purchase.
public readonly record struct GripVendor(uint NpcId, int MenuIndex, uint ItemId, string Name)
{
	public static GripVendor? For(uint dungeonId) => dungeonId switch
	{
		1 => new(1017338, 2, 23165, "聚魔柄"),
		2 => new(1025848, 2, 23166, "天之聚魔柄"),
		3 => new(1044503, 2, 38943, "正统聚魔柄"),
		4 => new(1054944, 3, 47098, "光耀聚魔柄"),
		_ => null
	};

	private static string Normalize(string text) => string.Concat(text
        .Replace("製作", "制作").Replace("確定", "确定").Replace("嗎", "吗").Replace("正統", "正统")
        .Replace("裝備", "装备").Replace("強化", "强化").Replace("減少", "减少").Replace("會", "会")
        .Replace("・", "·").Where(c =>
		!char.IsWhiteSpace(c) && c is not ('“' or '”' or '「' or '」' or '『' or '』' or '《' or '》' or '"')));

	// The client language, not the DDH display language, determines the actual dialogue.
	private string? EnglishAction => ItemId switch
	{
		23165 => "Forge an aetherpool grip",
		23166 => "Forge an empyrean aetherpool grip",
		38943 => "Synthesize an Orthos aetherpool grip",
		47098 => "Forge an illumed aetherpool grip",
		_ => null
	};

	public bool MatchesMenu(IReadOnlyList<string> labels, bool english = false)
	{
		if (english && EnglishAction == null) return false;
		string expected = english ? Normalize(EnglishAction + ".") : "制作" + Normalize(Name);
		return MenuIndex < labels.Count && Normalize(labels[MenuIndex]) == expected
			&& labels.Count(label => Normalize(label) == expected) == 1;
	}

	public bool MatchesPrompt(string prompt, bool english = false)
	{
		if (english)
		{
			if (EnglishAction == null) return false;
			string gear = ItemId switch { 23166 => "empyrean ", 47098 => "illumed ", _ => "" };
			return Normalize(prompt) == Normalize($"{EnglishAction}?※The strength of your {gear}aetherpool arm and armor will be reduced by 10.");
		}
		// National client CtsDdd1..4Reward. Check the item AND the exact cost.
		string text = Normalize(prompt).Replace("(", "（").Replace(")", "）").Replace("?", "？");
		return text.TrimEnd('。') == $"确定要制作{Normalize(Name)}吗？※聚魔装备（武器·盾）和聚魔装备（防具）的强化值都会减少10";
	}
}

public readonly record struct GripLevels(int Weapon, int Armor)
{
	public bool Valid => Weapon is >= 0 and <= 99 && Armor is >= 0 and <= 99;
	public int Available(int reserve) => Valid && reserve is >= 0 and <= 99
		? Math.Max(0, Math.Min(Weapon, Armor) - reserve) / 10 : 0;
	public bool CanStart(int reserve, uint observedDungeon, uint currentDungeon, long sampleAgeMs, bool sameAttempt, ulong sampledCharacter, ulong currentCharacter) =>
		observedDungeon == currentDungeon && GripVendor.For(currentDungeon).HasValue
		&& sameAttempt && sampledCharacter != 0 && sampledCharacter == currentCharacter && sampleAgeMs >= 0 && Available(reserve) > 0;
	public GripLevels After(int count) => new(Weapon - count * 10, Armor - count * 10);
}

public enum GripReceipt { Waiting, Received, Unexpected }

// Each attempt owns one budget. Never send a second confirmation while the
// first is pending, even if the dialog closes before the inventory update.
public sealed class GripBatch(GripLevels start, int reserve, int initialCount)
{
	public GripLevels Levels => start.After(Received);
	public int Received { get; private set; }
	public int ExpectedCount => initialCount + Received;
	public bool Pending { get; private set; }
	// The client can complete a validated menu selection before DDH sees Yes/No.
	// Each successful menu dispatch can account for at most one such receipt.
	private bool _menuSelected;
	public void RecordMenuSelection() => _menuSelected = true;
	public int Remaining(int currentReserve) => Levels.Available(Math.Max(reserve, currentReserve));

	// All four grip items stack to 999 on the CN client.
	public static bool HasBagSpace(int count, uint emptySlots) =>
		count >= 0 && (emptySlots > 0 || count % 999 != 0);

	public bool BeginConfirmation(int currentReserve, int inventory)
	{
		if (Pending || inventory < 0 || inventory != ExpectedCount || Remaining(currentReserve) <= 0) return false;
		Pending = true;
		return true;
	}

	public GripReceipt ObserveCount(int inventory, bool vendorClosed = false)
	{
		if (inventory == ExpectedCount) return GripReceipt.Waiting;
		if (inventory != ExpectedCount + 1 || (!Pending && !(_menuSelected && vendorClosed && Remaining(reserve) > 0)))
			return GripReceipt.Unexpected;
		_menuSelected = false;
		Received++;
		Pending = false;
		return GripReceipt.Received;
	}
}
