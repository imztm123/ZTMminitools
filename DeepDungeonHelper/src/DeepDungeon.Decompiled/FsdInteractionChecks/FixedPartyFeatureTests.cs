using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using Xunit;

namespace FsdInteractionChecks;

public sealed class FixedPartyFeatureTests
{
	private static readonly DateTime T0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

	[Fact]
	public void Fixed_party_settings_default_off_and_validate_only_speed_leveling()
	{
		FsdSettings settings = new FsdSettings();
		Assert.False(settings.Farming.SpeedLevelingFixedPartyEnabled);
		Assert.Equal(FixedPartyRole.Leader, settings.Farming.SpeedLevelingFixedPartyRole);
		FsdSettingsValidator.ValidateOrThrow(settings);

		settings.Farming.Mode = FarmingMode.DeepProgression;
		settings.Farming.SpeedLevelingFixedPartyEnabled = true;
		settings.Farming.SpeedLevelingFixedPartyRole = (FixedPartyRole)99;
		FsdSettingsValidator.ValidateOrThrow(settings);
		Assert.Equal(FixedPartyOptions.Disabled, settings.Farming.PartyFor(settings.Farming.Mode));

		settings.Farming.Mode = FarmingMode.SpeedLeveling;
		Assert.Throws<InvalidOperationException>(() => FsdSettingsValidator.ValidateOrThrow(settings));
		settings.Farming.SpeedLevelingFixedPartyRole = FixedPartyRole.Member;
		FsdSettingsValidator.ValidateOrThrow(settings);
		FarmingPlan plan = new FarmingPlan(FarmingMode.SpeedLeveling, SaveUse.Create, 1, 1, false, false, true, true, false)
		{
			FixedParty = settings.Farming.PartyFor(settings.Farming.Mode)
		};
		Assert.True(plan.FixedParty.Enabled);
		Assert.Equal(FixedPartyRole.Member, plan.FixedParty.Role);
	}

	[Fact]
	public void Party_chat_protocol_is_exact_and_handshake_waits_for_all_members()
	{
		Assert.True(FixedPartyChatProtocol.TryParse(" [DDH:READY] ", out FixedPartyChatKind kind));
		Assert.Equal(FixedPartyChatKind.Ready, kind);
		Assert.True(FixedPartyChatProtocol.TryParse("[DDH:PING]", out kind));
		Assert.Equal(FixedPartyChatKind.Ping, kind);
		Assert.False(FixedPartyChatProtocol.TryParse("[DDH:READY] extra", out _));
		Assert.False(FixedPartyChatProtocol.TryParse("hello", out _));

		FixedPartyHandshakeState state = new FixedPartyHandshakeState();
		state.Configure(new[] { "Leader", "MemberA", "MemberB" }, "Leader", isLeader: true);
		Assert.False(state.AllMembersReady());
		Assert.False(state.Observe("Stranger", "[DDH:READY]", T0, out _));
		Assert.True(state.Observe("MemberA", "[DDH:READY]", T0, out _));
		Assert.False(state.AllMembersReady());
		Assert.True(state.Observe("MemberB", "[DDH:READY]", T0.AddSeconds(1), out _));
		Assert.True(state.AllMembersReady());

		state.BeginRound();
		Assert.False(state.AllMembersReady());
		Assert.True(state.ShouldPing(T0.AddSeconds(10), TimeSpan.FromSeconds(9)));
		state.MarkPing(T0.AddSeconds(10));
		Assert.False(state.ShouldPing(T0.AddSeconds(15), TimeSpan.FromSeconds(9)));
		Assert.True(state.ShouldSendReady(T0.AddSeconds(4)));
	}

	[Fact]
	public void Member_delete_matcher_allows_only_one_exact_candidate_or_one_preferred_slot()
	{
		SaveSlotSnapshot[] unique =
		{
			new SaveSlotSnapshot(0, false, 21, "21-29层进度"),
			new SaveSlotSnapshot(1, true, 0, "")
		};
		FixedPartySaveDecision decision = FixedPartySaveMatcher.Decide(unique, 21, slot => slot.Progress.Length > 0, null);
		Assert.Equal(FixedPartySaveMatch.Unique, decision.Match);
		Assert.Equal(0, decision.Slot);

		SaveSlotSnapshot[] none =
		{
			new SaveSlotSnapshot(0, true, 0, ""),
			new SaveSlotSnapshot(1, false, 41, "41-49层进度")
		};
		Assert.Equal(FixedPartySaveMatch.None, FixedPartySaveMatcher.Decide(none, 21, slot => slot.Progress.Length > 0, null).Match);

		SaveSlotSnapshot[] ambiguous =
		{
			new SaveSlotSnapshot(0, false, 21, "21层"),
			new SaveSlotSnapshot(1, false, 21, "21层")
		};
		Assert.Equal(FixedPartySaveMatch.Ambiguous, FixedPartySaveMatcher.Decide(ambiguous, 21, slot => slot.Progress.Length > 0, null).Match);
		Assert.Equal(1, FixedPartySaveMatcher.Decide(ambiguous, 21, slot => slot.Progress.Length > 0, 1).Slot);
	}

	[Fact]
	public void Member_item_gate_blocks_floor_items_but_not_personal_potions()
	{
		Assert.Equal(4570u, FixedPartyRaisePolicy.PhoenixDownItemId);
		FixedPartyOptions leader = new FixedPartyOptions(true, FixedPartyRole.Leader);
		FixedPartyOptions member = new FixedPartyOptions(true, FixedPartyRole.Member);
		Assert.True(FixedPartyItemPolicy.AllowsAutomaticFloorItems(leader));
		Assert.False(FixedPartyItemPolicy.AllowsAutomaticFloorItems(member));
		Assert.True(FixedPartyItemPolicy.AllowsPersonalRecoveryPotion(member));
		Assert.True(FixedPartyItemPolicy.AllowsAutomaticFloorItems(FixedPartyOptions.Disabled));
	}

	[Fact]
	public void Offset_leases_do_not_release_each_other_until_last_owner_releases()
	{
		FixedPartyOffsetLeases leases = new FixedPartyOffsetLeases();
		leases.Acquire("chest-r5");
		leases.Acquire("self-death");
		leases.Acquire("party-raise");
		Assert.True(leases.AnyActive);
		Assert.Equal(3, leases.DistinctLeaseCount);
		Assert.False(leases.Release("chest-r5"));
		Assert.True(leases.AnyActive);
		Assert.False(leases.Release("self-death"));
		Assert.True(leases.AnyActive);
		Assert.True(leases.Release("party-raise"));
		Assert.False(leases.AnyActive);
		Assert.False(leases.Release("party-raise"));
	}

	[Fact]
	public void Raise_context_skips_combat_and_boss_floors_and_honors_party_order()
	{
		Assert.False(FixedPartyRaisePolicy.IsEligibleContext(true, true, true, false, false, true));
		Assert.False(FixedPartyRaisePolicy.IsEligibleContext(true, true, false, false, true, true));
		Assert.False(FixedPartyRaisePolicy.IsEligibleContext(true, true, false, true, false, true));
		Assert.True(FixedPartyRaisePolicy.IsEligibleContext(true, true, false, false, false, true));

		FixedPartyRaiseCandidate self = new FixedPartyRaiseCandidate(1, 10, true, true, true, true, true, false, true);
		FixedPartyRaiseCandidate dead = new FixedPartyRaiseCandidate(0, 20, false, false, true, true, false, false, true);
		Assert.True(FixedPartyRaisePolicy.ShouldAttemptTarget(self, dead, true, 0, false));
		Assert.False(FixedPartyRaisePolicy.ShouldAttemptTarget(self, dead, false, 0, false));
		Assert.False(FixedPartyRaisePolicy.ShouldAttemptTarget(self, dead, true, 2, false));
		Assert.False(FixedPartyRaisePolicy.ShouldAttemptTarget(self, dead, true, 0, true));

		List<FixedPartyRaiseCandidate> party = new List<FixedPartyRaiseCandidate>
		{
			new FixedPartyRaiseCandidate(0, 1, false, true, true, true, true, false, true),
			self,
			dead
		};
		Assert.False(FixedPartyRaisePolicy.IsLowestEligibleActor(party, 10, true, _ => 0, _ => false));
		Assert.False(FixedPartyRaisePolicy.IsLowestEligibleActor(party, 10, false, _ => 0, _ => false));
	}

	[Fact]
	public void Raise_tracker_defers_after_two_failures_and_resets_on_next_floor()
	{
		FixedPartyRaiseTracker tracker = new FixedPartyRaiseTracker();
		tracker.OnFloorChanged(31);
		Assert.False(tracker.RecordAttemptFailed(99));
		Assert.Equal(1, tracker.Attempts(99));
		Assert.True(tracker.RecordAttemptFailed(99));
		Assert.True(tracker.IsDeferred(99));
		Assert.True(tracker.OnFloorChanged(32));
		Assert.False(tracker.IsDeferred(99));
		Assert.Equal(0, tracker.Attempts(99));
	}

	[Fact]
	public void Passage_policy_only_waits_for_living_members_outside_circle()
	{
		Assert.True(FixedPartyPassagePolicy.ShouldWait(true, true, true));
		Assert.False(FixedPartyPassagePolicy.ShouldWait(false, true, true));
		Assert.False(FixedPartyPassagePolicy.ShouldWait(true, false, true));
		Assert.False(FixedPartyPassagePolicy.ShouldWait(true, true, false));
	}

	[Fact]
	public void Party_chat_identity_strips_icons_and_accepts_only_exact_world_suffix()
	{
		Assert.Equal("张三", FixedPartyChatIdentity.Normalize("\uE090张三"));
		Assert.Equal("张三", FixedPartyChatIdentity.Normalize("①张三"));
		Assert.True(FixedPartyChatIdentity.MatchesMember("张三", "张三", "紫水栈桥"));
		Assert.True(FixedPartyChatIdentity.MatchesMember("\uE090张三", "张三", "紫水栈桥"));
		Assert.True(FixedPartyChatIdentity.MatchesMember("①张三@紫水栈桥", "张三", "紫水栈桥"));
		Assert.True(FixedPartyChatIdentity.MatchesMember("张三紫水栈桥", "张三", "紫水栈桥"));
		Assert.False(FixedPartyChatIdentity.MatchesMember("张三@别的服", "张三", "紫水栈桥"));
		Assert.False(FixedPartyChatIdentity.MatchesMember("张三丰", "张三", "紫水栈桥"));
		Assert.False(FixedPartyChatIdentity.MatchesMember("陌生人", "张三", "紫水栈桥"));
	}

	[Fact]
	public void Member_delete_rejects_old_manual_save_at_71_but_accepts_progress_within_21_to_31()
	{
		SaveSlotSnapshot[] oldManualAndEmpty =
		{
			new SaveSlotSnapshot(0, false, 71, "71层"),
			new SaveSlotSnapshot(1, true, 0, "")
		};
		Assert.Equal(FixedPartySaveMatch.None, FixedPartySaveMatcher.Decide(oldManualAndEmpty, 21, slot => !string.IsNullOrWhiteSpace(slot.Progress), null).Match);

		SaveSlotSnapshot[] oldManualAndRunSave =
		{
			new SaveSlotSnapshot(0, false, 71, "71层"),
			new SaveSlotSnapshot(1, false, 27, "27层")
		};
		FixedPartySaveDecision decision = FixedPartySaveMatcher.Decide(oldManualAndRunSave, 21, slot => !string.IsNullOrWhiteSpace(slot.Progress), null);
		Assert.Equal(FixedPartySaveMatch.Unique, decision.Match);
		Assert.Equal(1, decision.Slot);
		Assert.Equal(FixedPartySaveMatch.Unique, FixedPartySaveMatcher.Decide(new[]
		{
			new SaveSlotSnapshot(0, false, 21, "21层"),
			new SaveSlotSnapshot(1, false, 31, "31层")
		}, 21, slot => true, 0).Match);
	}

	[Fact]
	public void Revive_prompt_filter_accepts_revive_only_and_rejects_dangerous_or_unknown_dialogs()
	{
		Assert.True(FixedPartyRevivePromptPolicy.ShouldConfirm("是否接受复活？"));
		Assert.True(FixedPartyRevivePromptPolicy.ShouldConfirm("Do you want to revive?"));
		Assert.True(FixedPartyRevivePromptPolicy.ShouldConfirm("苏生しますか？"));
		Assert.False(FixedPartyRevivePromptPolicy.ShouldConfirm("是否退出副本？"));
		Assert.False(FixedPartyRevivePromptPolicy.ShouldConfirm("要放弃任务吗？"));
		Assert.False(FixedPartyRevivePromptPolicy.ShouldConfirm("删除这个存档？"));
		Assert.False(FixedPartyRevivePromptPolicy.ShouldConfirm("Abandon duty?"));
		Assert.False(FixedPartyRevivePromptPolicy.ShouldConfirm(""));
		Assert.False(FixedPartyRevivePromptPolicy.ShouldConfirm("未知确认框"));
		Assert.False(FixedPartyRevivePromptPolicy.ShouldConfirm("是否接受复活并退出副本？"));
	}

	[Fact]
	public void Raise_cast_keeps_lease_through_8s_cast_and_ends_on_success_or_interrupt()
	{
		FixedPartyRaiseCastState state = new FixedPartyRaiseCastState();
		Assert.Equal(FixedPartyRaiseCastAction.Continue, state.Tick(isCasting: false, targetAlive: false, TimeSpan.FromSeconds(1.0)));
		Assert.Equal(FixedPartyRaiseCastAction.Continue, state.Tick(isCasting: true, targetAlive: false, TimeSpan.FromSeconds(2.1)));
		Assert.Equal(FixedPartyRaiseCastAction.Continue, state.Tick(isCasting: true, targetAlive: false, TimeSpan.FromSeconds(7.5)));
		Assert.Equal(FixedPartyRaiseCastAction.Success, state.Tick(isCasting: false, targetAlive: true, TimeSpan.FromSeconds(8.0)));

		FixedPartyRaiseCastState interrupted = new FixedPartyRaiseCastState();
		interrupted.Tick(isCasting: true, targetAlive: false, TimeSpan.FromSeconds(2.5));
		Assert.Equal(FixedPartyRaiseCastAction.Interrupted, interrupted.Tick(isCasting: false, targetAlive: false, TimeSpan.FromSeconds(4.0)));

		FixedPartyRaiseCastState timeout = new FixedPartyRaiseCastState();
		Assert.Equal(FixedPartyRaiseCastAction.Continue, timeout.Tick(isCasting: true, targetAlive: false, TimeSpan.FromSeconds(8.0)));
		Assert.Equal(FixedPartyRaiseCastAction.Timeout, timeout.Tick(isCasting: true, targetAlive: false, TimeSpan.FromSeconds(14.0)));
	}

	[Fact]
	public void Two_person_leader_excludes_self_and_only_waits_for_one_member_ready()
	{
		FixedPartyHandshakeState leader = new FixedPartyHandshakeState();
		leader.Configure(new[] { "队长", "队员甲" }, "队长", isLeader: true);
		Assert.False(leader.AllMembersReady());
		Assert.Contains("队员甲", leader.MissingReadyMembers());
		Assert.DoesNotContain("队长", leader.MissingReadyMembers());
		Assert.True(leader.Observe("队员甲", " \u200B[DDH:READY]\uFEFF ", T0, out FixedPartyChatKind kind));
		Assert.Equal(FixedPartyChatKind.Ready, kind);
		Assert.True(leader.AllMembersReady());
		Assert.Empty(leader.MissingReadyMembers());
		Assert.True(leader.Observe("\uE090队员甲", "[DDH:READY]", T0, out _));
		Assert.False(leader.Observe("陌生人", "[DDH:READY]", T0, out _));
	}

	[Fact]
	public void Eureka_speed_leveling_keeps_demiclones_for_boss_only_and_allows_resummon_after_death()
	{
		byte[] all = { EurekaOrthosPolicy.DemicloneUno, EurekaOrthosPolicy.DemicloneDoga, EurekaOrthosPolicy.DemicloneOnion };
		foreach (byte id in all)
		{
			Assert.False(EurekaOrthosPolicy.AllowsAutomaticStone(3u, id, EurekaOrthosStonePurpose.SpeedLevelingDemiclone, FarmingMode.SpeedLeveling));
			Assert.False(EurekaOrthosPolicy.AllowsAutomaticStone(3u, id, EurekaOrthosStonePurpose.SilverChestOvercap, FarmingMode.SpeedLeveling));
			Assert.True(EurekaOrthosPolicy.AllowsAutomaticStone(3u, id, EurekaOrthosStonePurpose.BossDemiclone, FarmingMode.SpeedLeveling));
			Assert.True(EurekaOrthosPolicy.AllowsAutomaticStone(2u, id, EurekaOrthosStonePurpose.SilverChestOvercap, FarmingMode.SpeedLeveling));
			Assert.True(EurekaOrthosPolicy.AllowsAutomaticStone(3u, id, EurekaOrthosStonePurpose.SilverChestOvercap, FarmingMode.DeepProgression));
		}
		Assert.Equal(EurekaOrthosPolicy.DemicloneUno, EurekaOrthosPolicy.SelectBossDemiclone(3u, all, 0, anyDemicloneConfirmed: true, hasPending: false, friendlyDemiclonePresent: false, _ => false));
		Assert.Equal(0, EurekaOrthosPolicy.SelectBossDemiclone(3u, all, 0, anyDemicloneConfirmed: true, hasPending: true, friendlyDemiclonePresent: false, _ => false));
		Assert.Equal(0, EurekaOrthosPolicy.SelectBossDemiclone(3u, all, 0, anyDemicloneConfirmed: true, hasPending: false, friendlyDemiclonePresent: true, _ => false));
		Assert.Equal(EurekaOrthosPolicy.DemicloneUno, EurekaOrthosPolicy.SelectBossDemiclone(3u, all, 0, anyDemicloneConfirmed: false, hasPending: false, friendlyDemiclonePresent: false, _ => false));
	}

	[Fact]
	public void Eureka_elite_names_are_excluded_for_speed_deep_progression_and_hoard_in_eureka()
	{
		string[] names = { "美拉西迪亚复制体", "亚灵智慧之灵", "拉米亚女王" };
		foreach (string name in names)
		{
			Assert.False(MobPullPolicy.CanInitiate(FarmingMode.SpeedLeveling, 3u, 1, 0u, name));
			Assert.False(MobPullPolicy.CanInitiate(FarmingMode.DeepProgression, 3u, 1, 0u, " " + name + " "));
			Assert.False(MobPullPolicy.CanInitiate(FarmingMode.Hoard, 3u, 1, 0u, name));
			Assert.True(MobPullPolicy.CanInitiate(FarmingMode.SpeedLeveling, 2u, 1, 0u, name));
			Assert.True(MobPullPolicy.CanInitiate(FarmingMode.SpeedLeveling, 3u, 1, 0u, "普通怪"));
		}
		Assert.False(MobPullPolicy.IsEurekaOrthosExcludedName("美拉西迪亚复制体2"));
		Assert.False(MobPullPolicy.IsEurekaOrthosExcludedName(null));
	}

	[Fact]
	public void Dungeon_item_terms_match_cn_terms_for_four_deep_dungeons()
	{
		Assert.Equal("魔陶器", DungeonTerminology.SpecialItemTerm(1u));
		Assert.Equal("魔陶器/魔石", DungeonTerminology.SpecialItemTerm(2u));
		Assert.Equal("魔陶器/亚灵体", DungeonTerminology.SpecialItemTerm(3u));
		Assert.Equal("魔陶器/魔香", DungeonTerminology.SpecialItemTerm(4u));
		Assert.Equal("魔陶器/特殊道具", DungeonTerminology.SpecialItemTerm(99u));
		foreach (uint id in new[] { 1u, 2u, 3u, 4u, 99u })
		{
			Assert.DoesNotContain("楼层石", DungeonTerminology.SpecialItemTerm(id));
		}
	}

	[Fact]
	public void Leader_already_in_duty_bypasses_lobby_ready_and_never_pings()
	{
		FixedPartyHandshakeState leader = new FixedPartyHandshakeState();
		leader.Configure(new[] { "队长", "队员甲" }, "队长", isLeader: true);
		Assert.False(leader.AllMembersReady());
		Assert.True(FixedPartyLeaderPolicy.ShouldAttachManualDuty(fixedLeader: true, entered: false, inDuty: true, stateReadFailed: false, currentDungeonId: 3u, targetDungeonId: 3u));
		Assert.False(FixedPartyLeaderPolicy.ShouldWaitLobbyGate(fixedLeader: true, entered: false, inDuty: true, allMembersReady: false));
		leader.BeginRound();
		Assert.False(leader.AllMembersReady());
		Assert.False(FixedPartyLeaderPolicy.ShouldSendLobbyPing(fixedLeader: true, entered: false, inDuty: true, allMembersReady: false, pingDue: true));
		Assert.False(FixedPartyLeaderPolicy.ShouldAttachManualDuty(true, false, true, true, 3u, 3u));
		Assert.False(FixedPartyLeaderPolicy.ShouldAttachManualDuty(true, false, true, false, 2u, 3u));
	}

	[Fact]
	public void Leader_manual_duty_with_unbound_slot_uses_unique_safe_delete_or_rejects_ambiguous()
	{
		SaveSlotSnapshot[] unique =
		{
			new SaveSlotSnapshot(0, false, 27, "27层"),
			new SaveSlotSnapshot(1, false, 71, "71层")
		};
		FixedPartySaveDecision uniqueDecision = FixedPartyManualDeletePolicy.DecideLeaderFallback(unique, 21);
		Assert.Equal(FixedPartySaveMatch.Unique, uniqueDecision.Match);
		Assert.Equal(0, uniqueDecision.Slot);

		SaveSlotSnapshot[] none =
		{
			new SaveSlotSnapshot(0, true, 0, ""),
			new SaveSlotSnapshot(1, false, 71, "71层")
		};
		Assert.Equal(FixedPartySaveMatch.None, FixedPartyManualDeletePolicy.DecideLeaderFallback(none, 21).Match);

		SaveSlotSnapshot[] ambiguous =
		{
			new SaveSlotSnapshot(0, false, 21, "21层"),
			new SaveSlotSnapshot(1, false, 31, "31层")
		};
		Assert.Equal(FixedPartySaveMatch.Ambiguous, FixedPartyManualDeletePolicy.DecideLeaderFallback(ambiguous, 21).Match);
	}

	[Fact]
	public void Manual_save_list_opening_is_throttled_and_times_out()
	{
		DateTime start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		DateTime next = start.AddSeconds(FixedPartyManualDeletePolicy.OpenRetrySeconds);
		Assert.False(FixedPartyManualDeletePolicy.ShouldAttemptOpen(start.AddSeconds(1.0), next));
		Assert.True(FixedPartyManualDeletePolicy.ShouldAttemptOpen(start.AddSeconds(1.75), next));
		Assert.False(FixedPartyManualDeletePolicy.IsOpenTimedOut(start.AddSeconds(19.9), start));
		Assert.True(FixedPartyManualDeletePolicy.IsOpenTimedOut(start.AddSeconds(20.0), start));
		Assert.False(FixedPartyManualDeletePolicy.IsOpenTimedOut(start, default));
	}

	[Fact]
	public void Save_window_opening_priority_is_delete_list_then_menu_then_talk_then_npc()
	{
		Assert.Equal(FixedPartySaveWindowAction.UseOpenDeleteList, FixedPartySaveWindowPolicy.Decide(deleteListOpen: true, menuOpen: true, talkOpen: true));
		Assert.Equal(FixedPartySaveWindowAction.OpenFromMenu, FixedPartySaveWindowPolicy.Decide(deleteListOpen: false, menuOpen: true, talkOpen: true));
		Assert.Equal(FixedPartySaveWindowAction.AdvanceTalk, FixedPartySaveWindowPolicy.Decide(deleteListOpen: false, menuOpen: false, talkOpen: true));
		Assert.Equal(FixedPartySaveWindowAction.InteractNpc, FixedPartySaveWindowPolicy.Decide(deleteListOpen: false, menuOpen: false, talkOpen: false));
	}

	[Fact]
	public void Negative_y_offset_offset_block_still_rejects_attack_and_raise_policy_selects_minus_3_5()
	{
		CombatAttackCheck clearNormalBlockedOffset = new CombatAttackCheck(true, CombatSight.Clear, CombatSight.Blocked, default, default, true);
		Assert.False(clearNormalBlockedOffset.Allowed);
		Assert.True(clearNormalBlockedOffset.SightBlocked);
		Assert.False(clearNormalBlockedOffset.AvailableResult);

		CombatAttackCheck blockedNormal = new CombatAttackCheck(true, CombatSight.Blocked, CombatSight.Clear, default, default, true);
		Assert.False(blockedNormal.Allowed);
		Assert.True(blockedNormal.SightBlocked);
		Assert.False(blockedNormal.AvailableResult);

		CombatAttackCheck unknownNormal = new CombatAttackCheck(true, CombatSight.Unknown, CombatSight.Blocked, default, default, true);
		Assert.False(unknownNormal.Allowed);
		Assert.False(unknownNormal.AvailableResult);
		Assert.True(CombatOffsetRaisePolicy.ShouldRaise(-7f, true, true, true));
		Assert.True(CombatOffsetRaisePolicy.ShouldRaise(-3.5f, true, true, true));
		Assert.True(CombatOffsetRaisePolicy.ShouldRaise(-2f, true, true, true));
		Assert.False(CombatOffsetRaisePolicy.ShouldRaise(0f, true, true, true));
		Assert.False(CombatOffsetRaisePolicy.ShouldRaise(-7f, false, true, true));
		Assert.Equal(-4f, CombatOffsetRaisePolicy.StartOffset(-7f));
		Assert.Equal(-3f, CombatOffsetRaisePolicy.StartOffset(-3f));
		Assert.Equal(-4f, ChestOffsetFallbackPolicy.ChooseFirstOffset(-7f, true, true));
		Assert.Equal(-2f, ChestOffsetFallbackPolicy.ChooseFirstOffset(-2f, true, true));
		Assert.Equal(0f, ChestOffsetFallbackPolicy.ChooseFirstOffset(0f, true, true));
		Assert.Equal(0f, ChestOffsetFallbackPolicy.ChooseFirstOffset(-7f, false, true));
		Assert.Equal(-3.6f, CombatOffsetRaisePolicy.NextShallower(-4f));
		Assert.Equal(-3.2f, CombatOffsetRaisePolicy.NextShallower(-3.6f), 3);
		Assert.Equal(0f, CombatOffsetRaisePolicy.NextShallower(-0.2f));
		Assert.Equal(0f, CombatOffsetRaisePolicy.NextShallower(0f));
		TemporaryOffsetLeaseSet leases = new TemporaryOffsetLeaseSet();
		DateTime t0 = DateTime.UtcNow;
		leases.Acquire("combat-3.5", -3.5f, t0);
		Assert.Equal(-3.5f, leases.EffectiveOffset(-7f));
		leases.Acquire("chest-zero", 0f, t0);
		Assert.Equal(0f, leases.EffectiveOffset(-7f));
		leases.Release("chest-zero");
		Assert.Equal(-3.5f, leases.EffectiveOffset(-7f));
		leases.Release("combat-3.5");
		Assert.Equal(-7f, leases.EffectiveOffset(-7f));
		Assert.False(leases.AnyActive);
		SpeedPauseLeaseSet speedLeases = new SpeedPauseLeaseSet();
		Assert.True(speedLeases.ShouldApply(true));
		speedLeases.Acquire("boss-kite:orbit");
		Assert.True(speedLeases.IsPaused);
		Assert.False(speedLeases.ShouldApply(true));
		Assert.False(speedLeases.ShouldApply(false));
		Assert.Equal(-3.2f, CombatOffsetRaisePolicy.FindStableOffset(-7f, offset => offset >= -3.4f).Value, 3);
		Assert.Equal(0f, CombatOffsetRaisePolicy.FindStableOffset(-7f, offset => offset >= 0f).Value, 3);
		Assert.Null(CombatOffsetRaisePolicy.FindStableOffset(-7f, _ => false));
		float shallow = CombatOffsetRaisePolicy.FindStableOffset(-3f, offset => offset >= -2.8f).Value;
		Assert.True(shallow >= -2.8f && shallow <= -2.6f + 0.001f);
		Assert.Equal(0f, CombatOffsetRaisePolicy.RetryOffset(-0.2f), 3);
		Assert.Equal(0f, CombatOffsetRaisePolicy.RetryOffset(0f), 3);
		DateTime now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		Assert.True(OffsetSyncPulsePolicy.ShouldPulse(true, true, false, false, now, default));
		Assert.False(OffsetSyncPulsePolicy.ShouldPulse(true, true, true, false, now, default));
		Assert.False(OffsetSyncPulsePolicy.ShouldPulse(false, true, false, false, now, default));
		Assert.False(OffsetSyncPulsePolicy.ShouldPulse(true, true, false, false, now.AddMilliseconds(100), now));
		Assert.True(OffsetSyncPulsePolicy.ShouldPulse(true, true, false, false, now.AddMilliseconds(350), now));
		speedLeases.Release("boss-kite:orbit");
		Assert.False(speedLeases.IsPaused);
		Assert.True(speedLeases.ShouldApply(true));
		Assert.False(speedLeases.ShouldApply(false));
	}

	[Fact]
	public void Map_journal_retention_keeps_five_and_run_log_throttles_dropped_events()
	{
		string root = Path.Combine(Path.GetTempPath(), "ddh-retain-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(root);
		try
		{
			DateTime now = DateTime.UtcNow;
			List<string> paths = new List<string>();
			for (int i = 0; i < 7; i++)
			{
				string file = Path.Combine(root, $"floor-evidence-v{i}.jsonl");
				File.WriteAllText(file, "");
				File.SetLastWriteTimeUtc(file, now.AddMinutes(-i * 30));
				paths.Add(file);
			}
			string oldActive = Path.Combine(root, "floor-evidence-v-active-old.jsonl");
			File.WriteAllText(oldActive, "");
			File.SetLastWriteTimeUtc(oldActive, now.AddHours(-48));
			DeepDungeonRunRecorder.RetainApplicableRunLogFiles(root, oldActive,"floor-evidence-v*.jsonl");
			Assert.True(File.Exists(oldActive));
			Assert.True(Directory.GetFiles(root, "*.jsonl").Length <= 5);
			Assert.True(File.Exists(paths[0]));
			Assert.False(File.Exists(paths[6]));
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
		string logDir = Path.Combine(Path.GetTempPath(), "ddh-rec-" + Guid.NewGuid().ToString("N"));
		try
		{
			string recordedPath;
			using (DeepDungeonRunRecorder recorder = new DeepDungeonRunRecorder("Test", "1.0", logDir))
			{
				object data = new { reason = "abrupt-displacement", distance2d = 1.3 };
				recorder.Record("coord-continuation-dropped", data);
				recorder.Record("coord-continuation-dropped", data);
				recordedPath = recorder.FilePath;
			}
			Assert.Single(File.ReadAllLines(recordedPath));
		}
		finally
		{
			if (Directory.Exists(logDir)) Directory.Delete(logDir, recursive: true);
		}
	}

	[Fact]
	public void Export_only_includes_the_two_most_recent_run_logs()
	{
		string root = Path.Combine(Path.GetTempPath(), "ddh-export-" + Guid.NewGuid().ToString("N"));
		string dest = Path.Combine(root, "out");
		Directory.CreateDirectory(root);
		try
		{
			DateTime now = DateTime.UtcNow;
			for (int i = 0; i < 4; i++)
			{
				string file = Path.Combine(root, $"20261230-12345{i}-DeepDungeon-ddrun.jsonl");
				File.WriteAllText(file, "{}");
				File.SetLastWriteTimeUtc(file, now.AddMinutes(-i));
			}
			string zip = DeepDungeonRunLogExporter.ExportRecent(root, dest, "Test.Host", now);
			using System.IO.Compression.ZipArchive archive = System.IO.Compression.ZipFile.OpenRead(zip);
			Assert.True(archive.Entries.Count <= 2);
			Assert.Contains(archive.Entries, e => e.FullName == "20261230-123450-DeepDungeon-ddrun.jsonl");
			Assert.Contains(archive.Entries, e => e.FullName == "20261230-123451-DeepDungeon-ddrun.jsonl");
		}
		finally
		{
			if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
		}
	}

	[Fact]
	public void Content_id_ready_matches_party_member_without_sender_cleaning_and_ping_is_parseable()
	{
		ulong leaderId = 0x1122334455667788uL;
		ulong memberId = 0xAABBCCDDEEFF0011uL;
		string payload = FixedPartyChatProtocol.FormatReady(memberId);
		Assert.Equal("[DDH:READY:AABBCCDDEEFF0011]", payload);
		Assert.True(FixedPartyChatProtocol.TryParse(payload, out FixedPartyChatKind kind, out ulong parsedId));
		Assert.Equal(FixedPartyChatKind.Ready, kind);
		Assert.Equal(memberId, parsedId);
		Assert.True(FixedPartyChatProtocol.TryParse("\u200B[DDH:PING]\uFEFF", out kind, out _));
		Assert.Equal(FixedPartyChatKind.Ping, kind);

		FixedPartyHandshakeState state = new FixedPartyHandshakeState();
		state.ConfigureContentMembers(new[] { (leaderId, "队长"), (memberId, "队员甲") }, leaderId, isLeader: true);
		Assert.False(state.AllMembersReady());
		Assert.True(state.Observe("完全无关的乱码Sender@别的服", FixedPartyChatKind.Ready, memberId, T0));
		Assert.True(state.AllMembersReady());
		Assert.Empty(state.MissingReadyMembers());
		state.BeginRound();
		Assert.False(state.AllMembersReady());
		Assert.False(state.Observe("队员甲", FixedPartyChatKind.Ready, leaderId, T0));
		Assert.False(state.AllMembersReady());
		Assert.True(state.Observe("任意", FixedPartyChatKind.Ping, 0uL, T0));
	}

	[Fact]
	public void Eureka_storms_requires_three_aggroed_mobs_and_an_expired_cooldown()
	{
		FixedPartyOptions solo = FixedPartyOptions.Disabled;
		Assert.Equal(12u, EurekaOrthosPolicy.StormsPomanderSlotIndex);
		Assert.Equal(3, EurekaOrthosStormsPolicy.MinAggroedMobCount);

		// All EO modes trigger Storms ONLY when aggroedMobCount >= 3 (never immediately on pickup with 0/1/2 mobs).
		foreach (FarmingMode mode in Enum.GetValues<FarmingMode>())
		{
			Assert.False(EurekaOrthosStormsPolicy.ShouldUse(3u, mode, bossFloor: false, aggroedMobCount: 0, stockCount: 1, isUsable: true, nativeActive: false, cooldownActive: false, hasPending: false, banId: 0, solo));
			Assert.False(EurekaOrthosStormsPolicy.ShouldUse(3u, mode, bossFloor: false, aggroedMobCount: 1, stockCount: 1, isUsable: true, nativeActive: false, cooldownActive: false, hasPending: false, banId: 0, solo));
			Assert.False(EurekaOrthosStormsPolicy.ShouldUse(3u, mode, bossFloor: false, aggroedMobCount: 2, stockCount: 1, isUsable: true, nativeActive: false, cooldownActive: false, hasPending: false, banId: 0, solo));
			Assert.True(EurekaOrthosStormsPolicy.ShouldUse(3u, mode, bossFloor: false, aggroedMobCount: 3, stockCount: 1, isUsable: true, nativeActive: false, cooldownActive: false, hasPending: false, banId: 0, solo));
			Assert.True(EurekaOrthosStormsPolicy.ShouldUse(3u, mode, bossFloor: false, aggroedMobCount: 4, stockCount: 2, isUsable: true, nativeActive: false, cooldownActive: false, hasPending: false, banId: 0, solo));
		}

		Assert.True(EurekaOrthosStormsPolicy.ShouldUse(3u, FarmingMode.SpeedLeveling, false, 3, 3, true, false, false, false, 0, new FixedPartyOptions(true, FixedPartyRole.Leader)));
		Assert.False(EurekaOrthosStormsPolicy.ShouldUse(3u, FarmingMode.SpeedLeveling, true, 3, 1, true, false, false, false, 0, solo));
		Assert.False(EurekaOrthosStormsPolicy.ShouldUse(3u, FarmingMode.SpeedLeveling, false, 3, 1, true, true, false, false, 0, solo));
		Assert.False(EurekaOrthosStormsPolicy.ShouldUse(3u, FarmingMode.SpeedLeveling, false, 3, 1, true, false, true, false, 0, solo));
		Assert.False(EurekaOrthosStormsPolicy.ShouldUse(3u, FarmingMode.SpeedLeveling, false, 3, 1, true, false, false, true, 0, solo));
		Assert.False(EurekaOrthosStormsPolicy.ShouldUse(3u, FarmingMode.SpeedLeveling, false, 3, 0, true, false, false, false, 0, solo));
		Assert.False(EurekaOrthosStormsPolicy.ShouldUse(3u, FarmingMode.SpeedLeveling, false, 3, 1, false, false, false, false, 0, solo));
		Assert.False(EurekaOrthosStormsPolicy.ShouldUse(3u, FarmingMode.SpeedLeveling, false, 3, 1, true, false, false, false, 1, solo));
		Assert.False(EurekaOrthosStormsPolicy.ShouldUse(3u, FarmingMode.SpeedLeveling, false, 3, 1, true, false, false, false, 0, new FixedPartyOptions(true, FixedPartyRole.Member)));
		Assert.False(EurekaOrthosStormsPolicy.ShouldUse(2u, FarmingMode.SpeedLeveling, false, 3, 1, true, false, false, false, 0, solo));
		Assert.False(EurekaOrthosStormsPolicy.ShouldUse(3u, null, false, 3, 1, true, false, false, false, 0, solo));
	}
}
