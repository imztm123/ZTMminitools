#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Xunit;

namespace FsdInteractionChecks;

public sealed unsafe class PriorityAggroTests
{
	[Fact]
	public void ForgivenDoubtIsNeverPulledByAnyModeInPilgrimsTraverse71To80()
	{
		foreach (var mode in Enum.GetValues<FarmingMode>())
		{
			for (int floor = 71; floor <= 80; floor++)
			{
				Assert.False(MobPullPolicy.CanInitiate(mode, 4, floor, 14200));
				Assert.Equal(AggroThreat.Lethal, PriorityAggroTargeting.Classify(4, floor, 14200));
			}
			Assert.True(MobPullPolicy.CanInitiate(mode, 4, 70, 14200));
			Assert.True(MobPullPolicy.CanInitiate(mode, 4, 81, 14200));
			Assert.True(MobPullPolicy.CanInitiate(mode, 3, 76, 14200));
			Assert.True(MobPullPolicy.CanInitiate(mode, 4, 76, 14199));
		}
		Assert.Equal(AggroThreat.Normal, PriorityAggroTargeting.Classify(4, 81, 14200));
		Assert.Equal(AggroThreat.Normal, PriorityAggroTargeting.Classify(3, 76, 14200));
	}

	[Theory]
	[InlineData(1, 6, 4981)]
	[InlineData(1, 109, 5366)]
	[InlineData(3, 84, 12212)]
	[InlineData(3, 94, 12224)]
	[InlineData(3, 97, 12226)]
	[InlineData(3, 32, 12146)]
	[InlineData(3, 69, 12195)]
	[InlineData(3, 79, 12205)]
	[InlineData(4, 65, 14180)]
	[InlineData(4, 71, 14200)]
	[InlineData(4, 79, 14200)]
	public void Instant_kill_beats_normal_even_at_full_hp(uint dungeon, int floor, uint name)
	{
		var ordinary = Mob(1);
		var lethal = Mob(name, 500000);
		var table = Objects(ordinary, lethal);
		Hater list = default;
		list.HaterCount = 2;
		list.Haters[0].EntityId = 1;
		list.Haters[1].EntityId = 2;
		Assert.Same(lethal, PriorityAggroTargeting.PickFromHaters(dungeon, floor, &list, table, out var rank));
		Assert.Equal(AggroThreat.Lethal, rank);
	}

	[Theory]
	[InlineData(1, 72, 5331)]
	[InlineData(1, 183, 5469)]
	[InlineData(3, 37, 12156)]
	[InlineData(3, 81, 12218)]
	[InlineData(4, 85, 14204)]
	[InlineData(4, 94, 14221)]
	[InlineData(1, 11, 4996)]
	[InlineData(1, 53, 4996)]
	[InlineData(1, 181, 5480)]
	[InlineData(2, 91, 7378)]
	[InlineData(2, 92, 7379)]
	[InlineData(2, 94, 7380)]
	[InlineData(3, 21, 12132)]
	[InlineData(3, 16, 12120)]
	[InlineData(3, 91, 12229)]
	[InlineData(3, 96, 12225)]
	[InlineData(4, 21, 8642)]
	[InlineData(4, 23, 14136)]
	[InlineData(4, 98, 14219)]
	public void Ranged_requires_matching_dungeon_and_floor(uint dungeon, int floor, uint name)
	{
		Assert.Equal(AggroThreat.Ranged, PriorityAggroTargeting.Classify(dungeon, floor, name));
		Assert.Equal(AggroThreat.Normal, PriorityAggroTargeting.Classify(dungeon % 4 + 1, floor, name));
		Assert.Equal(AggroThreat.Normal, PriorityAggroTargeting.Classify(dungeon, 0, name));
	}

	[Theory]
	[InlineData(3, 93, 12229, 12232)]
	[InlineData(3, 93, 12224, 12223)]
	[InlineData(4, 68, 14180, 14180)]
	[InlineData(4, 76, 14200, 14200)]
	public void Only_enmity_list_members_compete_by_current_hp_with_stable_ties(uint dungeon, int floor, uint name1, uint name2)
	{
		var unpulled = Mob(name1, 1);
		var high = Mob(name1, 5000);
		var low = Mob(name2, 2000);
		var table = Objects(unpulled, high, low);
		Hater list = default;
		list.HaterCount = 2;
		list.Haters[0].EntityId = 3;
		list.Haters[1].EntityId = 2;
		Assert.Same(low, PriorityAggroTargeting.PickFromHaters(dungeon, floor, &list, table, out _));
		((Fake)high).Hp = 2000;
		Assert.Same(high, PriorityAggroTargeting.PickFromHaters(dungeon, floor, &list, table, out _));
		list.Haters[0].EntityId = 2;
		list.Haters[1].EntityId = 3;
		Assert.Same(high, PriorityAggroTargeting.PickFromHaters(dungeon, floor, &list, table, out _));
		((Fake)low).Hp = 5;
		Assert.Same(low, PriorityAggroTargeting.PickFromHaters(dungeon, floor, &list, table, out _));
		Assert.Same(high, PriorityAggroTargeting.PickFromHaters(dungeon, floor, &list, table, out _, x => x != low));
		((Fake)low).Hp = 0;
		Assert.Same(high, PriorityAggroTargeting.PickFromHaters(dungeon, floor, &list, table, out _));
		list.HaterCount = 0;
		Assert.Null(PriorityAggroTargeting.PickFromHaters(dungeon, floor, &list, table, out _));
	}

	[Fact]
	public void Invalid_and_unreachable_targets_do_not_force_attacks()
	{
		var mob = Mob(12132, 700);
		var table = Objects(mob, Mob(1));
		Hater list = default;
		list.HaterCount = 3;
		list.Haters[0].EntityId = 1;
		list.Haters[1].EntityId = 2;
		list.Haters[2].EntityId = 99;
		Assert.Same(mob, PriorityAggroTargeting.PickFromHaters(3, 21, &list, table, out _));
		Assert.Null(PriorityAggroTargeting.PickFromHaters(3, 21, &list, table, out _, attackFrom: new Vector3(50,0,0), range: 25));
		Assert.Null(PriorityAggroTargeting.PickFromHaters(3, 23, &list, table, out _));
		Assert.Null(PriorityAggroTargeting.PickFromHaters(3, 30, &list, table, out _));
		Assert.Null(PriorityAggroTargeting.PickFromHaters(3, 21, &list, table, out _, _ => false));
		((Fake)mob).Dead = true;
		Assert.Null(PriorityAggroTargeting.PickFromHaters(3, 21, &list, table, out _));
		((Fake)mob).Dead = false;
		((Fake)mob).Targetable = false;
		Assert.Null(PriorityAggroTargeting.PickFromHaters(3, 21, &list, table, out var rank));
		Assert.Equal(AggroThreat.Normal, rank);
	}

	[Fact]
	public void Lethal_overrides_even_one_hp_ranged_in_both_orders()
	{
		Assert.True(PriorityAggroTargeting.Outranks(AggroThreat.Lethal, 100000, 2, AggroThreat.Ranged, 1, 1));
		Assert.False(PriorityAggroTargeting.Outranks(AggroThreat.Ranged, 1, 1, AggroThreat.Lethal, 100000, 2));
		Assert.False(PriorityAggroTargeting.Outranks(AggroThreat.Lethal, 0, 2, AggroThreat.Ranged, 1, 1));
	}

	[Fact]
	public void No_priority_between_repeated_spawn_bands_or_for_unlisted_enemies()
	{
		Assert.Equal(AggroThreat.Normal, PriorityAggroTargeting.Classify(1, 26, 4996));
		Assert.Equal(AggroThreat.Normal, PriorityAggroTargeting.Classify(1, 127, 5480));
		Assert.Equal(AggroThreat.Normal, PriorityAggroTargeting.Classify(1, 136, 5381));
		Assert.Equal(AggroThreat.Normal, PriorityAggroTargeting.Classify(3, 21, 99999));
		Assert.Equal(AggroThreat.Normal, PriorityAggroTargeting.Classify(4, 69, 14180));
	}

	[Theory]
	[InlineData(3, 81, 12212)]
	[InlineData(3, 84, 12218)]
	[InlineData(4, 85, 14204)]
	public void NeverPullBlacklistedButRetaliateWhenEngaged(uint dungeon, int floor, uint name)
	{
		foreach (var mode in Enum.GetValues<FarmingMode>())
		{
			Assert.False(MobPullPolicy.CanInitiate(mode, dungeon, floor, name));
			Assert.True(MobPullPolicy.CanInitiate(mode, 2, floor, name));
		}
		var attacker = Mob(name);
		var objects = Objects(attacker);
		Hater list = default;
		Assert.Null(PriorityAggroTargeting.PickFromHaters(dungeon, floor, &list, objects, out _));
		list.HaterCount = 1;
		list.Haters[0].EntityId = 1;
		Assert.Same(attacker, PriorityAggroTargeting.PickFromHaters(dungeon, floor, &list, objects, out _));
	}

	[Fact]
	public void PreferSafePullsBeforeComparingRoomAndDistance()
	{
		var safe = new EnemyChaseCandidateRank(3, 500, 10, AggroThreat.Normal);
		var ranged = new EnemyChaseCandidateRank(1, 100, 5, AggroThreat.Ranged);
		var lethal = new EnemyChaseCandidateRank(0, 1, 1, AggroThreat.Lethal);
		Assert.True(EnemyChaseTopologyRanking.IsBetter(safe, ranged));
		Assert.True(EnemyChaseTopologyRanking.IsBetter(ranged, lethal));
		Assert.False(EnemyChaseTopologyRanking.IsBetter(lethal, safe));
		Assert.True(EnemyChaseTopologyRanking.IsBetter(ranged with { GraphHops = 0 }, ranged));
	}

	[Theory]
	[InlineData(2566)]
	[InlineData(14264)]
	[InlineData(14265)]
	[InlineData(14266)]
	public void LethalBeforeMimicsThenRangedThenOrdinary(uint mimicId)
	{
		var normal = Mob(1);
		var ranged = Mob(12229, 20);
		var mimic = Mob(mimicId, 500);
		var lethal = Mob(12224, 1000);
		var objects = Objects(normal, ranged, mimic, lethal);
		Hater list = default;
		for (int i = 0; i < 4; i++) list.Haters[i].EntityId = (uint)i + 1;
		list.HaterCount = 4;
		Assert.Same(lethal, PriorityAggroTargeting.PickFromHaters(3, 93, &list, objects, out _));
		list.HaterCount = 3;
		Assert.Same(mimic, PriorityAggroTargeting.PickFromHaters(3, 93, &list, objects, out _));
		list.HaterCount = 2;
		Assert.Same(ranged, PriorityAggroTargeting.PickFromHaters(3, 93, &list, objects, out _));
		list.HaterCount = 1;
		Assert.Null(PriorityAggroTargeting.PickFromHaters(3, 93, &list, objects, out _)); // regular selection takes over
	}

	private static IBattleNpc Mob(uint name, uint hp = 1)
	{
		var actor = DispatchProxy.Create<IBattleNpc, Fake>();
		((Fake)actor).NameId = name;
		((Fake)actor).Hp = hp;
		return actor;
	}

	private static IObjectTable Objects(params IBattleNpc[] actors)
	{
		var table = DispatchProxy.Create<IObjectTable, Fake>();
		for (int i = 0; i < actors.Length; ++i)
			((Fake)table).Actors[(uint)i + 1] = actors[i];
		return table;
	}

	public class Fake : DispatchProxy
	{
		public readonly Dictionary<uint, IBattleNpc> Actors = new();
		public uint NameId, Hp;
		public bool Dead, Targetable = true;

		protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
		{
			"SearchByEntityId" => Actors.GetValueOrDefault((uint)args![0]!),
			"get_ObjectKind" => ObjectKind.BattleNpc,
			"get_SubKind" => (byte)5,
			"get_NameId" => NameId,
			"get_CurrentHp" => Hp,
			"get_IsDead" => Dead,
			"get_IsTargetable" => Targetable,
			"get_Position" => Vector3.Zero,
			_ => throw new NotSupportedException(method?.Name)
		};
	}
}
