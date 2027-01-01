#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace DeepDungeon.Fsd.Core;

public static class TeamPolicy
{
	public static bool AllowsJob(FarmingMode mode, uint job) =>
		mode == FarmingMode.Hoard || (mode == FarmingMode.DeepProgression && Ranged(job));

	// The Palace/Heaven physical-ranged restriction belongs only to solo climbs.
    // The same qualification is used at a fresh start and when resuming a checkpoint.
    public static bool AllowsClimbJob(uint dungeon,bool team,uint job) =>
        team ? AllowsJob(FarmingMode.DeepProgression,job) :
        dungeon is not (1 or 2) || EmergencyTakeoverPolicy.IsRangedPhysicalJob(job);

    public static bool Ranged(uint job) => job is 5 or 6 or 7 or 23 or 24 or 25 or 26 or 27 or 28 or 31 or 33 or 35 or 36 or 38 or 40 or 42;

	public static FarmingTargets Targets(FarmingMode mode, FixedPartyRole role) =>
		mode == FarmingMode.Hoard
			? role == FixedPartyRole.Leader ? new(true, false, false, false) : new(false, true, true, true)
			: new(false, true, true, false);

	public static int NewlyOccupied(IReadOnlyList<SaveSlotSnapshot> slots, HashSet<int> emptyBefore, int floor)
	{
		var added = slots.Where(s => !s.Empty && emptyBefore.Contains(s.Index)).ToArray();
		return added.Length == 1 && (added[0].StartFloor == floor || added[0].StartFloor == floor + 10)
			? added[0].Index : -1;
	}

	public static bool OwnsRoom(int rank, int total, int member, int count) =>
		count <= 1 || (rank < 0 || total < 1 ? member == 0 : rank * count / total == member);
}
