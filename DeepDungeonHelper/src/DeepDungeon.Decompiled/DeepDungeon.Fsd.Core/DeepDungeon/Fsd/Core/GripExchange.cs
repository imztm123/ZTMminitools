#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace DeepDungeon.Fsd.Core;

// MenuIndex is zero-based. A slot number alone never authorizes a purchase.
public readonly record struct GripVendor(uint NpcId, int MenuIndex, uint ItemId, string Name, int AetherpoolCost = 10)
{
	public static GripVendor? For(uint dungeonId) => dungeonId switch
	{
		1 => new(1017338, 2, 23165, "聚魔柄", 10),
		2 => new(1025848, 2, 23166, "天之聚魔柄", 10),
		3 => new(1044503, 2, 38943, "正统聚魔柄", 10),
		4 => new(1054944, 3, 47098, "光耀聚魔柄", 10),
		_ => null
	};

	public static string Normalize(string text) => string.Concat(text.ToLowerInvariant().Replace("（", "(").Replace("）", ")").Replace("？", "?")
        .Replace("朝聖巡禮路","朝圣交错路").Replace("等級", "等级").Replace("層", "层").Replace("宮", "宫").Replace("優", "优").Replace("錯","错").Replace("聖","圣").Replace("•","·").Replace("‧","·")
        .Replace("製作", "制作").Replace("確定", "确定").Replace("嗎", "吗").Replace("正統", "正统")
        .Replace("裝備", "装备").Replace("強化", "强化").Replace("減少", "减少").Replace("會", "会")
        .Replace("・", "·").Where(c =>
		!char.IsWhiteSpace(c) && c is not ('\u200b' or '\ufeff' or '“' or '”' or '「' or '」' or '『' or '』' or '《' or '》' or '"')));

	// The client language, not the DDH display language, determines the actual dialogue.
	private string? EnglishAction => ItemId switch
	{
		23165 => "Forge an aetherpool grip",
		23166 => "Forge an empyrean aetherpool grip",
		38943 => "Synthesize an Orthos aetherpool grip",
		47098 => "Forge an illumed aetherpool grip",
		_ => null
	};

    // MenuIndex is only a catalog hint. Progress and optional exchanges can
    // change the displayed order. Never fall back to a guessed index.
    public int FindMenuIndex(IReadOnlyList<string> labels, bool english = false)
    {
        if (EnglishAction == null || string.IsNullOrWhiteSpace(Name)) return -1;
        string expected = english ? Normalize(EnglishAction + ".") : "制作" + Normalize(Name);
        int found = -1;
        for (int i=0; i<labels.Count; i++)
        {
            if (Normalize(labels[i]) != expected) continue;
            if (found >= 0) return -1;
            found=i;
        }
        return found;
    }

    public bool MatchesMenu(IReadOnlyList<string> labels, bool english = false) =>
        FindMenuIndex(labels, english) >= 0;

    // CtsDdd1Reward_00823:13, CtsDdd2Reward_00826:12, CtsDdd3Reward_00819:16, CtsDdd4Reward_00944:16.
    public string ExpectedPrompt(bool english)
    {
        if (!english) return $"确定要制作{Name}吗？※聚魔装备（武器·盾）和聚魔装备（防具）的强化值都会减少{AetherpoolCost}。";
        string gear = ItemId switch { 23166 => "empyrean ", 47098 => "illumed ", _ => "" };
        return $"{EnglishAction}?※The strength of your {gear}aetherpool arm and armor will be reduced by {AetherpoolCost}.";
    }

    public bool MatchesPrompt(string prompt, bool english = false)
    {
        if (EnglishAction == null || AetherpoolCost <= 0 || string.IsNullOrWhiteSpace(prompt)) return false;
        string text = Normalize(prompt);
        if (text == Normalize(ExpectedPrompt(english))) return true;
        if (english) return false;
        string start = $"确定要制作{Normalize(Name)}吗?";
        if (!text.StartsWith(start, StringComparison.Ordinal)) return false;
        string gear = text[start.Length..];
        if (gear.StartsWith('※')) gear = gear[1..];
        string area = ItemId switch { 23165 => "死者宫殿", 23166 => "天之御柱", 38943 => "正统优雷卡", _ => "朝圣交错路" };
        foreach (string prefix in new[] { area + "的", "深层迷宫的" })
            if (gear.StartsWith(prefix, StringComparison.Ordinal)) { gear = gear[prefix.Length..]; break; }
        if (gear.EndsWith('。')) gear = gear[..^1];
        const string both = "聚魔装备(武器·盾)和聚魔装备(防具)的强化";
        return gear == both + $"等级会减少{AetherpoolCost}" || gear == both + $"值会减少{AetherpoolCost}" ||
            gear == both + $"等级都会减少{AetherpoolCost}" || gear == both + $"值都会减少{AetherpoolCost}";
    }

}

public readonly record struct GripLevels(int Weapon, int Armor)
{
	public bool Valid => Weapon is >= 0 and <= 99 && Armor is >= 0 and <= 99;
	public int Available(int reserve, int cost = 10) => cost > 0 && Valid && reserve is >= 0 and <= 99
		? Math.Max(0, Math.Min(Weapon, Armor) - reserve) / cost : 0;
	public bool CanStart(int reserve, uint observedDungeon, uint currentDungeon, long sampleAgeMs, bool sameAttempt, ulong sampledCharacter, ulong currentCharacter) =>
		observedDungeon == currentDungeon && GripVendor.For(currentDungeon) is { } vendor
		&& sameAttempt && sampledCharacter != 0 && sampledCharacter == currentCharacter && sampleAgeMs >= 0 && Available(reserve, vendor.AetherpoolCost) > 0;
	public GripLevels After(int count, int cost = 10) => new(Weapon - count * cost, Armor - count * cost);
}

public enum GripReceipt { Waiting, Received, Unexpected }

// Each attempt owns one budget. Never send a second confirmation while the
// first is pending, even if the dialog closes before the inventory update.
public sealed class GripBatch(GripLevels start, int reserve, int initialCount, int cost = 10)
{
	public GripLevels Levels => start.After(Received, cost);
	public int Received { get; private set; }
	public int ExpectedCount => initialCount + Received;
	public bool Pending { get; private set; }
	// The client can complete a validated menu selection before DDH sees Yes/No.
	// Each successful menu dispatch can account for at most one such receipt.
	private bool _menuSelected;
	public void RecordMenuSelection() => _menuSelected = true;
	public int Remaining(int currentReserve) => Levels.Available(Math.Max(reserve, currentReserve), cost);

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
