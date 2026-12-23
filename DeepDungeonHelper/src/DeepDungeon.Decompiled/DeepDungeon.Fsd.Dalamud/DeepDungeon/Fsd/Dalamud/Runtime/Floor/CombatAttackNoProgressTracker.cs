// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-22.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed class CombatAttackNoProgressTracker
{
	internal const int MaxConsecutiveRejections = 3;

	private ulong _targetId;

	private int _rejections;

	internal int Rejections => _rejections;

	internal void Reset(ulong targetId)
	{
		_targetId = targetId;
		_rejections = 0;
	}

	internal bool RecordRejection(ulong targetId, bool inCombat, bool targetHpDropped, bool targetChanged)
	{
		if (targetChanged || targetId != _targetId || inCombat || targetHpDropped)
		{
			_targetId = targetId;
			_rejections = 0;
			return false;
		}

		_rejections++;
		return _rejections >= MaxConsecutiveRejections;
	}
}
