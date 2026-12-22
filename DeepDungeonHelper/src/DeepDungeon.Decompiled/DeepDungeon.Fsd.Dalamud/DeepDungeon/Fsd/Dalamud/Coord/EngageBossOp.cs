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
				Vector3 dest = _snapshot.BossPosition;
				float num = _snapshot.BossRadius;
				(Vector3, float)? tuple = native.SelectEncounterTarget(_snapshot);
				if (tuple.HasValue)
				{
					(dest, num) = tuple.GetValueOrDefault();
				}
				float num2 = dest.X - facts.PlayerPosition.X;
				float num3 = dest.Z - facts.PlayerPosition.Z;
				float num4 = num + native.EncounterAttackRange;
				_state = ((MathF.Sqrt(num2 * num2 + num3 * num3) <= num4) ? "engage" : "approach");
				Claim = new MoveClaim(Priority, new GoToVerb(dest, num4)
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
