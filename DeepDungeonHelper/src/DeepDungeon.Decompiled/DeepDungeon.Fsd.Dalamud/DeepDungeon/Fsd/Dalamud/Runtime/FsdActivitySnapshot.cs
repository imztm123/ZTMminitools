// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
#nullable enable
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal enum FsdActivityKind
{
	Unknown,
	Standby,
	Completed,
	ErrorStopped,
	Paused,
	LeavingDuty,
	DeletingSave,
	Transitioning,
	ObservingUnavailable,
	ApproachingEntry,
	ReadingSave,
	CreatingSave,
	EnteringDungeon,
	ConfirmingFloor,
	WaitingIntuition,
	SearchingHoard,
	MovingToHoard,
	AdjustingChestPosition,
	ConfirmingChestConditions,
	WaitingChestResult,
	OpeningNormalChest,
	ClearingMonsters,
	InCombat,
	BossCombat,
	MovingToPassage,
	Replanning,
	WaitingForParty,
	WaitingForUnlock,
	WaitingForLamp,
    WaitingForRecovery
}

internal enum FsdActivityTone
{
	Muted,
	Normal,
	Waiting,
	Combat,
	Complete,
	Error
}

internal enum OpenChestActivityPhase
{
	Opening,
	AdjustingPosition,
	ConfirmingConditions,
	WaitingResult,
	Exhausted
}

internal readonly record struct OpenChestActivityProjection(
	OpenChestActivityPhase Phase,
	bool IsHoardTarget,
	int? Attempts,
	float? Distance);

internal readonly record struct FloorActivityProjection(
	bool Available,
	FloorPhase Phase,
	bool InCombat,
	bool BossFloor,
	bool PassageOpen,
	bool HasObjectiveOperation,
	FloorObjectiveKind CurrentObjective,
	FloorObjectiveKind SelectedObjective,
	ObjectiveSiteKind? PlannedSiteKind,
	FloorChestKind? PlannedSiteChest,
	bool PlannedSiteHoardTarget,
	string? BlockedWorkReason,
	bool HoardAcquired,
	HoardEvidenceState HoardEvidenceState,
	bool WaitingForIntuition,
	OpenChestActivityProjection? ActiveChest,
	bool BossEncounterActive,
	bool IsReplanning,
	double? NoProgressIdleSeconds,
	bool WaitingForParty = false,
	bool WaitingForUnlock = false,
	bool WaitingForLamp = false,
    bool WaitingForRecovery = false);

internal readonly record struct FsdActivityInputs(
	long SessionGeneration,
	bool IsActive,
	bool CanStop,
	bool Paused,
	bool ErrorStopped,
	string? ErrorReason,
	bool LeavingDuty,
	bool DeletingSave,
	bool Transitioning,
	bool ObservingUnavailable,
	bool PlayerDead,
	string? DungeonName,
	int? Floor,
	bool HasValidFloor,
	bool Completed,
	bool OutsideApproachingEntry,
	bool OutsideReadingSave,
	bool OutsideCreatingSave,
	bool OutsideEnteringDungeon,
	bool OutsideDeletingSave,
	bool OutsideLeavingDuty,
	FloorActivityProjection? FloorActivity);

internal readonly record struct FsdActivitySnapshot(
	long SessionGeneration,
	bool IsActive,
	bool CanStop,
	string? DungeonName,
	int? Floor,
	bool HasValidFloor,
	FsdActivityKind Kind,
	string? TargetKind,
	float? Distance,
	int? Attempts,
	double? WaitSeconds,
	string? Reason);

internal static class FsdActivityProjector
{
	internal static bool PausedForSnapshot(bool active, bool progressionPauseLocked)
	{
		return !active && progressionPauseLocked;
	}

	internal static FsdActivitySnapshot Project(FsdActivityInputs input)
	{
		FsdActivitySnapshot Result(FsdActivityKind kind, string? target = null, float? distance = null, int? attempts = null, double? waitSeconds = null, string? reason = null)
		{
			return new FsdActivitySnapshot(
				input.SessionGeneration,
				input.IsActive,
				input.CanStop,
				input.DungeonName,
				input.HasValidFloor ? input.Floor : null,
				input.HasValidFloor && input.Floor.HasValue,
				kind,
				target,
				distance,
				attempts,
				waitSeconds,
				reason);
		}

		if (input.ErrorStopped)
		{
			return Result(FsdActivityKind.ErrorStopped, reason: input.ErrorReason);
		}
		if (input.Paused)
		{
			return Result(FsdActivityKind.Paused);
		}
		if (input.DeletingSave)
		{
			return Result(FsdActivityKind.DeletingSave);
		}
		if (input.LeavingDuty)
		{
			return Result(FsdActivityKind.LeavingDuty);
		}
		if (input.Transitioning)
		{
			return Result(FsdActivityKind.Transitioning);
		}
		if (input.ObservingUnavailable)
		{
			return Result(FsdActivityKind.ObservingUnavailable);
		}
		if (input.IsActive)
		{
			if (input.PlayerDead)
			{
				return Result(FsdActivityKind.ErrorStopped, reason: "角色死亡");
			}
			if (input.FloorActivity is { Available: true } floor)
			{
                if (floor.WaitingForRecovery && (!floor.BossFloor && !floor.BossEncounterActive || floor.BossFloor && !floor.InCombat))
                    return Result(FsdActivityKind.WaitingForRecovery);
				if (floor.InCombat || floor.BossEncounterActive || floor.CurrentObjective == FloorObjectiveKind.DefeatBoss)
				{
					return Result(floor.BossFloor || floor.BossEncounterActive || floor.CurrentObjective == FloorObjectiveKind.DefeatBoss ? FsdActivityKind.BossCombat : FsdActivityKind.InCombat);
				}
				if (floor.Phase == FloorPhase.FloorSetup)
				{
					return Result(FsdActivityKind.ConfirmingFloor, waitSeconds: floor.NoProgressIdleSeconds);
				}
				if (floor.ActiveChest is { } chest)
				{
					string target = chest.IsHoardTarget ? "隐藏宝藏" : "普通宝箱";
					return chest.Phase switch
					{
						OpenChestActivityPhase.AdjustingPosition => Result(FsdActivityKind.AdjustingChestPosition, target, chest.Distance, chest.Attempts, floor.NoProgressIdleSeconds),
						OpenChestActivityPhase.ConfirmingConditions => Result(FsdActivityKind.ConfirmingChestConditions, target, chest.Distance, chest.Attempts, floor.NoProgressIdleSeconds),
						OpenChestActivityPhase.WaitingResult => Result(FsdActivityKind.WaitingChestResult, target, chest.Distance, chest.Attempts, floor.NoProgressIdleSeconds),
						OpenChestActivityPhase.Opening when chest.IsHoardTarget => Result(FsdActivityKind.MovingToHoard, target, chest.Distance, chest.Attempts, floor.NoProgressIdleSeconds),
						OpenChestActivityPhase.Opening => Result(FsdActivityKind.OpeningNormalChest, target, chest.Distance, chest.Attempts, floor.NoProgressIdleSeconds),
						_ => Result(FsdActivityKind.Replanning, target, chest.Distance, chest.Attempts, floor.NoProgressIdleSeconds)
					};
				}
				if (floor.WaitingForIntuition)
				{
					return Result(FsdActivityKind.WaitingIntuition, waitSeconds: floor.NoProgressIdleSeconds);
				}
				if (floor.WaitingForLamp) return Result(FsdActivityKind.WaitingForLamp);
				if (floor.WaitingForParty) return Result(FsdActivityKind.WaitingForParty);
				if (floor.WaitingForUnlock) return Result(FsdActivityKind.WaitingForUnlock);
				FsdActivitySnapshot? current = floor.CurrentObjective switch
				{
					FloorObjectiveKind.OpenVisibleBandedChest => Result(FsdActivityKind.OpeningNormalChest, "普通宝箱", waitSeconds: floor.NoProgressIdleSeconds),
					FloorObjectiveKind.OpenPlannedChest => Result(FsdActivityKind.OpeningNormalChest, "计划宝箱", waitSeconds: floor.NoProgressIdleSeconds),
					FloorObjectiveKind.CompleteKnownHoard => Result(FsdActivityKind.MovingToHoard, "隐藏宝藏", waitSeconds: floor.NoProgressIdleSeconds),
					FloorObjectiveKind.DiscoverHoard => Result(FsdActivityKind.SearchingHoard, "宝藏", waitSeconds: floor.NoProgressIdleSeconds),
					FloorObjectiveKind.ActivatePassage => Result(FsdActivityKind.MovingToPassage, "传送门", waitSeconds: floor.NoProgressIdleSeconds),
					FloorObjectiveKind.EnterPassage => Result(FsdActivityKind.MovingToPassage, "传送门", waitSeconds: floor.NoProgressIdleSeconds),
					FloorObjectiveKind.FindPassage => Result(FsdActivityKind.MovingToPassage, "传送门", waitSeconds: floor.NoProgressIdleSeconds),
					FloorObjectiveKind.FinishCombatBeforePassage => Result(FsdActivityKind.ClearingMonsters, waitSeconds: floor.NoProgressIdleSeconds),
					_ => null
				};
				if (current.HasValue)
				{
					return current.Value;
				}
				if (floor.PlannedSiteKind.HasValue)
				{
					string? target = floor.PlannedSiteKind.Value switch
					{
						ObjectiveSiteKind.ConfirmedChest => floor.PlannedSiteHoardTarget ? "隐藏宝藏" : "普通宝箱",
						ObjectiveSiteKind.Passage or ObjectiveSiteKind.PassageSearch => "传送门",
						ObjectiveSiteKind.Quota => "怪物",
						ObjectiveSiteKind.Hoard or ObjectiveSiteKind.HoardIndicator => "宝藏",
						_ => null
					};
					FsdActivityKind kind = floor.PlannedSiteKind.Value switch
					{
						ObjectiveSiteKind.ConfirmedChest => floor.PlannedSiteHoardTarget ? FsdActivityKind.MovingToHoard : FsdActivityKind.OpeningNormalChest,
						ObjectiveSiteKind.Passage or ObjectiveSiteKind.PassageSearch => FsdActivityKind.MovingToPassage,
						ObjectiveSiteKind.Quota => FsdActivityKind.ClearingMonsters,
						ObjectiveSiteKind.Hoard or ObjectiveSiteKind.HoardIndicator => FsdActivityKind.MovingToHoard,
						ObjectiveSiteKind.Candidate or ObjectiveSiteKind.RoomProbe or ObjectiveSiteKind.Interactable or ObjectiveSiteKind.Roam => FsdActivityKind.SearchingHoard,
						_ => FsdActivityKind.Replanning
					};
					return Result(kind, target, waitSeconds: floor.NoProgressIdleSeconds, reason: floor.BlockedWorkReason);
				}
				if (floor.IsReplanning || floor.NoProgressIdleSeconds.HasValue || !string.IsNullOrWhiteSpace(floor.BlockedWorkReason))
				{
					return Result(FsdActivityKind.Replanning, waitSeconds: floor.NoProgressIdleSeconds, reason: floor.BlockedWorkReason);
				}
				return Result(FsdActivityKind.Replanning, waitSeconds: floor.NoProgressIdleSeconds);
			}
			if (input.OutsideDeletingSave)
			{
				return Result(FsdActivityKind.DeletingSave);
			}
			if (input.OutsideLeavingDuty)
			{
				return Result(FsdActivityKind.LeavingDuty);
			}
			if (input.OutsideCreatingSave)
			{
				return Result(FsdActivityKind.CreatingSave);
			}
			if (input.OutsideReadingSave)
			{
				return Result(FsdActivityKind.ReadingSave);
			}
			if (input.OutsideEnteringDungeon)
			{
				return Result(FsdActivityKind.EnteringDungeon);
			}
			if (input.OutsideApproachingEntry)
			{
				return Result(FsdActivityKind.ApproachingEntry);
			}
			return Result(FsdActivityKind.Replanning);
		}
		if (input.Completed)
		{
			return Result(FsdActivityKind.Completed);
		}
		return Result(FsdActivityKind.Standby);
	}
}
