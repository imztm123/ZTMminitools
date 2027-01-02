#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime;
using MasterPlayer.MechanicRuntime;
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

    [Fact]
    public void Orthos97_avoids_drone_on_item_ban_but_responds_to_live_aggro()
    {
        var drone = Mob(12223,300);
        var other = Mob(12233,100);
        var table = Objects(drone,other);
        bool Excluded(IBattleChara mob) => MobPullPolicy.AvoidUnhealableDrone(3,97,mob.NameId,true);
        ((Fake)drone).InCombat=false;
        ((Fake)other).InCombat=false;
        Assert.Same(other,EnemyChaseHelper.PickQuotaFallback(new[]{drone,other},Vector3.Zero,Excluded,_=>true,0));
        Hater list = default;
        list.Haters[0].EntityId=1;
        list.HaterCount=1;
        Assert.Null(PriorityAggroTargeting.PickFromHaters(3,97,&list,table,out _));
        ((Fake)drone).InCombat=true;
        Assert.Same(drone,PriorityAggroTargeting.PickFromHaters(3,97,&list,table,out var threat));
        Assert.Equal(AggroThreat.Lethal,threat);
    }

	[Fact]
	public void Floor74_wolf_cannot_interrupt_a_fight_until_engaged_and_on_own_enmity_list()
	{
		Assert.False(MobPullPolicy.CanInitiate(FarmingMode.DeepProgression, 4, 74, 14194));
		var current = Mob(1, 100);
		var wolf = Mob(14194, 300);
		var table = Objects(current, wolf);
		Hater list = default;
		list.Haters[0].EntityId = 1;
		list.Haters[1].EntityId = 2;
		list.HaterCount = 1;
		Assert.Null(PriorityAggroTargeting.PickFromHaters(4, 74, &list, table, out _));

		// A stale list row alone must not authorize retaliation.
		list.HaterCount = 2;
		((Fake)wolf).InCombat = false;
		Assert.Null(PriorityAggroTargeting.PickFromHaters(4, 74, &list, table, out _));
		((Fake)wolf).InCombat = true;
		Assert.Same(wolf, PriorityAggroTargeting.PickFromHaters(4, 74, &list, table, out var rank));
		Assert.Equal(AggroThreat.Ranged, rank);
	}

	[Fact]
	public void Quota_override_prefers_any_ordinary_enemy_then_nearest_excluded_and_never_suppressed()
	{
		var far = Mob(14200);
		var near = Mob(14194);
		var normal = Mob(1);
		((Fake)far).Position = new Vector3(9, 0, 0);
		((Fake)near).Position = new Vector3(2, 0, 0);
		((Fake)normal).Position = new Vector3(20, 0, 0);
		var mobs = new[] { far, near, normal };
		bool Excluded(IBattleChara mob) => !MobPullPolicy.CanInitiate(FarmingMode.DeepProgression, 4, 74, mob.NameId);
		Assert.Same(normal, EnemyChaseHelper.PickQuotaFallback(mobs, Vector3.Zero, Excluded, _ => true, 0));
		Assert.Null(EnemyChaseHelper.PickQuotaFallback(mobs, Vector3.Zero, Excluded, m => m != normal, 0));
		((Fake)normal).Dead = true;
		Assert.Same(near, EnemyChaseHelper.PickQuotaFallback(mobs, Vector3.Zero, Excluded, _ => true, 0));
		Assert.Same(far, EnemyChaseHelper.PickQuotaFallback(mobs, Vector3.Zero, Excluded, m => m != near, 0));
		Assert.Null(EnemyChaseHelper.PickQuotaFallback(mobs, Vector3.Zero, Excluded, _ => false, 0));
	}

	[Theory]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(3)]
	[InlineData(4)]
	public void Progression_withholds_flight_without_disabling_other_modes(uint dungeon)
	{
		Assert.False(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(dungeon, 5, FarmingMode.DeepProgression));
		Assert.True(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(dungeon, 4, FarmingMode.DeepProgression));
		Assert.True(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(dungeon, 5, FarmingMode.Hoard));
	}

	[Fact]
	public void Stale_clearing_target_is_never_reused_in_combat_or_after_the_passage_opens()
	{
		var duty = new DutyState();
		typeof(DutyState).GetProperty(nameof(DutyState.DungeonId))!.SetValue(duty, 4u);
		typeof(DutyState).GetProperty(nameof(DutyState.Floor))!.SetValue(duty, (byte)74);
		using var ctx = new RunContext(DispatchProxy.Create<IEncounterSource, Fake>(), new FsdSettings(), duty,
			new DetailedMapRunSnapshot(DetailedMapRuntimePolicy.PalantirOnly, null, null));
		var mob = Mob(14200); // never initiate Forgiven Doubt in ordinary selection
		((Fake)mob).InCombat = false;
		ctx.ClearingTargetId = mob.GameObjectId;
		Assert.False(ctx.MayAttackClearingTarget(mob, false, false));
		ctx.LastResortTargetId = mob.GameObjectId;
		Assert.True(ctx.MayAttackClearingTarget(mob, false, false));
		Assert.False(ctx.MayAttackClearingTarget(mob, true, false));
		Assert.False(ctx.MayAttackClearingTarget(mob, false, true));
		Assert.False(ctx.IsNewCombatTargetAllowed(mob));
		ctx.SuppressCombatTarget(mob.GameObjectId);
		Assert.False(ctx.MayAttackClearingTarget(mob, false, false));
		var ordinary = Mob(1);
		((Fake)ordinary).InCombat = false;
		Assert.True(ctx.MayAttackClearingTarget(ordinary, false, false));
		Assert.False(ctx.MayAttackClearingTarget(ordinary, true, false));
		Assert.False(ctx.MayAttackClearingTarget(ordinary, false, true));
	}

	[Theory]
	[InlineData(2566)]
	[InlineData(14264)]
	[InlineData(14265)]
	[InlineData(14266)]
	public void Live_mimic_blocks_raising_even_when_another_mob_is_targeted(uint mimicId)
	{
		var mimic = Mob(mimicId);
		var npc = (Fake)mimic;
		npc.InCombat = false;
		npc.Targetable = false;
		npc.Position = new Vector3(8, 0, 0);
		var actors = new[] { Mob(1), mimic };
		Assert.True(PriorityAggroTargeting.MimicNearby(Vector3.Zero, Vector3.One, actors));
		npc.Position = new Vector3(70, 0, 0);
		Assert.False(PriorityAggroTargeting.MimicNearby(Vector3.Zero, Vector3.One, actors));
		Assert.True(PriorityAggroTargeting.MimicNearby(Vector3.Zero, npc.Position, actors));
		npc.Dead = true;
		Assert.False(PriorityAggroTargeting.MimicNearby(Vector3.Zero, npc.Position, actors));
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

	[Fact]
    public void Hoard_permission_is_scoped_to_one_ordinary_target_and_revoked_on_reset()
    {
        var duty = new DutyState();
        typeof(DutyState).GetProperty(nameof(DutyState.DungeonId))!.SetValue(duty, 4u);
        typeof(DutyState).GetProperty(nameof(DutyState.Floor))!.SetValue(duty, (byte)74);
        var settings=new FsdSettings();
        using var ctx=new RunContext(DispatchProxy.Create<IEncounterSource,Fake>(),settings,duty,
            new DetailedMapRunSnapshot(DetailedMapRuntimePolicy.PalantirOnly,null,null));
        var plan=new FarmingPlan(FarmingMode.Hoard,SaveUse.Create,71,4,false,true,false,false,false) { DungeonId=4 };
        IBattleNpc Idle(uint id) { var mob=Mob(id); ((Fake)mob).InCombat=false; return mob; }
        var first=Idle(1);
        var other=Idle(2);
        Assert.False(ctx.ArmHoardBlocker(first));
        ctx.FarmingPlan=plan;
        Assert.False(ctx.ArmHoardBlocker(Idle(14200)));
        Assert.False(ctx.ArmHoardBlocker(Idle(2566)));
        Assert.False(ctx.ArmHoardBlocker(Mob(3)));
        settings.Strategies.Avoid="2";
        Assert.False(ctx.ArmHoardBlocker(other));
        settings.Strategies.Avoid="";
        Assert.True(ctx.ArmHoardBlocker(first));
        Assert.True(ctx.MayAttackClearingTarget(first,false,true));
        Assert.False(ctx.MayAttackClearingTarget(other,false,true));
        Assert.False(ctx.MayAttackClearingTarget(first,true,true));
        ctx.ClearingTargetId=null;
        Assert.False(ctx.MayAttackClearingTarget(first,false,true));
        ctx.FarmingPlan=plan with {FixedParty=new(true,FixedPartyRole.Member)};
        Assert.False(ctx.ArmHoardBlocker(first));
        ctx.FarmingPlan=plan with {FixedParty=new(true,FixedPartyRole.Leader)};
        Assert.True(ctx.ArmHoardBlocker(first));
        Assert.True(ctx.MayAttackClearingTarget(first,false,true));
        ctx.SuppressCombatTarget(first.GameObjectId);
        Assert.False(ctx.MayAttackClearingTarget(first,false,true));
    }

    [Theory]
    [InlineData(12227, 98)]
    [InlineData(12230, 94)]
    public void Blast_escape_can_keep_attacking_without_pulling_the_caster(uint caster, int floor)
    {
        var neutral = Mob(caster, 1);
        var ordinary = Mob(1, 500);
        var lethal = Mob(floor == 98 ? 12226u : 12224u, 600);
        var table = Objects(neutral, ordinary, lethal);
        Hater list = default;
        list.HaterCount = 1;
        list.Haters[0].EntityId = 2;
        // The normal provider must still do its own selection outside an escape.
        Assert.Null(PriorityAggroTargeting.PickFromHaters(3, floor, &list, table, out _));
        Assert.Same(ordinary, PriorityAggroTargeting.PickFromHaters(3, floor, &list, table, out _, includeOrdinary: true));
        list.HaterCount = 2;
        list.Haters[1].EntityId = 3;
        Assert.Same(lethal, PriorityAggroTargeting.PickFromHaters(3, floor, &list, table, out _, includeOrdinary: true));
        Assert.Same(ordinary, PriorityAggroTargeting.PickFromHaters(3, floor, &list, table, out _,
            actor => actor != lethal, includeOrdinary: true));
        ((Fake)lethal).InCombat = false;
        Assert.Same(ordinary, PriorityAggroTargeting.PickFromHaters(3, floor, &list, table, out _, includeOrdinary: true));
        ((Fake)ordinary).Dead = true;
        Assert.Null(PriorityAggroTargeting.PickFromHaters(3, floor, &list, table, out _, includeOrdinary: true));
        ((Fake)ordinary).Dead = false;
        ((Fake)ordinary).Position = new Vector3(30, 0, 0);
        Assert.Null(PriorityAggroTargeting.PickFromHaters(3, floor, &list, table, out _,
            attackFrom: Vector3.Zero, range: 25, includeOrdinary: true));
    }

    public class Fake : DispatchProxy
	{
		public readonly Dictionary<uint, IBattleNpc> Actors = new();
		public Vector3 Position;
		public uint NameId, Hp;
		public bool Dead, Targetable = true, InCombat = true;

		protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
		{
			"SearchByEntityId" => Actors.GetValueOrDefault((uint)args![0]!),
			"get_ObjectKind" => ObjectKind.BattleNpc,
			"get_SubKind" => (byte)5,
			"get_NameId" => NameId,
			"get_Name" => null,
			"get_CurrentHp" => Hp,
			"get_StatusFlags" => InCombat ? StatusFlags.InCombat : (StatusFlags)0,
			"get_IsDead" => Dead,
			"get_IsTargetable" => Targetable,
			"get_Position" => Position,
            "get_HitboxRadius" => 0f,
			"get_GameObjectId" => (ulong)NameId,
			_ => throw new NotSupportedException(method?.Name)
		};
	}

    [Theory,InlineData(89,12216u,12211u),InlineData(93,12232u,12229u),InlineData(98,12235u,12225u)]
    public void Fresh_melee_before_ranged_before_lethal_after_revival_and_quota_search(int floor,uint eliteId,uint rangedId)
    {
        var ordinary=Mob(1);
        var ranged=Mob(rangedId);
        var lethal=Mob(eliteId);
        var forbidden=Mob(12323);
        ((Fake)ordinary).Position=new Vector3(31,0,0);
        ((Fake)ranged).Position=new Vector3(18,0,0);
        ((Fake)lethal).Position=Vector3.One;
        var actors=new[]{forbidden,lethal,ranged,ordinary};
        bool Allowed(IBattleChara actor)=>MobPullPolicy.QuotaEligible(3,actor.NameId);
        IBattleChara? Next()=>EnemyChaseHelper.PickQuotaFallback(actors,Vector3.Zero,
            m=>!MobPullPolicy.CanInitiate(FarmingMode.DeepProgression,3,floor,m.NameId),Allowed,eliteId,3,floor);
        Assert.Same(ordinary,Next());
        ((Fake)ordinary).Dead=true;
        Assert.Same(ranged,Next());
        Assert.Same(ranged,EnemyChaseHelper.PickQuotaFallback(actors,Vector3.Zero,_=>true,Allowed,eliteId,3,floor));
        ((Fake)ranged).Dead=true;
        Assert.Same(lethal,Next());
        ((Fake)lethal).Dead=true;
        Assert.Null(Next());
        ((Fake)ordinary).Dead=false;
        Assert.Same(ordinary,Next());
    }

}
