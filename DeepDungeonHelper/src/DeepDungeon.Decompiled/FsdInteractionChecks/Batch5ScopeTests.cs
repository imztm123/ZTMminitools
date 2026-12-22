using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class Batch5ScopeTests
{
	private const uint PtFloors21To30 = 1283u;

	[Fact]
	public void Scope_allows_only_valid_ordinary_and_boss_floors_in_matching_territory()
	{
		Assert.True(DeepDungeonScope.ValidateSnapshot(State(4u, 21, DeepDungeonFloorKind.Mob), PtFloors21To30, out string reason), reason);
		Assert.True(DeepDungeonScope.ValidateSnapshot(State(4u, 30, DeepDungeonFloorKind.Boss), PtFloors21To30, out reason), reason);
		Assert.False(DeepDungeonScope.ValidateSnapshot(State(4u, 21, DeepDungeonFloorKind.Result), PtFloors21To30, out reason), reason);
		Assert.False(DeepDungeonScope.ValidateSnapshot(State(4u, 101, DeepDungeonFloorKind.Unknown), PtFloors21To30, out reason), reason);
	}

	[Fact]
	public void Scope_rejects_invalid_transition_mismatched_and_outside_states()
	{
		Assert.False(DeepDungeonScope.ValidateSnapshot(State(4u, 21, DeepDungeonFloorKind.Mob) with { IsValid = false }, PtFloors21To30, out string reason), reason);
		Assert.False(DeepDungeonScope.ValidateSnapshot(State(4u, 21, DeepDungeonFloorKind.Mob) with { IsInDeepDungeonTerritory = false }, PtFloors21To30, out reason), reason);
		Assert.False(DeepDungeonScope.ValidateSnapshot(State(4u, 21, DeepDungeonFloorKind.Mob) with { IsInDuty = false }, PtFloors21To30, out reason), reason);
		Assert.False(DeepDungeonScope.ValidateSnapshot(State(4u, 21, DeepDungeonFloorKind.Mob) with { IsTransitioning = true }, PtFloors21To30, out reason), reason);
		Assert.False(DeepDungeonScope.ValidateSnapshot(State(4u, 21, DeepDungeonFloorKind.Mob), 1284u, out reason), reason);
		Assert.False(DeepDungeonScope.ValidateSnapshot(State(3u, 21, DeepDungeonFloorKind.Mob), PtFloors21To30, out reason), reason);
		Assert.False(DeepDungeonScope.ValidateSnapshot(State(4u, 21, DeepDungeonFloorKind.Boss), PtFloors21To30, out reason), reason);
	}

	[Fact]
	public void Scope_gate_requires_session_event_and_consistent_snapshot_after_invalidation()
	{
		DeepDungeonStateSnapshot valid = State(4u, 21, DeepDungeonFloorKind.Mob);
		DeepDungeonScopeGate gate = new DeepDungeonScopeGate();
		Assert.True(gate.Evaluate(in valid, in valid, PtFloors21To30, out string reason), reason);
		gate.Invalidate("logout");
		Assert.False(gate.Evaluate(in valid, in valid, PtFloors21To30, out reason), reason);
		Assert.Equal("invalidated:logout", reason);
		gate.NoteSessionEvent();
		Assert.True(gate.Evaluate(in valid, in valid, PtFloors21To30, out reason), reason);

		gate.Invalidate("logout");
		DeepDungeonStateSnapshot invalid = valid with { FloorKind = DeepDungeonFloorKind.Unknown };
		Assert.False(gate.Evaluate(in invalid, in valid, PtFloors21To30, out reason), reason);
		gate.NoteSessionEvent();
		Assert.False(gate.Evaluate(in valid, in invalid, PtFloors21To30, out reason), reason);
		DeepDungeonStateSnapshot mismatched = valid with { Floor = 30 };
		Assert.False(gate.Evaluate(in valid, in mismatched, PtFloors21To30, out reason), reason);
	}

	[Fact]
	public void Scope_excludes_result_floor_even_with_matching_territory()
	{
		Assert.False(DeepDungeonScope.ValidateSnapshot(State(4u, 100, DeepDungeonFloorKind.Result), 1290u, out string reason), reason);
	}

	private static DeepDungeonStateSnapshot State(uint dungeonId, byte floor, DeepDungeonFloorKind kind)
	{
		return new DeepDungeonStateSnapshot(
			IsValid: true,
			IsInDeepDungeonTerritory: true,
			IsInDuty: true,
			DungeonId: dungeonId,
			Floor: floor,
			FloorKind: kind,
			IsTransitioning: false,
			Revision: 1L);
	}
}
