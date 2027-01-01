#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-24.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;

namespace DeepDungeon.Fsd.Core;

public sealed record FarmingPlan(FarmingMode Mode, SaveUse SaveUse, int StartFloor, int TargetCycles, bool Infinite, bool BandedEnabled, bool OpenGold, bool OpenSilver, bool OpenBronze)
{
	public bool SummitRush { get; init; }
    public TargetHoard? Target { get; init; }
    public HoardBand? TargetBand => Target == null ? null : HoardBand.Find(DungeonId,Target.Item);

    // Keep the session and its ownership policy in Hoard. Only the active
    // set's work orders, strategy key, items and combat policy see SpeedLeveling.
    public FarmingPlan ForSet(int floor, FarmingTargets speed)
    {
        if (TargetBand is not { } band || floor>=band.First) return this;
        return this with { Mode=FarmingMode.SpeedLeveling, BandedEnabled=false,
            OpenGold=!TeamMember && speed.Gold, OpenSilver=!TeamMember && speed.Silver,
            OpenBronze=!TeamMember && speed.Bronze };
    }
    // Only an explicit repeat choice may turn a borrowed climb into a later
    // *new* run. The current saved session never acquires reset authority.
    public bool ClimbSeries { get; init; }
    // An exclusion only. -1 means an in-duty takeover with no observed slot.
    // It can never establish ownership or be used to select a row for deletion.
    public int? PreservedClimbSlot { get; init; }
    public bool MayCreateIn(int slot,System.Collections.Generic.IReadOnlyList<SaveSlotSnapshot>? rows)
    {
        if (PreservedClimbSlot==null) return true;
        return ValidSeries() && FreshSeries && slot is 0 or 1 && slot!=PreservedClimbSlot &&
            rows is { Count:2 } && rows[slot].Index==slot && rows[slot] is {Empty:true,Enterable:true,StartFloor:0} &&
            rows[1-slot].Index==1-slot && !rows[1-slot].Empty && rows[1-slot].StartFloor==MaxFloor &&
            !string.IsNullOrWhiteSpace(rows[1-slot].RowFingerprint);
    }
    public int ClimbsDone { get; init; }
    public bool FreshSeries => ClimbSeries && SaveUse==SaveUse.Create;
    public bool AnotherClimb => ClimbSeries && (Infinite || ClimbsDone<TargetCycles-1);
    public bool ValidSeries() => ClimbSeries && Mode==FarmingMode.DeepProgression &&
        DungeonId is >=1 and <=4 && !EmergencyTakeover && !HoldAfterClear && !HoldOnFailure &&
        !StopAfterFloor.HasValue && Target==null && TargetCycles>=1 &&
        ClimbsDone>=0 && ClimbsDone<int.MaxValue && (Infinite || TargetCycles>1 && ClimbsDone<TargetCycles) &&
        (PreservedClimbSlot==null || FreshSeries && ClimbsDone>0 && PreservedClimbSlot is >=-1 and <=1) &&
        (IsSavedClimb ? ClimbsDone==0 : FreshSeries && StartFloor==(SummitRush?SummitEntry(DungeonId):1)) &&
        (!FixedParty.Enabled || IsTeam && TeamRoster is { Length:64 } && MemberCount is >=1 and <=3 &&
            (TeamMember ? MemberIndex>=0 && MemberIndex<MemberCount : FixedParty.Role==FixedPartyRole.Leader && MemberIndex==-1));

    // Separate the fresh/borrowed, finite/unlimited and round identities on the wire.
    public string ClimbMarker => ClimbSeries ? FormattableString.Invariant(
        $"L{(Infinite?0:TargetCycles)}.{ClimbsDone}.") : "";

	public bool IsSavedClimb => SaveUse == SaveUse.SavedClimb;

	public bool ValidSavedClimb() => IsSavedClimb && Mode == FarmingMode.DeepProgression
		&& DungeonId is >= 1 and <= 4 && StartFloor >= 1 && StartFloor <= TerminalEntryFloor && StartFloor % 10 == 1
		&& (ClimbSeries ? ValidSeries() : TargetCycles == 1 && !Infinite) && !EmergencyTakeover && Target==null
        && (!FixedParty.Enabled || (IsTeam && TeamRoster is { Length:64 } && MemberCount is >=1 and <=3 &&
            ((FixedParty.Role==FixedPartyRole.Leader && MemberIndex==-1) ||
             (FixedParty.Role==FixedPartyRole.Member && MemberIndex>=0 && MemberIndex<MemberCount))))
		&& !StopAfterFloor.HasValue && !HoldAfterClear && !HoldOnFailure;
	public bool PalaceSilverConfigured { get; init; }
	public bool AllowPalaceSilver => DungeonId == 1 && Mode == FarmingMode.DeepProgression && !IsTeam;
	public static int SummitEntry(uint dungeonId) => SpeedLevelingPolicy.GetEntryFloors(dungeonId)[^1];

	public bool IsTeam => FixedParty.Enabled && (Mode is FarmingMode.DeepProgression or FarmingMode.Hoard ||
        Target != null && Mode==FarmingMode.SpeedLeveling);
	public bool TeamMember => IsTeam && FixedParty.Role == FixedPartyRole.Member;
	public string TeamRoster { get; init; } = "";
	public int MemberIndex { get; init; }
	public int MemberCount { get; init; }

	public string DisplayName => SummitRush && IsTeam ? "组队快速登顶" : SummitRush ? "登顶速刷" : IsTeam ? (Mode == FarmingMode.Hoard ? "组队挖宝" : "组队登顶") : Mode switch
	{
		FarmingMode.Hoard => "挖宝藏", 
		FarmingMode.Aetherpool => "强化／陶片", 
		FarmingMode.HoardDiscovery => "宝藏发现成就", 
		FarmingMode.SpeedLeveling => "速刷练级", 
		_ => "死灵术士", 
	};

	public uint DungeonId { get; init; } = 4u;

	public FixedPartyOptions FixedParty { get; init; } = FixedPartyOptions.Disabled;

	public bool IsEurekaOrthos => EurekaOrthosPolicy.IsEurekaOrthos(DungeonId);

	public int MaxFloor
	{
		get
		{
			if (DungeonId != 1)
			{
				return 100;
			}
			return 200;
		}
	}

	public int TerminalEntryFloor => MaxFloor - 9;

	public int? StopAfterFloor { get; init; }

	public bool HoldOnFailure { get; init; }

	public bool HoldAfterClear { get; init; }

	public bool EmergencyTakeover { get; init; }

	public bool StopsForTerminalReview
	{
		get
		{
			if (Mode == FarmingMode.DeepProgression)
			{
				return StopAfterFloor == MaxFloor;
			}
			return false;
		}
	}

	public bool ReusesSave
	{
		get
		{
			FarmingMode mode = Mode;
			return mode == FarmingMode.Aetherpool || mode == FarmingMode.HoardDiscovery;
		}
	}

	public bool ShowsDetailedMap
	{
		get
		{
			if (Target == null && DungeonId == 4u && Mode == FarmingMode.Hoard)
			{
				return BandedEnabled;
			}
			return false;
		}
	}

	public string CycleUnit
	{
		get
		{
			if (Mode != FarmingMode.DeepProgression)
			{
				if (Mode == FarmingMode.SpeedLeveling)
				{
					return "速刷轮数";
				}
				if (Mode != FarmingMode.Hoard)
				{
					return "采集轮数";
				}
				return "挖宝轮数";
			}
			return "登顶次数";
		}
	}

	public static bool TryCreate(FarmingMode mode, SaveUse saveUse, int startFloor, int cycles, bool infinite, bool hoard, bool gold, bool silver, bool bronze, out FarmingPlan? plan, out string error, uint dungeonId = 4u)
		=> TryCreateForRun(mode, saveUse, startFloor, cycles, infinite, hoard, gold, silver, bronze, out plan, out error, dungeonId, false);

	public static bool TryCreateForRun(FarmingMode mode, SaveUse saveUse, int startFloor, int cycles, bool infinite, bool hoard, bool gold, bool silver, bool bronze, out FarmingPlan? plan, out string error, uint dungeonId, bool summitRush)
	{
		plan = null;
		bool validStart = startFloor == (summitRush ? SummitEntry(dungeonId) : 1);
		object obj;
		if (!Enum.IsDefined(mode) || !Enum.IsDefined(saveUse))
		{
			obj = "未知玩法或存档用途。";
		}
		else if (dungeonId != 1 && dungeonId != 2 && !EurekaOrthosPolicy.IsEurekaOrthos(dungeonId) && dungeonId != 4)
		{
			obj = "不支援此地宫。";
		}
		else if (summitRush && mode != FarmingMode.DeepProgression)
		{
			obj = "登顶速刷只支持深层攻略。";
		}
		else if (mode == FarmingMode.SpeedLeveling && saveUse != SaveUse.Create)
		{
			obj = "速刷练级只使用空槽位新建存档。";
		}
		else if (mode == FarmingMode.SpeedLeveling && !SpeedLevelingPolicy.IsValidEntry(dungeonId, startFloor))
		{
			obj = "速刷练级入口层段与地宫设定不符。";
		}
		else if (cycles < 1)
		{
			obj = "循环次数必须至少为 1。";
		}
		else if (mode == FarmingMode.Hoard && saveUse != SaveUse.Create)
		{
			obj = "固定层段模式只使用空槽位新建存档，不接受既有存档。";
		}
		else if ((mode == FarmingMode.Aetherpool || mode == FarmingMode.HoardDiscovery) && saveUse != SaveUse.Prepared)
		{
			obj = "此玩法需要唯一的准备存档。";
		}
		else if (mode == FarmingMode.Aetherpool && !silver && !bronze)
		{
			obj = "强化／陶片玩法至少选择银箱或铜箱。";
		}
		else if (FarmingTargetPolicy.IsValid(mode, new FarmingTargets(hoard, gold, silver, bronze))
			|| (dungeonId == 1 && mode == FarmingMode.DeepProgression && !hoard && gold && !bronze))
		{
			if (mode == FarmingMode.DeepProgression && (saveUse != SaveUse.Create || !validStart))
			{
				obj = "深层攻略起点与地宫设定不符。";
			}
			else
			{
				obj = ((mode == FarmingMode.Hoard && saveUse == SaveUse.Create && !HoardEntryPolicy.IsValidEntry(dungeonId, startFloor))
					? (dungeonId == 4u ? "目前固定层段挖宝支援 PT 21–30、31–40、71–80。" : "此挖宝入口层段与地宫设定不符。")
					: string.Empty);
			}
		}
		else
		{
			obj = "此模式的宝藏／宝箱选项不相容。";
		}
		error = (string)obj;
		if (error.Length != 0)
		{
			return false;
		}
		plan = new FarmingPlan(mode, saveUse, (saveUse != SaveUse.Prepared) ? startFloor : 0, cycles, infinite, hoard, gold, silver, bronze)
		{
			DungeonId = dungeonId,
			SummitRush = summitRush
		};
		return true;
	}

    public static bool TryTarget(uint area,TargetHoard goal,FarmingTargets chests,out FarmingPlan? plan)
    {
        plan=null;
        if (!goal.Valid(area)) return false;
        var band=HoardBand.Find(area,goal.Item)!;
        plan=new FarmingPlan(FarmingMode.Hoard,SaveUse.Create,band.FirstEntry,Math.Max(1,goal.Rounds),goal.Rounds==0,
            true,chests.Gold,chests.Silver,chests.Bronze) { DungeonId=area, Target=goal };
        return true;
    }

}
