// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal enum HoardAbandonDecision
{
	NotEligible,
	Stabilizing,
	Abandoned
}

internal readonly record struct HoardAbandonConditions(
	string TargetKey,
	bool HoardMode,
	bool NormalMonsterFloor,
	bool HoardDiscoveryConfirmed,
	bool WaitingForIntuition,
	bool TargetExhaustedWithoutOtherChests,
	bool NoOtherTreasureWork,
	bool NoActiveChestOperation,
	bool PlayerAlive,
	bool InCombat,
	bool Transitioning,
	bool EvidenceValid)
{
	internal bool Eligible =>
		!string.IsNullOrEmpty(TargetKey)
		&& HoardMode
		&& NormalMonsterFloor
		&& HoardDiscoveryConfirmed
		&& !WaitingForIntuition
		&& TargetExhaustedWithoutOtherChests
		&& NoOtherTreasureWork
		&& NoActiveChestOperation
		&& PlayerAlive
		&& !InCombat
		&& !Transitioning
		&& EvidenceValid;
}

internal sealed class HoardAbandonPolicy
{
	internal const double StableSeconds = 3.0;

	private string _targetKey = string.Empty;

	private DateTime _stableSinceUtc;

	internal HoardAbandonDecision Observe(in HoardAbandonConditions conditions, DateTime nowUtc)
	{
		if (!string.Equals(_targetKey, conditions.TargetKey, StringComparison.Ordinal))
		{
			_targetKey = conditions.TargetKey;
			_stableSinceUtc = default(DateTime);
		}
		if (!conditions.Eligible)
		{
			_stableSinceUtc = default(DateTime);
			return HoardAbandonDecision.NotEligible;
		}
		if (_stableSinceUtc == default(DateTime))
		{
			_stableSinceUtc = nowUtc;
		}
		return (nowUtc - _stableSinceUtc).TotalSeconds >= StableSeconds
			? HoardAbandonDecision.Abandoned
			: HoardAbandonDecision.Stabilizing;
	}

	internal void Reset()
	{
		_targetKey = string.Empty;
		_stableSinceUtc = default(DateTime);
	}
}
