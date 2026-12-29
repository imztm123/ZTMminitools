using System;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal sealed class EngageBossOp : FloorOperation
{
	private readonly ulong _encounterId;

	private EncounterPlanningSnapshot? _snapshot;

	private bool _completedDeath;
	private (Vector3 Position, float Radius)? _lastOpening;

	private string _state = "waiting";

	internal ulong EncounterId => _encounterId;

	internal string State => _state;

	internal EngageBossOp(ulong encounterId)
		: base(FloorObjectiveKind.DefeatBoss, 30, int.MaxValue)
	{
		_encounterId = encounterId;
	}

	internal void Observe(EncounterPlanningSnapshot? snapshot)
	{
		if (snapshot == null)
		{
			_snapshot = null;
		}
		else if (snapshot.EncounterId == _encounterId)
		{
			_snapshot = snapshot;
			if (snapshot.BossDead)
			{
				_completedDeath = true;
			}
		}
	}

	internal override OpStatus Tick(in FloorFacts facts, INativeBoundary native, DateTime now, in OpAuthority authority)
	{
		Claim = MoveClaim.None;
		if (!_completedDeath)
		{
			EncounterPlanningSnapshot snapshot = _snapshot;
			if ((object)snapshot == null || !snapshot.BossDead || snapshot.EncounterId != _encounterId)
			{
				if (facts.PlayerDead)
				{
					_state = "dead";
					return OpStatus.Cancelled;
				}
				if (Failure.HasValue)
				{
					_state = "failed";
					return OpStatus.Failed;
				}
				if (_snapshot == null || _snapshot.EncounterId != _encounterId || now - _snapshot.CapturedAt > TimeSpan.FromSeconds(0.5))
				{
					_state = "waiting";
					Claim = MoveClaim.Hold(Priority);
					return OpStatus.Running;
				}
				var selected = native.SelectEncounterTarget(_snapshot);
				var opening = facts.InCombat || facts.PassageOpen ? null : selected?.Opening;
				// NavigationGoal.Replaces deliberately keeps routes for a moving
				// boss. Drop only a changed pull leg or a pull/combat handoff.
				if (_lastOpening.HasValue != opening.HasValue ||
					(_lastOpening is { } old && opening is { } next &&
					(old.Radius != next.Radius || Vector3.DistanceSquared(old.Position, next.Position) > 1f)))
					native.CancelMovement();
				_lastOpening = opening;
				Vector3 dest = opening?.Position ?? selected?.Position ?? _snapshot.BossPosition;
				float radius = opening?.Radius ?? ((selected?.Radius ?? _snapshot.BossRadius) + native.EncounterAttackRange);
				float dx = dest.X - facts.PlayerPosition.X;
				float dz = dest.Z - facts.PlayerPosition.Z;
				_state = dx * dx + dz * dz <= radius * radius ? "engage" : "approach";
				Claim = new MoveClaim(Priority, new GoToVerb(dest, radius)
				{
					EncounterId = _encounterId
				}, -1L);
				return OpStatus.Running;
			}
		}
		_state = "completed";
		return OpStatus.Succeeded;
	}

	internal override void OnNavFailed(DateTime now)
	{
		int attempts = Attempts + 1;
		Attempts = attempts;
		_state = "waiting";
	}

	internal override void OnPreempted()
	{
		Claim = MoveClaim.None;
		_state = "waiting";
	}

	internal override void OnSuspended()
	{
		OnPreempted();
	}

	internal override void OnRetired()
	{
		Claim = MoveClaim.None;
		_state = "retired";
	}

	internal override string Describe()
	{
		if (Failure.HasValue)
		{
			return "engage-failed";
		}
		if (_completedDeath)
		{
			return "engage-completed";
		}
		if (_snapshot == null)
		{
			return "engage-waiting";
		}
		return _state switch
		{
			"approach" => "engage-approach", 
			"engage" => "engage-engage", 
			"completed" => "engage-completed", 
			"failed" => "engage-failed", 
			_ => "engage-waiting", 
		};
	}
}
