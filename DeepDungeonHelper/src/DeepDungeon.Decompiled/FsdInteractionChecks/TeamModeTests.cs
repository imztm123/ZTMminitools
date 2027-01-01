using System.Numerics;
using System.Text.Json;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public class TeamModeTests
{
	private static FarmingPlan Plan(FarmingMode mode, FixedPartyRole role, uint dungeon = 4)
	{
		var t = TeamPolicy.Targets(mode, role);
		Assert.True(FarmingPlan.TryCreate(mode, SaveUse.Create, mode == FarmingMode.Hoard ? 21 : 1,
			1, false, t.Hoard, t.Gold, t.Silver, t.Bronze, out var plan, out var error, dungeon), error);
		return plan with { FixedParty = new(true, role), TeamRoster = new string('A', 64), MemberCount = 2, MemberIndex = 1 };
	}

	[Fact]
	public void JobRules()
	{
		for (uint id = 0; id <= 48; id++)
		{
			bool ranged=id is 5 or 6 or 7 or 23 or 24 or 25 or 26 or 27 or 28 or 31 or 33 or 35 or 36 or 38 or 40 or 42;
            Assert.Equal(ranged, TeamPolicy.AllowsJob(FarmingMode.DeepProgression,id));
            foreach (uint area in new uint[] {1,2,3,4})
            {
                Assert.Equal(ranged,TeamPolicy.AllowsClimbJob(area,true,id));
                Assert.Equal(area>2 || id is 23 or 31 or 38,TeamPolicy.AllowsClimbJob(area,false,id));
            }
			Assert.True(TeamPolicy.AllowsJob(FarmingMode.Hoard, id));
		}
		foreach (uint id in new uint[] { 19, 20, 21, 22, 30, 32, 34, 37, 39, 41 }) Assert.False(TeamPolicy.Ranged(id));
		foreach (uint id in new uint[] { 23, 24, 25, 27, 28, 31, 33, 35, 38, 40, 42 }) Assert.True(TeamPolicy.Ranged(id));
	}

	[Fact]
	public void RosterOrderIsStableAndRoleMustMatchGame()
	{
		ulong[] party = [100, 50, 4, 77];
		Assert.True(TeamRoster.TryAssign(party, 50, 50, FixedPartyRole.Leader, out var leader, out _));
		Assert.True(TeamRoster.TryAssign(party.Reverse().ToArray(), 77, 50, FixedPartyRole.Member, out var second, out _));
		Assert.Equal(1, second.Index);
		Assert.Equal(3, second.Count);
		Assert.Equal(leader.Key, second.Key);
		Assert.False(TeamRoster.TryAssign(party, 77, 50, FixedPartyRole.Leader, out _, out _));
		Assert.False(TeamRoster.TryAssign(party, 50, 50, FixedPartyRole.Member, out _, out _));
		foreach (ulong[] invalid in new ulong[][] { [50], [50, 0], [50, 77, 77], [1, 2, 3, 4, 50], [3, 2] })
			Assert.False(TeamRoster.TryAssign(invalid, 50, 50, FixedPartyRole.Leader, out _, out _));
	}

	[Fact]
	public void FreshReadyOnlyForMatchingPartyModeDungeonAndSegment()
	{
		var plan = Plan(FarmingMode.DeepProgression, FixedPartyRole.Leader);
		var prefix = TeamLobby.Prefix(plan, 11);
		Assert.Equal(prefix, TeamLobby.Prefix(plan with { FixedParty = new(true, FixedPartyRole.Member) }, 11));
		Assert.DoesNotContain(prefix, new[] { TeamLobby.Prefix(plan, 1), TeamLobby.Prefix(plan with { DungeonId = 2 }, 11),
			TeamLobby.Prefix(plan with { Mode = FarmingMode.Hoard }, 11), TeamLobby.Prefix(plan with { TeamRoster = new string('B', 64) }, 11) });
		Assert.False(TeamLobby.MatchesReply("R:previous", 1, 2, "new"));
		Assert.False(TeamLobby.MatchesReply("R:new", 2, 2, "new"));
		Assert.True(TeamLobby.MatchesReply("R:new", 1, 2, "new"));
		DateTime now = DateTime.UtcNow;
		var ready = new Dictionary<ulong, DateTime> { [1] = now, [3] = now.AddSeconds(-18) };
		Assert.Equal(1, TeamLobby.ReadyCount(ready, now));
	}

	[Theory]
	[InlineData(FarmingMode.DeepProgression, FixedPartyRole.Leader)]
	[InlineData(FarmingMode.DeepProgression, FixedPartyRole.Member)]
	[InlineData(FarmingMode.Hoard, FixedPartyRole.Leader)]
	[InlineData(FarmingMode.Hoard, FixedPartyRole.Member)]
	public void WorkAndItemPermissions(FarmingMode mode, FixedPartyRole role)
	{
		var plan = Plan(mode, role);
		Assert.True(plan.IsTeam);
		bool lead = role == FixedPartyRole.Leader;
		bool hunt = mode == FarmingMode.Hoard;
		var work = FloorWorkPolicyBuilder.Build(plan, new RunOptions());
		Assert.Equal(hunt && lead, work.ScoutForHoard(false, true, false));
		Assert.False(work.ScoutForHoard(true, true, false));
		Assert.False(work.ScoutForHoard(false, true, true));
		Assert.False(work.ScoutForHoard(false, false, false));
		Assert.Equal(hunt && lead, FloorPhaseController.CanHelpTreasureClear(plan, passageOpen: false, bossFloor: false));
		Assert.False(FloorPhaseController.CanHelpTreasureClear(plan, passageOpen: true, bossFloor: false));
		Assert.False(FloorPhaseController.CanHelpTreasureClear(plan, passageOpen: false, bossFloor: true));
		Assert.Equal(hunt && lead, work.SearchHoard);
		Assert.Equal(hunt && !lead, work.HarvestChests);
		Assert.Equal(hunt != lead, work.OpenGold);
		Assert.Equal(hunt != lead, work.OpenSilver);
		Assert.Equal(hunt && !lead, work.OpenBronze);
		Assert.False(work.AllowBandedOnHarvest);
		Assert.Equal(lead, FixedPartyItemPolicy.AllowsAutomaticFloorItems(plan.FixedParty));
		Assert.True(FixedPartyItemPolicy.AllowsPersonalRecoveryPotion(plan.FixedParty));
		Assert.False(new FarmingSession(plan).TrySetTargets(new(true, true, true, true)));
	}

	[Theory]
	[InlineData(FixedPartyRole.Leader)]
	[InlineData(FixedPartyRole.Member)]
	public void OnlyIdleSummitCanSupportOnExit(FixedPartyRole role)
	{
		var plan = Plan(FarmingMode.DeepProgression, role);
		bool Can(FarmingPlan run, bool boss = false, bool open = true, bool combat = false, FloorObjectiveKind op = FloorObjectiveKind.EnterPassage) =>
			FloorExplorationController.CanSupportOnExit(run, boss, open, combat, op);
		Assert.True(Can(plan));
		Assert.False(Can(plan, boss: true));
		Assert.False(Can(plan, open: false));
		Assert.False(Can(plan, combat: true));
		Assert.False(Can(plan, op: FloorObjectiveKind.OpenPlannedChest));
		Assert.False(Can(Plan(FarmingMode.Hoard, role)));
		Assert.False(Can(plan with { FixedParty = default }));
	}

	[Fact]
	public void TreasureLeaderUsesIntuitionImmediatelyWhileSoloKeepsPreference()
	{
		var leader = Plan(FarmingMode.Hoard, FixedPartyRole.Leader);
		Assert.True(leader.BandedEnabled);
		Assert.True(FloorExplorationController.UseImmediateIntuition(leader, false));
		Assert.False(FloorExplorationController.UseImmediateIntuition(Plan(FarmingMode.Hoard, FixedPartyRole.Member), true));
		Assert.False(FloorExplorationController.UseImmediateIntuition(Plan(FarmingMode.DeepProgression, FixedPartyRole.Leader), true));
		var solo = leader with { FixedParty = default };
		Assert.False(FloorExplorationController.UseImmediateIntuition(solo, false));
		Assert.True(FloorExplorationController.UseImmediateIntuition(solo, true));
	}

	[Fact]
	public void LatePalantirImportInvalidatesSameFloorAndEmptyRoomIndexCanRecover()
	{
		Assert.True(PalantirProvider.NeedsReindex(true, 1, 2, true, 100, 2000));
		Assert.True(PalantirProvider.NeedsReindex(true, 1, 2, false, 100, 2000));
		Assert.False(PalantirProvider.NeedsReindex(true, 2, 2, true, 1999, 2000));
		Assert.True(PalantirProvider.NeedsReindex(true, 2, 2, true, 2000, 2000));
		Assert.False(PalantirProvider.NeedsReindex(true, 2, 2, false, 3000, 2000));
		Assert.True(PalantirProvider.NeedsReindex(false, 2, 2, false, 3000, 2000));
	}

	[Fact]
	public void PalaceFloorOneRoomFourteenRecoversFourDistinctBlindPointsAfterSync()
	{
		var centers = new Vector3?[25];
		centers[14] = new Vector3(-182.6f, 0, 314.9f);
		var rooms = new Dictionary<int, List<Vector3>>();
		PalantirProvider.IndexPositions(centers, [], rooms);
		Assert.Empty(rooms);
		// Seven Palantir trap/hoard rows from territory 561 near the logged room;
		// the last two controls are outside the room and on a different layer.
		PalantirProvider.IndexPositions(centers, [
			new(-182.971f, 0, 314.4598f), new(-178.207f, 0, 317.9058f),
			new(-178.207f, 0, 317.9058f), new(-189.606f, 0, 316.9968f),
			new(-189.606f, 0, 316.9968f), new(-187.344f, 0, 313.0648f),
			new(-182.974f, 0, 314.4358f), new(-100, 0, 315), new(-182, 9, 315)
		], rooms);
		Assert.Single(rooms);
		Assert.Equal(4, rooms[14].Count);
		Assert.Contains(new Vector3(-187.344f, 0, 313.0648f), rooms[14]);
	}

	[Fact]
	public void TreasureLeaderStillHasBoundedWaitAfterSearch()
	{
		var state = new FloorNoProgressConditions(true, true, true, false, true, false, false, false, false, true, 12, WaitingForUnlock: true);
		var timer = new FloorNoProgressWatchdog();
		DateTime start = DateTime.UtcNow;
		Assert.Equal(FloorNoProgressAction.None, timer.Observe(state, start));
		Assert.Equal(FloorNoProgressAction.Recalculate, timer.Observe(state, start.AddSeconds(15)));
		Assert.Equal(FloorNoProgressAction.None, timer.Observe(state, start.AddSeconds(60)));
		Assert.Equal(FloorNoProgressAction.Stop, timer.Observe(state, start.AddSeconds(180)));
		Assert.Equal(FloorNoProgressAction.None, timer.Observe(state with { WaitingForUnlock = false }, start.AddSeconds(181)));
	}

	[Fact]
	public void ThreeOrFourPlayersReserveAQuotaRunnerThenSweepTheirRooms()
	{
		var runner = Plan(FarmingMode.Hoard, FixedPartyRole.Member) with { MemberIndex = 0 };
		for (int count = 1; count <= 3; count++)
		{
			var first = FloorWorkPolicyBuilder.Build(runner with { MemberCount = count }, new RunOptions());
			Assert.Equal(count > 1, first.ClearFirst(false, false));
			Assert.False(first.ClearFirst(true, false));
			Assert.False(first.ClearFirst(false, true));
			var second = FloorWorkPolicyBuilder.Build(runner with { MemberIndex = 1, MemberCount = count }, new RunOptions());
			Assert.False(second.ClearFirst(false, false));
		}
	}

	[Fact]
	public void ReachableRoomsHaveOneOwnerIncludingSoloMember()
	{
		for (int count = 1; count <= 3; count++)
			for (int size = 1; size <= 25; size++)
				for (int rank = 0; rank < size; rank++)
					Assert.Single(Enumerable.Range(0, count), m => TeamPolicy.OwnsRoom(rank, size, m, count));
	}

	[Theory]
	[InlineData(1, 191)]
	[InlineData(2, 91)]
	[InlineData(3, 91)]
	[InlineData(4, 91)]
	public void ClimbPreservesIntermediateTerminalAndFailedSaves(int id, int last)
	{
		foreach (var role in Enum.GetValues<FixedPartyRole>())
		{
			var plan = Plan(FarmingMode.DeepProgression, role, (uint)id);
			for (int floor = 1; floor <= last; floor += 10)
			{
				var d = FarmingSessionPolicy.Decide(plan, new FarmingAttemptResult(floor, true, false, false, false));
				Assert.Empty(d.Error);
				Assert.False(d.DeleteOwnedSave);
				Assert.Equal(floor == last, d.CountCycle);
				if (floor < last) Assert.Equal(floor + 10, d.NextFloor);
				var fail = FarmingSessionPolicy.Decide(plan, new FarmingAttemptResult(floor, false, true, false, false));
				Assert.False(fail.DeleteOwnedSave);
				Assert.False(fail.RecoverFailure);
				Assert.NotEmpty(fail.Error);
			}
		}
	}

	[Fact]
	public void TreasureNeverClaimsOldAmbiguousOrUnrelatedSave()
	{
		var plan = Plan(FarmingMode.Hoard, FixedPartyRole.Member);
		var good = FarmingSessionPolicy.Decide(plan, new FarmingAttemptResult(21, true, false, false, false));
		Assert.True(good.DeleteOwnedSave && good.CountCycle);
		Assert.False(FarmingSessionPolicy.Decide(plan, new FarmingAttemptResult(21, true, false, false, true)).DeleteOwnedSave);
		var old = new SaveSlotSnapshot(0, false, 31, "31");
		var fresh = new SaveSlotSnapshot(1, false, 31, "31");
		Assert.Equal(1, TeamPolicy.NewlyOccupied([old, fresh], [1], 21));
		Assert.Equal(-1, TeamPolicy.NewlyOccupied([old, fresh], [0, 1], 21));
		Assert.Equal(-1, TeamPolicy.NewlyOccupied([old, fresh with { Empty = true }], [1], 21));
		Assert.Equal(-1, TeamPolicy.NewlyOccupied([old, fresh with { StartFloor = 41 }], [1], 21));
	}

	[Fact]
	public void ResumeRequiresTeamModeRoleAndOriginalSave()
	{
		var plan = Plan(FarmingMode.DeepProgression, FixedPartyRole.Member);
		Assert.Equal(plan, JsonSerializer.Deserialize<FarmingPlan>(JsonSerializer.Serialize(plan)));
		var settings = new FsdSettings();
		settings.Farming.Mode = FarmingMode.DeepProgression;
		settings.Farming.DungeonId = 4;
		Assert.False(ProgressionPauseResumePolicy.Validate(plan, settings).IsCompatible);
		settings.Farming.TeamEnabled = true;
		Assert.False(ProgressionPauseResumePolicy.Validate(plan, settings).IsCompatible);
		settings.Farming.SummitRole = FixedPartyRole.Member;
		FsdSettingsValidator.ValidateOrThrow(settings);
		Assert.True(ProgressionPauseResumePolicy.Validate(plan, settings).IsCompatible);
		Assert.NotEqual(ProgressionPauseResumePolicy.ComputeCoreFingerprint(plan), ProgressionPauseResumePolicy.ComputeCoreFingerprint(plan with { TeamRoster = "other" }));
		var session = new FarmingSession(plan);
		var slot = new SaveSlotSnapshot(1, false, 11, "11", "party");
		session.RestoreCheckpoint(slot, 0, 10, () => null, _ => { });
		Assert.False(session.PrepareSource().Observe([slot with { Identity = "different" }], out _, out _));
		Assert.True(session.PrepareSource().Observe([slot], out _, out _));
	}

	[Fact]
	public void SoloAndSpeedRemainIndependent()
	{
		var f = new FarmingSettings { SpeedLevelingFixedPartyEnabled = true, TreasureRole = FixedPartyRole.Member };
		Assert.False(f.PartyFor(FarmingMode.Hoard).Enabled);
		f.TeamEnabled = true;
		Assert.Equal(FixedPartyRole.Member, f.PartyFor(FarmingMode.Hoard).Role);
		Assert.Equal(FixedPartyRole.Leader, f.PartyFor(FarmingMode.DeepProgression).Role);
		Assert.True(f.PartyFor(FarmingMode.SpeedLeveling).Enabled);
		Assert.False(f.PartyFor(FarmingMode.Aetherpool).Enabled);
		Assert.False((Plan(FarmingMode.Hoard, FixedPartyRole.Member) with { FixedParty = FixedPartyOptions.Disabled }).IsTeam);
	}
}
