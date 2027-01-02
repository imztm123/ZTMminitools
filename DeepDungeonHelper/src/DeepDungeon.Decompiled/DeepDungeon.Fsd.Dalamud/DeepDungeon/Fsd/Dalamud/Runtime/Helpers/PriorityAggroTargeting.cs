#nullable enable
using System;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

internal enum AggroThreat { Normal, Ranged, Mimic, Lethal }

internal static class PriorityAggroTargeting
{
	internal static bool IsMimic(uint nameId) => nameId is 2566 or 14264 or 14265 or 14266;

	internal static bool MimicNearby(Vector3 player, Vector3 destination) =>
		MimicNearby(player, destination, Service.GameObjects);

	internal static bool MimicNearby(Vector3 player, Vector3 destination, System.Collections.Generic.IEnumerable<IGameObject> actors)
	{
		foreach (var obj in actors)
			if (obj is IBattleNpc mob && mob.SubKind == 5 && IsMimic(mob.NameId)
				&& !mob.IsDead && mob.CurrentHp > 0
				&& FlexibleDynamicOffsetPolicy.MimicThreatens(player, destination, mob.Position)) return true;
		return false;
	}

	// Risk is minimized when pulling, maximized only among enemies already on the enmity list.
	internal static AggroThreat PullRisk(RunContext? context, uint nameId) =>
		context == null || context.Duty.IsBossFloor ? AggroThreat.Normal
			: PullRisk(context.Duty.DungeonId, context.Duty.Floor, nameId);

    internal static AggroThreat PullRisk(uint dungeon,int floor,uint nameId,string? name=null) =>
        dungeon==3 && floor>0 && MobPullPolicy.OrthosHighRiskRanged(nameId,name)
            ? AggroThreat.Lethal : Classify(dungeon,floor,nameId);

	// CN BNpcName row IDs. 14180 is both ranged and lethal, so it takes the lethal rank.
	internal static AggroThreat Classify(uint dungeon, int floor, uint nameId) =>
		(dungeon, floor, nameId) switch
		{
			(>= 1 and <= 4, > 0, _) when IsMimic(nameId) => AggroThreat.Mimic,
			// 死者宫殿
			(1, >= 1 and <= 3, 5479) => AggroThreat.Ranged, // 地宫元精
			(1, >= 6 and <= 9, 4981) => AggroThreat.Lethal, // 地宫黄蜂
			(1, >= 11 and <= 13, 4996) => AggroThreat.Ranged, // 地宫软糊怪
			(1, >= 25 and <= 28, 5005) => AggroThreat.Ranged, // 地宫魔石精
			(1, >= 34 and <= 38, 5017) => AggroThreat.Ranged, // 噩梦之眼
			(1, >= 36 and <= 39, 5019) => AggroThreat.Ranged, // 噩梦鬼鱼
			(1, >= 36 and <= 39, 5020) => AggroThreat.Ranged, // 噩梦行吟诗人
			(1, >= 41 and <= 49, 5026) => AggroThreat.Ranged, // 噩梦巨蝇
			(1, >= 51 and <= 53, 4996) => AggroThreat.Ranged, // 地宫软糊怪
			(1, >= 53 and <= 56, 5301) => AggroThreat.Ranged, // 地宫小魔精
			(1, >= 57 and <= 59, 5303) => AggroThreat.Ranged, // 地宫夺魂魔
			(1, >= 57 and <= 59, 5305) => AggroThreat.Ranged, // 地宫上级恶魔
			(1, >= 81 and <= 85, 5335) => AggroThreat.Ranged, // 地宫瓦魔蛾幼虫
			(1, >= 101 and <= 103, 5480) => AggroThreat.Ranged, // 深宫元精
			(1, >= 106 and <= 109, 5366) => AggroThreat.Lethal, // 深宫黄蜂
			(1, >= 111 and <= 115, 5381) => AggroThreat.Ranged, // 深宫软糊怪
			(1, >= 111 and <= 116, 5375) => AggroThreat.Ranged, // 深宫粘液怪
			(1, >= 121 and <= 125, 5390) => AggroThreat.Ranged, // 深宫魔石精
			(1, >= 131 and <= 135, 5399) => AggroThreat.Ranged, // 深宫百目妖
			(1, >= 131 and <= 139, 5402) => AggroThreat.Ranged, // 深宫冥鬼之眼
			(1, >= 136 and <= 139, 5404) => AggroThreat.Ranged, // 深宫鬼鱼
			(1, >= 136 and <= 139, 5405) => AggroThreat.Ranged, // 深宫行吟诗人
			(1, >= 141 and <= 145, 5412) => AggroThreat.Ranged, // 深宫巨虻
			(1, >= 151 and <= 154, 5381) => AggroThreat.Ranged, // 深宫软糊怪
			(1, >= 153 and <= 156, 5437) => AggroThreat.Ranged, // 深宫魔力罐
			(1, >= 155 and <= 159, 5431) => AggroThreat.Ranged, // 深宫小恶魔
			(1, >= 156 and <= 159, 5433) => AggroThreat.Ranged, // 深宫夺魂魔
			(1, >= 157 and <= 159, 5434) => AggroThreat.Ranged, // 深宫上级恶魔
			(1, >= 181 and <= 185, 5480) => AggroThreat.Ranged, // 深宫元精
			(1, >= 181 and <= 185, 5463) => AggroThreat.Ranged, // 深宫瓦魔蛾幼虫
			(1, >= 191 and <= 194, 5472) => AggroThreat.Ranged, // 深宫寒冰陷阱草
			(1, >= 194 and <= 197, 5473) => AggroThreat.Ranged, // 深宫幽鬼之眼
			(1, >= 71 and <= 80, 5331) or (1, >= 176 and <= 185, 5459) => AggroThreat.Ranged, // 安祖
			(1, >= 81 and <= 99, 5344) or (1, >= 181 and <= 199, 5470) => AggroThreat.Ranged, // 奇美拉、加姆
			(1, >= 181 and <= 199, 5469) => AggroThreat.Ranged, // 深宫瓦魔蛾
			// 天之御柱
			(2, >= 11 and <= 13, 7276) => AggroThreat.Ranged, // 天之滴
			(2, >= 15 and <= 17, 7280) => AggroThreat.Ranged, // 天之阿帕斯
			(2, >= 21 and <= 22, 7288) => AggroThreat.Ranged, // 天之鬼火
			(2, >= 21 and <= 25, 7290) => AggroThreat.Ranged, // 天之陀鲁婆
			(2, >= 22 and <= 25, 7291) => AggroThreat.Ranged, // 天之赛太岁
			(2, >= 36 and <= 39, 7313) => AggroThreat.Ranged, // 天之土偶
			(2, >= 41 and <= 43, 7315) => AggroThreat.Ranged, // 天之岩石
			(2, >= 47 and <= 49, 7322) => AggroThreat.Ranged, // 天之物岩
			(2, >= 52 and <= 55, 7330) => AggroThreat.Ranged, // 天之金刚铃
			(2, >= 54 and <= 56, 7332) => AggroThreat.Ranged, // 天之圆石
			(2, >= 57 and <= 59, 7336) => AggroThreat.Ranged, // 天之无厘头
			(2, >= 64 and <= 67, 7344) => AggroThreat.Ranged, // 天之毒芹
			(2, >= 75 and <= 78, 7358) => AggroThreat.Ranged, // 天之豆腐
			(2, >= 91 and <= 94, 7378 or 7379 or 7380) => AggroThreat.Ranged, // 天之肉人
			(2, >= 96 and <= 99, 7387) => AggroThreat.Ranged, // 天之前鬼
			// 正统优雷卡
			(3, >= 1 and <= 2, 12112) => AggroThreat.Ranged, // 正统小魔精
			(3, >= 6 and <= 7, 12118) => AggroThreat.Ranged, // 正统水元精
			(3, >= 7 and <= 9, 12114) => AggroThreat.Ranged, // 正统幽鬼之眼
			(3, >= 13 and <= 15, 12121) => AggroThreat.Ranged, // 正统微型系统
			(3, >= 16 and <= 17, 12120) => AggroThreat.Ranged, // 正统系统β
			(3, >= 21 and <= 22, 12132) => AggroThreat.Ranged, // 正统破坏者
			(3, >= 24 and <= 25, 12134) => AggroThreat.Ranged, // 正统机甲
			(3, >= 32 and <= 35, 12146) => AggroThreat.Lethal, // 正统蜘蛛
			(3, >= 43 and <= 46, 12169) => AggroThreat.Ranged, // 正统赫德提特
			(3, >= 47 and <= 49, 12161) => AggroThreat.Ranged, // 正统阿帕斯
			(3, >= 51 and <= 59, 12180) => AggroThreat.Ranged, // 正统冰元精
			(3, >= 61 and <= 69, 12195) => AggroThreat.Lethal, // 正统忍者
			(3, >= 71 and <= 79, 12205) => AggroThreat.Lethal, // 正统女忍
			(3, >= 84 and <= 89, 12222) => AggroThreat.Ranged, // 正统深渊
			(3, >= 85 and <= 89, 12216) => AggroThreat.Ranged, // 正统冥鬼之眼
			(3, >= 91 and <= 93, 12229) => AggroThreat.Ranged, // 正统系统α
			(3, >= 91 and <= 95, 12224) => AggroThreat.Lethal, // 正统系统γ
			(3, >= 91 and <= 98, 12223) => AggroThreat.Lethal, // 正统无人机
			(3, >= 93 and <= 95, 12232) => AggroThreat.Ranged, // 正统浮游炮主板
			(3, >= 1 and <= 9, 12116) => AggroThreat.Ranged, // 正统浮灵
			(3, > 0, 12322 or 12323 or 12324) => AggroThreat.Lethal, // 危险怪
			(3, >= 36 and <= 39, 12156) => AggroThreat.Ranged, // 正统疫虫
			(3, >= 71 and <= 75, 12199) => AggroThreat.Ranged, // 正统独角兽
			(3, >= 81 and <= 89, 12212) => AggroThreat.Lethal, // 正统百目妖
			(3, >= 81 and <= 89, 12210 or 12217 or 12218 or 12220) => AggroThreat.Ranged, // 深瞳、铁面腐尸、卡托布莱帕斯、幽灵
			(3, >= 85 and <= 89, 12211) => AggroThreat.Ranged, // 地生人，高低差时会放范围攻击
			(3, >= 93 and <= 95, 12230) => AggroThreat.Lethal, // 正统扎戈斧龙
			(3, >= 95 and <= 98, 12227) => AggroThreat.Lethal, // 正统整备工
			(3, >= 96 and <= 98, 12226) => AggroThreat.Lethal, // 正统恐慌装甲
			(3, >= 95 and <= 98, 12225 or 12235) => AggroThreat.Ranged, // 米特里达梯、杜尔迦
			// 朝圣交错路
			// Include charges and ranged mechanics that still hit at the configured offset.
			(4, >= 1 and <= 9, 14101 or 14104 or 14106 or 14107) => AggroThreat.Ranged, // 石莲猬、苔菇、杀人蜂、铁线莲
			(4, >= 11 and <= 19, 14123 or 14115 or 14118) => AggroThreat.Ranged, // 绿雕、蠢笨、违命
			(4, >= 21 and <= 29, 14129 or 14138 or 14133) => AggroThreat.Ranged, // 残忍、狭隘、魔像
			(4, >= 31 and <= 39, 14149 or 14139) => AggroThreat.Ranged, // 石狮、石兵
			(4, >= 31 and <= 39, 14143) => AggroThreat.Lethal, // 偏见
			(4, >= 41 and <= 49, 14161 or 14158) => AggroThreat.Ranged, // 兵装、蚁狮
			(4, >= 51 and <= 59, 14169 or 14174) => AggroThreat.Ranged, // 巨蜥、怒嚎
			(4, >= 61 and <= 69, 14179 or 14181) => AggroThreat.Ranged, // 主见、怨恨
			(4, >= 71 and <= 79, 14194) => AggroThreat.Ranged, // 食岩狼
			(4, >= 81 and <= 89, 14204 or 14205 or 14206) => AggroThreat.Ranged, // 卡玛、巴尔、骑兵
			(4, >= 91 and <= 99, 14224 or 14221) => AggroThreat.Ranged, // 食人花、破坏本能
			(4, >= 21 and <= 23, 8642 or 14136) => AggroThreat.Ranged, // 得到宽恕的贿赂
			(4, >= 24 and <= 25, 14137) => AggroThreat.Ranged, // 交错路冰海天使
			(4, >= 37 and <= 39, 14145) => AggroThreat.Ranged, // 得到宽恕的暴躁
			_ when MobPullPolicy.IsForgivenDoubt(dungeon, floor, nameId) => AggroThreat.Lethal, // 得到宽恕的怀疑
			(4, >= 65 and <= 68, 14180) => AggroThreat.Lethal, // 交错路蜂后
			(4, >= 81 and <= 83, 14210) => AggroThreat.Ranged, // 交错路异豺
			(4, >= 84 and <= 86, 14213) => AggroThreat.Ranged, // 召引上级恶魔
			(4, >= 84 and <= 86, 14207) => AggroThreat.Ranged, // 召引梦魔
			(4, >= 91 and <= 98, 14219) => AggroThreat.Ranged, // 召引梦祸
			_ => AggroThreat.Normal
		};

	// Rank before absolute HP. A stable entity ID avoids retargeting on equal HP.
	internal static bool Outranks(AggroThreat rank, uint hp, uint id, AggroThreat bestRank, uint bestHp, uint bestId)
	{
		if (hp == 0 || rank == AggroThreat.Normal) return false;
		if (rank != bestRank) return rank > bestRank;
		return hp < bestHp || (hp == bestHp && id < bestId);
	}

	internal static unsafe IBattleNpc? Pick(RunContext? context, out AggroThreat threat,
		Func<IBattleChara, bool>? eligible = null, Vector3? attackFrom = null, float range = 0, bool includeOrdinary = false)
	{
		threat = AggroThreat.Normal;
		if (context == null || context.Duty.IsBossFloor) return null;
		var ui = UIState.Instance();
		if (ui == null) return null;
		return PickFromHaters(context.Duty.DungeonId, context.Duty.Floor, &ui->Hater, Service.GameObjects,
			out threat, eligible, context, attackFrom, range, includeOrdinary);
	}

	// Inspect only the player's existing enmity list. Never promote an unpulled mob.
	internal static unsafe IBattleNpc? PickFromHaters(uint dungeon, int floor, Hater* haters, IObjectTable objects,
		out AggroThreat threat, Func<IBattleChara, bool>? eligible = null, RunContext? context = null,
		Vector3? attackFrom = null, float range = 0, bool includeOrdinary = false)
	{
		threat = AggroThreat.Normal;
		if (haters == null || objects == null || DeepDungeonFloorClassifier.Classify(dungeon, floor) != DeepDungeonFloorKind.Mob)
			return null;
		IBattleNpc? best = null;
		uint bestHp = uint.MaxValue;
		uint bestId = uint.MaxValue;
		int count = Math.Clamp((int)haters->HaterCount, 0, haters->Haters.Length);
		for (int i = 0; i < count; i++)
		{
			uint id = haters->Haters[i].EntityId;
			if (id == 0 || objects.SearchByEntityId(id) is not IBattleNpc mob
				|| mob.ObjectKind != ObjectKind.BattleNpc || mob.SubKind != 5 || !mob.IsTargetable || mob.IsDead
				|| !CombatTargetingHelpers.IsFighting(mob))
				continue;
			var rank = Classify(dungeon, floor, mob.NameId);
			uint hp = mob.CurrentHp;
			if (rank == AggroThreat.Normal)
			{
				// Escape-only targeting cannot fall through to the normal pull selector.
				if (!includeOrdinary || hp == 0 || threat != AggroThreat.Normal ||
					hp > bestHp || (hp == bestHp && id >= bestId)) continue;
			}
			else if (!Outranks(rank, hp, id, threat, bestHp, bestId)) continue;
			if (eligible != null && !eligible(mob)) continue;
			// Navigation may pursue a distant target. Combat output must respect range and sight.
			if (attackFrom is Vector3 origin && (context?.IsCombatTargetSuppressed(mob.GameObjectId) == true
				|| !CombatPositionNavigation.CheckAttack(origin, mob.Position, range).Allowed))
				continue;
			threat = rank;
			bestHp = hp;
			bestId = id;
			best = mob;
		}
		return best;
	}
}
