using System;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud;

internal sealed class DeepDungeonScopeGate
{
	private readonly IDeepDungeonLiveSnapshotSource _liveSource;

	private DeepDungeonStateSnapshot _engineSnapshot;

	internal DeepDungeonScopeGate(IDeepDungeonLiveSnapshotSource? liveSource = null)
	{
		_liveSource = liveSource ?? new NativeDeepDungeonLiveSnapshotSource();
	}

	private bool _hasEngineSnapshot;

	private bool _invalidated;

	private bool _sessionEventAfterInvalidation;

	private string _invalidationReason = string.Empty;

	internal bool IsInvalidated => _invalidated;

	internal bool HasEngineSnapshot => _hasEngineSnapshot;

	internal long EngineSnapshotRevision => _engineSnapshot.Revision;

	internal void Invalidate(string reason)
	{
		_invalidated = true;
		_sessionEventAfterInvalidation = false;
		_hasEngineSnapshot = false;
		_invalidationReason = reason;
	}

	internal void NoteSessionEvent()
	{
		if (_invalidated)
		{
			_sessionEventAfterInvalidation = true;
		}
	}

	internal void ObserveEngineSnapshot(in DeepDungeonStateSnapshot engineSnapshot)
	{
		_engineSnapshot = engineSnapshot;
		_hasEngineSnapshot = true;
	}

	internal bool TryEvaluate(in DeepDungeonStateSnapshot engineSnapshot, out DeepDungeonStateSnapshot liveSnapshot, out string reason, bool allowResultTravel = false)
	{
		liveSnapshot = default(DeepDungeonStateSnapshot);
		if (!_hasEngineSnapshot)
		{
			reason = "engine-snapshot-missing";
			return false;
		}
		if (!SameSnapshot(in _engineSnapshot, in engineSnapshot))
		{
			reason = "engine-snapshot-stale";
			return false;
		}
		return TryEvaluateCurrent(out liveSnapshot, out reason, allowResultTravel);
	}

	internal bool TryEvaluateCurrent(out DeepDungeonStateSnapshot liveSnapshot, out string reason, bool allowResultTravel = false)
	{
		liveSnapshot = default(DeepDungeonStateSnapshot);
		if (!_hasEngineSnapshot)
		{
			reason = _invalidated ? "invalidated:" + _invalidationReason : "engine-snapshot-missing";
			return false;
		}
		if (!_liveSource.TryReadLive(out liveSnapshot, out uint territoryId, out reason))
		{
			return false;
		}
		return Evaluate(in _engineSnapshot, in liveSnapshot, territoryId, out reason, allowResultTravel);
	}

	internal bool TryAuthorizeManual(out DeepDungeonStateSnapshot liveSnapshot, out string reason, bool allowResultTravel = false)
	{
		return TryEvaluateCurrent(out liveSnapshot, out reason, allowResultTravel);
	}

	internal bool Evaluate(in DeepDungeonStateSnapshot engineSnapshot, in DeepDungeonStateSnapshot liveSnapshot, out string reason)
	{
		return Evaluate(in engineSnapshot, in liveSnapshot, Service.ClientState.TerritoryType, out reason);
	}

	internal bool Evaluate(in DeepDungeonStateSnapshot engineSnapshot, in DeepDungeonStateSnapshot liveSnapshot, uint territoryId, out string reason, bool allowResultTravel = false)
	{
		if (!EvaluateReadOnly(in engineSnapshot, in liveSnapshot, territoryId, out reason, allowResultTravel))
		{
			return false;
		}
		if (_invalidated)
		{
			_invalidated = false;
			_sessionEventAfterInvalidation = false;
			_invalidationReason = string.Empty;
		}
		reason = string.Empty;
		return true;
	}

	internal bool EvaluateReadOnly(in DeepDungeonStateSnapshot engineSnapshot, in DeepDungeonStateSnapshot liveSnapshot, uint territoryId, out string reason, bool allowResultTravel = false)
	{
		if (_invalidated && !_sessionEventAfterInvalidation)
		{
			reason = "invalidated:" + _invalidationReason;
			return false;
		}
		if (!DeepDungeonScope.ValidateSnapshot(in engineSnapshot, territoryId, out reason, allowResultTravel))
		{
			return false;
		}
		if (!DeepDungeonScope.ValidateSnapshot(in liveSnapshot, territoryId, out reason, allowResultTravel))
		{
			return false;
		}
		if (!SameScope(in engineSnapshot, in liveSnapshot))
		{
			reason = "snapshot-live-mismatch";
			return false;
		}
		reason = string.Empty;
		return true;
	}

	private static bool SameSnapshot(in DeepDungeonStateSnapshot left, in DeepDungeonStateSnapshot right)
	{
		return left.Revision == right.Revision
			&& SameScope(in left, in right);
	}

	private static bool SameScope(in DeepDungeonStateSnapshot left, in DeepDungeonStateSnapshot right)
	{
		return left.IsValid == right.IsValid
			&& left.IsInDeepDungeonTerritory == right.IsInDeepDungeonTerritory
			&& left.IsInDuty == right.IsInDuty
			&& left.DungeonId == right.DungeonId
			&& left.Floor == right.Floor
			&& left.FloorKind == right.FloorKind
			&& left.IsTransitioning == right.IsTransitioning;
	}
}
