#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-24.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Linq;
using System.Collections.Generic;

namespace DeepDungeon.Fsd.Runtime;

public readonly record struct GenericRecoveryPotionOption(uint ItemId, string Name, string Hint);

public static class GenericRecoveryPotionCatalog
{
	public const uint DefaultGenericRecoveryPotionItemId = 47701u;

	public static IReadOnlyList<GenericRecoveryPotionOption> Options => L10n.English ? OptionsEn : L10n.Traditional ? OptionsTw.Value : OptionsZh;
	private static readonly IReadOnlyList<GenericRecoveryPotionOption> OptionsZh = Array.AsReadOnly(new[]
	{
		new GenericRecoveryPotionOption(4551u, "恢复药", "死宫 1–10 层"),
		new GenericRecoveryPotionOption(4552u, "高级恢复药", "死宫 11–20 层"),
		new GenericRecoveryPotionOption(4553u, "超级恢复药", "死宫 21–30 层"),
		new GenericRecoveryPotionOption(4554u, "特级恢复药", "死宫 31–40 层"),
		new GenericRecoveryPotionOption(13637u, "顶级恢复药", "死宫 41 层起"),
		new GenericRecoveryPotionOption(23167u, "上级恢复药", "天宫"),
		new GenericRecoveryPotionOption(38956u, "殊级恢复药", "正统优雷卡"),
		new GenericRecoveryPotionOption(DefaultGenericRecoveryPotionItemId, "逸级恢复药", "妖宫等 · 默认")
	});
    private static readonly Lazy<IReadOnlyList<GenericRecoveryPotionOption>> OptionsTw = new(() =>
        Array.AsReadOnly(OptionsZh.Select(x => new GenericRecoveryPotionOption(x.ItemId,
            L10n.ToTraditional(x.Name), L10n.ToTraditional(x.Hint))).ToArray()));
	private static readonly IReadOnlyList<GenericRecoveryPotionOption> OptionsEn = Array.AsReadOnly(new[]
	{
		new GenericRecoveryPotionOption(4551u, "Potion", "Palace 1–10"),
		new GenericRecoveryPotionOption(4552u, "Hi-Potion", "Palace 11–20"),
		new GenericRecoveryPotionOption(4553u, "X-Potion", "Palace 21–30"),
		new GenericRecoveryPotionOption(4554u, "Mega-Potion", "Palace 31–40"),
		new GenericRecoveryPotionOption(13637u, "Max-Potion", "Palace 41+"),
		new GenericRecoveryPotionOption(23167u, "Super-Potion", "Heaven"),
		new GenericRecoveryPotionOption(38956u, "Hyper-Potion", "Eureka Orthos"),
		new GenericRecoveryPotionOption(DefaultGenericRecoveryPotionItemId, "Ultra-Potion", "Traverse etc. · default")
	});

	public static uint NormalizeGenericRecoveryPotionItemId(uint itemId)
	{
		for (int i = 0; i < Options.Count; i++)
		{
			if (Options[i].ItemId == itemId)
			{
				return itemId;
			}
		}
		return DefaultGenericRecoveryPotionItemId;
	}

	public static int IndexOf(uint itemId)
	{
		uint normalized = NormalizeGenericRecoveryPotionItemId(itemId);
		for (int i = 0; i < Options.Count; i++)
		{
			if (Options[i].ItemId == normalized)
			{
				return i;
			}
		}
		return Options.Count - 1;
	}

	public static GenericRecoveryPotionOption GetOption(uint itemId)
	{
		uint normalized = NormalizeGenericRecoveryPotionItemId(itemId);
		for (int i = 0; i < Options.Count; i++)
		{
			if (Options[i].ItemId == normalized)
			{
				return Options[i];
			}
		}
		return Options[Options.Count - 1];
	}
}
