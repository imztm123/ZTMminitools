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

	public ChaseMobsOp(FloorObjectiveKind objective)
		: base(objective, 10, 4)
	{
	}

	internal override OpStatus Tick(in FloorFacts facts, INativeBoundary native, DateTime now, in OpAuthority authority)
	{
		Claim = MoveClaim.None;
		_navigationClaimed = false;
		if (facts.PassageOpen && !facts.InCombat)
		{
			return OpStatus.Succeeded;
		}
		if (Failure.HasValue)
		{
			return OpStatus.Failed;
		}
		if (facts.InCombat || facts.PassageOpen) _quotaSearchExhausted = false;
		EnemyChaseTarget? enemyChaseTarget = _quotaSearchExhausted
			? native.ChaseAfterQuotaSearch(facts.PlayerPosition)
			: native.ChaseTarget(facts.PlayerPosition, !facts.PassageOpen && !facts.InCombat);
		if (enemyChaseTarget.HasValue)
		{
			EnemyChaseTarget valueOrDefault = enemyChaseTarget.GetValueOrDefault();
			_searchRoom = null;
			_searchNav = null;
			_searchArrivedAt = default;
			if (!facts.PlayerDead && authority.MaskedDt == 0f)
			{
				Claim = new MoveClaim(Priority, new AttackTargetVerb(valueOrDefault.GameObjectId, valueOrDefault.LivePosition)
				{
					IsProactivePull = !facts.PassageOpen && !facts.InCombat
				}, -1L);
			}
			return OpStatus.Running;
		}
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
		SiteSearchBoundary search = native.Search;
		if (search == null)
		{
			return OpStatus.Running;
		}
		if (!_searchRoom.HasValue)
		{
			if (now < _nextSearch)
			{
				return OpStatus.Running;
			}
			_nextSearch = now.AddMilliseconds(500.0);
			QuotaSearchResult quotaSearchResult = search.NextQuotaSearchRoom(facts.PlayerPosition);
			if (!quotaSearchResult.Available)
			{
				return OpStatus.Running;
			}
			if (!quotaSearchResult.Room.HasValue)
			{
				_quotaSearchExhausted = true;
				return OpStatus.Running;
			}
			_searchRoom = quotaSearchResult.Room;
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
			search.CompleteQuotaSearchRoom(room.RoomIndex, reached);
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
