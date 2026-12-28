#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-24.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
namespace DeepDungeon.Fsd.Runtime;

public enum FloorItemUsePurpose
{
	Automatic = 0,
	GoldChestOvercap = 1,
	SilverChestOvercap = 2,
	NaturalReveal = 4,
	NaturalPoisonfruit = 6,
	NaturalPassageMazeroot = 7,
	BossSerenity = 9,
	FloorClear = 10,
	BossDemiclone = 11,
	SpeedLevelingDemiclone = 12,
	EurekaOrthosStormsEmergency = 13,
    ConfiguredStone = 14
}
