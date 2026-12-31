#nullable enable
using System;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

// The raise path uses the same navigator as entrance and exit operations.
// Detach the helper before cancelling, so later idle frames cannot cancel a
// request which was started by the next owner, even on another floor.
internal sealed class PartyRaiseApproach
{
	private long? _lastProgress;
	private Vector3 _anchor;
	private float _best;
	private long _stationarySince;

	internal static void Release(ref NavigationHelper? helper)
	{
		var owned = helper;
		helper = null;
		owned?.Cancel();
	}

	internal static bool SameTarget(ulong active, FixedPartyRaiseCandidate? selected) =>
		active != 0 && selected is { IsSelf: false, IsAlive: false, IsOnline: true, InDuty: true,
			HasPendingRaise: false } live && live.EntityId == active;

	internal void Reset() => _lastProgress = null;

	internal bool Exhausted(long now, Vector3 position, float remaining, NavigationState status)
	{
		if (status == NavigationState.StuckGiveUp || !float.IsFinite(remaining))
			return true;
		if (!_lastProgress.HasValue || remaining < _best - 0.5f)
		{
			_lastProgress = _stationarySince = now;
			_best = remaining;
			_anchor = position;
			return false;
		}
		// A path can validly go around a corner before getting closer. Bound
		// repeated identical paths as well as horizontal arrival on a ledge.
		if (now - _lastProgress.Value >= 30000) return true;
		if (NavigationRange.Point.Distance(position, _anchor) > 0.5f)
		{
			_anchor = position;
			_stationarySince = now;
		}
		return now - _stationarySince >= 12000;
	}
}
