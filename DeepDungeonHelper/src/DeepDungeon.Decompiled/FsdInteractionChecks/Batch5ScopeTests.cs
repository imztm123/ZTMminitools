using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class Batch5ScopeTests
{
	private const uint PtFloors21To30 = 1283u;

    private sealed class ResultSource(DeepDungeonStateSnapshot snapshot,uint territory) : IDeepDungeonLiveSnapshotSource
    {
        internal DeepDungeonStateSnapshot Live=snapshot;
        internal uint Zone=territory;
        public bool TryReadLive(out DeepDungeonStateSnapshot state,out uint id,out string reason)
        {
            state=Live;id=Zone;
            return DeepDungeonScope.ValidateLiveSample(in state,id,out reason);
        }
    }

    [Theory]
    [InlineData(1u,200,607u)]
    [InlineData(2u,100,785u)]
    [InlineData(3u,100,1108u)]
    [InlineData(4u,100,1290u)]
    public void Result_speed_and_sprint_use_fresh_scope_without_enabling_height_or_other_hooks(uint area,byte floor,uint territory)
    {
        var state=new DeepDungeonStateSnapshot(true,true,true,area,floor,DeepDungeonFloorKind.Result,false,10);
        Assert.True(DeepDungeonScope.ValidateLiveSample(in state,territory,out _));
        Assert.False(DeepDungeonScope.ValidateSnapshot(in state,territory,out _));
        var source=new ResultSource(state,territory);
        using var service=new DeepDungeonScopeService(bindEvents:false,liveSource:source);
        using var travel=service.AcquireConsumer("travel",allowResultTravel:true);
        using var other=service.AcquireConsumer("normal");
        service.Update(state);
        service.RefreshHeightPermission(state);
        Assert.False(service.HeightOffsetAllowed);
        Assert.False(other.TryEvaluate(state,out _,out _));
        Assert.False(other.TryAuthorizeManual(out _,out _));
        Assert.True(travel.TryEvaluate(state,out _,out var why),why);
        Assert.True(travel.TryEvaluateCurrent(out _,out _));
        Assert.True(travel.TryAuthorizeManual(out _,out _));
        source.Live=state with {IsTransitioning=true};
        Assert.False(travel.TryEvaluateCurrent(out _,out _));
        source.Live=state with {IsInDuty=false};
        Assert.False(travel.TryAuthorizeManual(out _,out _));
        source.Live=state with {Floor=(byte)(floor-1)};
        Assert.False(travel.TryEvaluateCurrent(out _,out _));
        source.Live=state;
        source.Zone=1234;
        Assert.False(travel.TryEvaluateCurrent(out _,out _));
        source.Zone=territory;
        service.Invalidate("logout");
        Assert.False(travel.TryEvaluateCurrent(out _,out _));
    }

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
