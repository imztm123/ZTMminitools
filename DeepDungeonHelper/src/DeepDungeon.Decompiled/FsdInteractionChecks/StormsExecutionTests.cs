using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using Xunit;

namespace FsdInteractionChecks;

public sealed unsafe class StormsExecutionTests
{
	private const FloorItemUsePurpose Emergency = FloorItemUsePurpose.EurekaOrthosStormsEmergency;
	private static readonly FloorItemUseKey Storms = new(FloorItemUseKind.Pomander, 12u);

	private static FloorItemExecutor Executor(PomanderManager manager) =>
		new(null!, manager, null, () => default, (_, _) => { }, (_, _) => { });

	private static InstanceContentDeepDungeon Floor28()
	{
		InstanceContentDeepDungeon dd = default;
		dd.DeepDungeonId = 3;
		dd.Floor = 28;
		dd.Items[12].Count = 3;
		DeepDungeon.Fsd.Dalamud.ItemInfoCompat.SetUsable(ref dd.Items[12], true);
		return dd;
	}

	private static bool Allowed(FloorItemExecutor executor, InstanceContentDeepDungeon* dd,
		FarmingMode? mode = FarmingMode.Hoard, int mobs = 3, long now = 1000,
		FloorItemUsePurpose purpose = Emergency, bool boss = false, FixedPartyOptions party = default, uint slot = 12u)
		=> executor.CanDispatchPomander(slot, dd, mode, purpose, boss, party, now, () => mobs);

	[Theory]
	[InlineData(FarmingMode.Hoard)]
	[InlineData(FarmingMode.Aetherpool)]
	[InlineData(FarmingMode.HoardDiscovery)]
	[InlineData(FarmingMode.DeepProgression)]
	[InlineData(FarmingMode.SpeedLeveling)]
	public void Executor_allows_three_or_more_only_for_emergency(FarmingMode mode)
	{
		using var executor = Executor(new PomanderManager());
		var dd = Floor28();
		dd.Items[12].Count = 1;
		for (int mobs = 0; mobs < 3; mobs++)
			Assert.False(Allowed(executor, &dd, mode, mobs));
		Assert.True(Allowed(executor, &dd, mode, 3));
		Assert.True(Allowed(executor, &dd, mode, 5));
		Assert.False(Allowed(executor, &dd, mode, 5, purpose: FloorItemUsePurpose.Automatic));
		dd.Items[12].Count = 3;
		Assert.False(Allowed(executor, &dd, mode, 5, purpose: FloorItemUsePurpose.GoldChestOvercap));
		Assert.False(FloorItemExecutor.CanUsePomanderOnFloor(12, &dd, mode));
		Assert.True(Allowed(executor, &dd, mode, party: new(true, FixedPartyRole.Leader)));
		Assert.False(Allowed(executor, &dd, mode, party: new(true, FixedPartyRole.Member)));
	}

	[Fact]
	public void Executor_rejects_invalid_scope_bans_and_unavailable_stock()
	{
		using var executor = Executor(new PomanderManager());
		var dd = Floor28();
		Assert.False(Allowed(executor, &dd, mode: null));
		Assert.False(Allowed(executor, &dd, mode: (FarmingMode)99));
		Assert.False(Allowed(executor, &dd, boss: true));
		dd.Items[8].Count = 1;
		DeepDungeon.Fsd.Dalamud.ItemInfoCompat.SetUsable(ref dd.Items[8], true);
		Assert.False(Allowed(executor, &dd, slot: 8));
		Assert.True(Allowed(executor, &dd, slot: 8, purpose: FloorItemUsePurpose.Automatic));
		dd.DeepDungeonId = 2;
		Assert.False(Allowed(executor, &dd));
		dd.DeepDungeonId = 3;
		foreach (byte floor in new byte[] { 0, 30, 99, 100 })
		{
			dd.Floor = floor;
			Assert.False(Allowed(executor, &dd));
		}
		dd.Floor = 28;
		dd.DeepDungeonBanId = 1;
		Assert.False(Allowed(executor, &dd));
		dd.DeepDungeonBanId = 0;
		DeepDungeon.Fsd.Dalamud.ItemInfoCompat.SetActive(ref dd.Items[12], true);
		Assert.False(Allowed(executor, &dd));
		DeepDungeon.Fsd.Dalamud.ItemInfoCompat.SetActive(ref dd.Items[12], false);
		DeepDungeon.Fsd.Dalamud.ItemInfoCompat.SetUsable(ref dd.Items[12], false);
		Assert.False(Allowed(executor, &dd));
		DeepDungeon.Fsd.Dalamud.ItemInfoCompat.SetUsable(ref dd.Items[12], true);
		dd.Items[12].Count = 0;
		Assert.False(Allowed(executor, &dd));
	}

	[Fact]
	public void Only_confirmed_emergencies_start_thirty_seconds_across_floor_executors()
	{
		var manager = new PomanderManager();
		using var executor = Executor(manager);
		var dd = Floor28();
		var failed = executor.Session.Begin(Storms, Emergency, 3, DateTime.UtcNow, "retry", false, 0, 0, 0);
		Assert.False(Allowed(executor, &dd));
		executor.Session.ReleaseForRetry(failed);
		executor.ConfirmPending(failed, 500);
		Assert.True(Allowed(executor, &dd));
		var other = executor.Session.Begin(new(FloorItemUseKind.Pomander, 8), FloorItemUsePurpose.Automatic,
			1, DateTime.UtcNow, "other", false, 0, 0, 0);
		executor.ConfirmPending(other, 900);
		Assert.True(Allowed(executor, &dd));
		var pending = executor.Session.Begin(Storms, Emergency, 3, DateTime.UtcNow, "first", false, 0, 0, 0);
		executor.ConfirmPending(pending, 1000);
		dd.Items[12].Count = 2;
		Assert.False(Allowed(executor, &dd, now: 30999));
		Assert.False(Allowed(executor, &dd, mobs: 2, now: 31000));
		Assert.True(Allowed(executor, &dd, now: 31000));
		var again = executor.Session.Begin(Storms, Emergency, 2, DateTime.UtcNow, "second", false, 0, 0, 0);
		executor.ConfirmPending(again, 31500);
		executor.Dispose();
		using var next = Executor(manager);
		dd.Floor = 29;
		dd.Items[12].Count = 1;
		Assert.False(Allowed(next, &dd, now: 61499));
		Assert.True(Allowed(next, &dd, now: 61500));
	}
}
