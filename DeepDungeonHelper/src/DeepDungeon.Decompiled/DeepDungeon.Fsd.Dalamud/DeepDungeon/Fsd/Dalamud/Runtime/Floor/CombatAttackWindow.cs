using System;
using System.Numerics;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal struct CombatAttackWindow
{
	internal DateTime StartedAt;
	internal DateTime ContinuousSince;
	internal TimeSpan Elapsed;

	internal void Observe(bool canAttack, DateTime now, TimeSpan delta)
	{
		if (!canAttack)
		{
			ContinuousSince = default;
			return;
		}
		if (StartedAt == default) StartedAt = now;
		if (ContinuousSince == default) ContinuousSince = now;
		else Elapsed += delta;
	}

	internal void Interrupt() => this = default;

	internal static bool CanReposition(bool proactive, bool boss, bool engaged, bool passageOpen, float range) =>
		proactive && !boss && !engaged && !passageOpen && range >= 15f;

	internal static bool ShouldSwitch(bool canReposition, float offset, bool alternativeBlockedRaise,
		bool unanswered, bool repositioned) =>
		canReposition && offset < 0 && alternativeBlockedRaise && unanswered && repositioned;
}

// Only a failed ranged pull excludes a neighbourhood. Normal path, chest and
// melee goals keep the runtime's original point tolerance.
internal sealed class FailedAttackStands
{
	private readonly Vector3[] _points = new Vector3[CombatAttackNoProgressTracker.MaxConsecutiveRejections];
	private ulong _id;
	private int _count;
	internal void Clear() => _count = 0;

	internal void Reject(ulong id, Vector3 player)
	{
		if (_id != id) Clear();
		_id = id;
		if (_count == _points.Length) Clear();
		_points[_count++] = player;
	}

	internal PullResetGuard Retry;
    internal bool Blocks(ulong id, Vector3 point)
    {
        if (Retry?.Blocks(id,point)==true) return true;
		if (id != _id) return false;
		for (int i = 0; i < _count; i++)
		{
			var offset = point - _points[i];
			if (offset.X * offset.X + offset.Z * offset.Z < 4f) return true;
		}
		return false;
	}

	internal bool Repositioned(ulong id, Vector3 point) => id == _id && _count > 0 && !Blocks(id, point);
}
