using System.Collections.Generic;

namespace DeepDungeon.Fsd.Core;

public sealed class FloorObjectiveLedger
{
	private readonly Dictionary<long, ObjectiveRecord> _objectives = new Dictionary<long, ObjectiveRecord>();

	public long FloorGeneration { get; }

	public long Version { get; private set; }

	public FloorObjectiveLedger(long floorGeneration)
	{
		FloorGeneration = floorGeneration;
	}

	public void AddObjective(long objectiveId, FloorObjectiveKind kind, bool required)
	{
		ObjectiveIdentity identity = new ObjectiveIdentity(FloorGeneration, objectiveId);
		_objectives.Add(objectiveId, new ObjectiveRecord(identity, kind, required, ObjectiveOutcomeKind.Pending, 0));
		Version++;
	}

	public bool TryGetObjective(long objectiveId, out ObjectiveRecord objective)
	{
		return _objectives.TryGetValue(objectiveId, out objective);
	}

	public ObjectiveOutcomeApplyStatus ValidateOutcome(ObjectiveIdentity identity, ObjectiveOutcomeKind outcome, out ObjectiveRecord objective)
	{
		objective = default;
		if (identity.FloorGeneration != FloorGeneration)
		{
			return ObjectiveOutcomeApplyStatus.StaleFloorGeneration;
		}
		if (!_objectives.TryGetValue(identity.ObjectiveId, out objective))
		{
			return ObjectiveOutcomeApplyStatus.UnknownObjective;
		}
		if (identity.Attempt != objective.Identity.Attempt)
		{
			return ObjectiveOutcomeApplyStatus.StaleAttempt;
		}
		if (IsTerminal(objective.Outcome))
		{
			return ObjectiveOutcomeApplyStatus.DuplicateTerminalOutcome;
		}
		if (objective.Outcome != ObjectiveOutcomeKind.Pending)
		{
			return ObjectiveOutcomeApplyStatus.ObjectiveNotPending;
		}
		switch (outcome)
		{
		case ObjectiveOutcomeKind.NotRequested:
		case ObjectiveOutcomeKind.Pending:
			return ObjectiveOutcomeApplyStatus.InvalidOutcome;
		case ObjectiveOutcomeKind.Skipped:
			if (objective.Required)
			{
				return ObjectiveOutcomeApplyStatus.InvalidOutcome;
			}
			break;
		}
		return ObjectiveOutcomeApplyStatus.Accepted;
	}

	public ObjectiveOutcomeApplyResult ApplyOutcome(ObjectiveIdentity identity, ObjectiveOutcomeKind outcome)
	{
		ObjectiveOutcomeApplyStatus objectiveOutcomeApplyStatus = ValidateOutcome(identity, outcome, out var objective);
		if (objectiveOutcomeApplyStatus != ObjectiveOutcomeApplyStatus.Accepted)
		{
			return new ObjectiveOutcomeApplyResult(objectiveOutcomeApplyStatus, objective, RetryableFailure: false, objective.FailureCount);
		}
		bool flag = RoomObjectiveOutcomePlanner.IsRetryableFailure(outcome);
		objective = objective with
		{
			Outcome = outcome,
			FailureCount = objective.FailureCount + ((objective.Required & flag) ? 1 : 0)
		};
		_objectives[identity.ObjectiveId] = objective;
		Version++;
		return new ObjectiveOutcomeApplyResult(ObjectiveOutcomeApplyStatus.Accepted, objective, flag, objective.FailureCount);
	}

	public ObjectiveRestartResult Restart(ObjectiveIdentity identity, bool resetFailureCount = false)
	{
		if (identity.FloorGeneration != FloorGeneration)
		{
			return new ObjectiveRestartResult(ObjectiveRestartStatus.StaleFloorGeneration, default, 0);
		}
		if (!_objectives.TryGetValue(identity.ObjectiveId, out var value))
		{
			return new ObjectiveRestartResult(ObjectiveRestartStatus.UnknownObjective, default, 0);
		}
		if (identity.Attempt != value.Identity.Attempt)
		{
			return new ObjectiveRestartResult(ObjectiveRestartStatus.StaleAttempt, value, value.FailureCount);
		}
		ObjectiveOutcomeKind outcome = value.Outcome;
		if (((uint)(outcome - 3) > 3u && outcome != ObjectiveOutcomeKind.Preempted) || 1 == 0)
		{
			return new ObjectiveRestartResult(ObjectiveRestartStatus.NotRestartable, value, value.FailureCount);
		}
		value = value with
		{
			Identity = value.Identity with
			{
				Attempt = value.Identity.Attempt + 1
			},
			Outcome = ObjectiveOutcomeKind.Pending,
			FailureCount = ((!resetFailureCount) ? value.FailureCount : 0)
		};
		_objectives[identity.ObjectiveId] = value;
		Version++;
		return new ObjectiveRestartResult(ObjectiveRestartStatus.Restarted, value, value.FailureCount);
	}

	public bool ResetFailureCount(ObjectiveIdentity identity)
	{
		if (identity.FloorGeneration != FloorGeneration || !_objectives.TryGetValue(identity.ObjectiveId, out var value) || identity.Attempt != value.Identity.Attempt)
		{
			return false;
		}
		_objectives[identity.ObjectiveId] = value with
		{
			FailureCount = 0
		};
		Version++;
		return true;
	}

	private static bool IsTerminal(ObjectiveOutcomeKind outcome)
	{
		if ((uint)(outcome - 2) <= 5u)
		{
			return true;
		}
		return false;
	}
}
