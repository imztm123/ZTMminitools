#nullable enable
using System;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal sealed class ChaseMobsOp : FloorOperation
{
	private const int OpPriority = 10;

	private const int NavBudgetPerTarget = 4;

	private bool _navigationClaimed;

	private bool _quotaSearchExhausted;

	private QuotaSearchRoom? _searchRoom;

	private NavigateOp? _searchNav;

	private DateTime _searchArrivedAt;

	private DateTime _nextSearch;

	// Repeatedly reacquiring a far-away target at the object-table boundary
	// can cancel the same room search before the player ever reaches its center.
	private readonly Action<string, object>? _record;
	private ulong _farTarget, _lostTarget, _previousLoss;
    private DateTime _previousLossAt;
	private int _targetRoom = -1;
	private DateTime _lostAt, _commitUntil;
	private const float FarDistance = 80f;

	public ChaseMobsOp(FloorObjectiveKind objective, Action<string, object>? record = null)
		: base(objective, OpPriority, NavBudgetPerTarget)
	{
		_record = record;
	}

	private void ResetSearchCommit()
	{
		_farTarget = _lostTarget = _previousLoss = 0;
        _previousLossAt = default;
		_lostAt = _commitUntil = default;
		_targetRoom = -1;
	}

	private void TrackTarget(in FloorFacts facts, EnemyChaseTarget target)
	{
		float dx = target.LivePosition.X - facts.PlayerPosition.X;
		float dz = target.LivePosition.Z - facts.PlayerPosition.Z;
		if (facts.InCombat || facts.PassageOpen || facts.PlayerDead || facts.RoomIndex < 0 ||
			!(dx * dx + dz * dz >= FarDistance * FarDistance))
		{
			ResetSearchCommit();
			return;
		}
		if (_targetRoom != facts.RoomIndex)
			ResetSearchCommit();
		_targetRoom = facts.RoomIndex;
		_farTarget = target.GameObjectId;
	}

	private void ObserveLoss(in FloorFacts facts, DateTime now)
	{
		if (_farTarget == 0) return;
		if (facts.RoomIndex != _targetRoom || facts.PlayerDead || facts.InCombat || facts.PassageOpen)
		{
			ResetSearchCommit();
			return;
		}
		// Two different spawns can both flicker at the loading boundary.
        // A-B is not enough: require A-A or A-B-A within the original window.
        bool Repeated(ulong id, DateTime at) => _farTarget == id && now >= at && now - at <= TimeSpan.FromSeconds(8);
        if (Repeated(_lostTarget, _lostAt) || Repeated(_previousLoss, _previousLossAt))
		{
			_commitUntil = now.AddSeconds(15);
			_nextSearch = default;
		}
		_previousLoss = _lostTarget;
        _previousLossAt = _lostAt;
        _lostAt = now;
		_lostTarget = _farTarget;
		_farTarget = 0;
	}

	internal override OpStatus Tick(in FloorFacts facts, INativeBoundary native, DateTime now, in OpAuthority authority)
	{
		Claim = MoveClaim.None;
		_navigationClaimed = false;
		if (facts.PlayerDead || facts.PassageOpen || facts.InCombat ||
			(_commitUntil != default && now >= _commitUntil)) ResetSearchCommit();
		if (facts.PassageOpen && !facts.InCombat)
		{
			return OpStatus.Succeeded;
		}
		if (Failure.HasValue)
		{
			return OpStatus.Failed;
		}
		if (facts.InCombat || facts.PassageOpen) _quotaSearchExhausted = false;
		bool finishRoom = _searchRoom.HasValue && now < _commitUntil;
		bool allowNew = !facts.PassageOpen && !facts.InCombat && !facts.PlayerDead && !finishRoom;
		// Keep checking live aggro even during a committed room search.
		EnemyChaseTarget? enemyChaseTarget = _quotaSearchExhausted && allowNew
			? native.ChaseAfterQuotaSearch(facts.PlayerPosition)
			: native.ChaseTarget(facts.PlayerPosition, allowNew);
		if (enemyChaseTarget.HasValue)
		{
			EnemyChaseTarget valueOrDefault = enemyChaseTarget.GetValueOrDefault();
			if (!allowNew) ResetSearchCommit();
			else TrackTarget(in facts, valueOrDefault);
			_searchRoom = null;
			_searchNav = null;
			_searchArrivedAt = default;
			if (!facts.PlayerDead && authority.MaskedDt == 0f)
			{
				Claim = new MoveClaim(Priority, new AttackTargetVerb(valueOrDefault.GameObjectId, valueOrDefault.LivePosition)
				{
					IsProactivePull = allowNew
				}, -1L);
			}
			return OpStatus.Running;
		}
		if (allowNew && authority.MaskedDt == 0f) ObserveLoss(in facts, now);
		_quotaSearchExhausted = false;
		return SearchForQuota(in facts, native, now, in authority);
	}

	private OpStatus SearchForQuota(in FloorFacts facts, INativeBoundary native, DateTime now, in OpAuthority authority)
	{
		Claim = MoveClaim.Hold(Priority);
		if (facts.PassageOpen || facts.InCombat || facts.PlayerDead || authority.MaskedDt > 0f)
		{
			_searchArrivedAt = default;
			return OpStatus.Running;
		}
		if (!_searchRoom.HasValue)
		{
			if (now < _nextSearch)
			{
				return OpStatus.Running;
			}
			_nextSearch = now.AddMilliseconds(500.0);
			QuotaSearchResult quotaSearchResult = native.NextQuotaSearchRoom(facts.PlayerPosition);
			if (!quotaSearchResult.Available)
			{
				if (_commitUntil != default) ResetSearchCommit();
				return OpStatus.Running;
			}
			if (!quotaSearchResult.Room.HasValue)
			{
				ResetSearchCommit();
				_quotaSearchExhausted = true;
				return OpStatus.Running;
			}
			_searchRoom = quotaSearchResult.Room;
			if (now < _commitUntil)
				_record?.Invoke("quota-search-commit", new { floor = facts.Floor, room = facts.RoomIndex,
					searchRoom = _searchRoom.Value.RoomIndex, target = _lostTarget, until = _commitUntil });
		}
		QuotaSearchRoom room = _searchRoom.Value;
		if (_searchNav == null)
		{
			_searchNav = new NavigateOp(room.Center, 10, 4, 2.5f);
		}
		switch (_searchNav.Tick(in facts, native, now, in authority))
		{
		case OpStatus.Failed:
			FinishQuotaSearch(reached: false);
			break;
		case OpStatus.Succeeded:
			if (_searchArrivedAt == default(DateTime))
			{
				_searchArrivedAt = now;
			}
			if (now - _searchArrivedAt >= TimeSpan.FromSeconds(1L))
			{
				FinishQuotaSearch(reached: true);
			}
			break;
		default:
			_searchArrivedAt = default;
			_navigationClaimed = true;
			Claim = _searchNav.Claim;
			break;
		}
		return OpStatus.Running;
		void FinishQuotaSearch(bool reached)
		{
			native.CompleteQuotaSearchRoom(room.RoomIndex, reached);
			if (_commitUntil != default)
				_record?.Invoke("quota-search-complete", new { searchRoom = room.RoomIndex, reached, target = _lostTarget });
			ResetSearchCommit();
			_searchRoom = null;
			_searchNav = null;
			_searchArrivedAt = default;
		}
	}

	internal override void OnPreempted()
	{
		base.OnPreempted();
		_searchArrivedAt = default;
	}

	internal override void OnSuspended()
	{
		base.OnSuspended();
		ResetSearchCommit();
		_searchArrivedAt = default;
	}

	internal override void OnNavFailed(DateTime now)
	{
		if (_navigationClaimed)
		{
			_searchNav?.OnNavFailed(now);
		}
		else
		{
			Failure = FailureKind.Blocked;
		}
	}
}
