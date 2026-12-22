using System;
using System.Collections.Generic;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Runtime;

public sealed class FloorObjectiveSession : IDisposable
{
	private readonly Dictionary<RoomObjectiveKey, long> _objectiveIds = new Dictionary<RoomObjectiveKey, long>();

	private long _nextObjectiveId;

	private ObjectiveArbiterSnapshot _objectiveInput;

	private long _objectiveEvidenceVersion;

	private long _objectiveOptionsVersion;

	private long _objectiveLedgerVersion;

	private bool _hasObjectiveInput;

	public long Generation { get; }

	public FloorObjectiveLedger ObjectiveLedger { get; }

	public ObjectiveArbiterDecision ObjectiveDecision { get; private set; }

	public bool HasObjectiveDecision { get; private set; }

	public bool IsDisposed { get; private set; }

	public FloorObjectiveSession(long generation)
	{
		Generation = generation;
		ObjectiveLedger = new FloorObjectiveLedger(generation);
	}

	public (bool HoardSearched, bool ChestsSearched, bool IntelVisited) GetRoomProgress(int roomIndex)
	{
		bool flag = false;
		bool flag2 = false;
		bool flag3 = false;
		foreach (KeyValuePair<RoomObjectiveKey, long> objectiveId in _objectiveIds)
		{
			if (objectiveId.Key.RoomIndex == roomIndex && ObjectiveLedger.TryGetObjective(objectiveId.Value, out var objective))
			{
				switch (objectiveId.Key.Category)
				{
				case RoomObjectiveCategory.Hoard:
					flag |= objective.Outcome == ObjectiveOutcomeKind.Succeeded;
					break;
				case RoomObjectiveCategory.Chests:
				{
					bool flag4 = flag2;
					ObjectiveOutcomeKind outcome = objective.Outcome;
					flag2 = flag4 | (outcome == ObjectiveOutcomeKind.Succeeded || outcome == ObjectiveOutcomeKind.Skipped);
					break;
				}
				case RoomObjectiveCategory.Intel:
					flag3 |= objective.Outcome == ObjectiveOutcomeKind.Succeeded;
					break;
				}
			}
		}
		return (HoardSearched: flag, ChestsSearched: flag2, IntelVisited: flag3);
	}

	public ObjectiveRecord GetOrCreateObjective(RoomObjectiveKey key, FloorObjectiveKind kind, bool required)
	{
		if (!_objectiveIds.TryGetValue(key, out var value))
		{
			value = ++_nextObjectiveId;
			_objectiveIds.Add(key, value);
			ObjectiveLedger.AddObjective(value, kind, required);
		}
		if (!ObjectiveLedger.TryGetObjective(value, out var objective))
		{
			throw new InvalidOperationException($"Floor objective {value} is missing from generation {Generation} ledger.");
		}
		return objective;
	}

	public bool SetObjectiveDecision(ObjectiveArbiterDecision decision)
	{
		if (IsDisposed || (HasObjectiveDecision && ObjectiveDecision == decision))
		{
			return false;
		}
		ObjectiveDecision = decision;
		HasObjectiveDecision = true;
		return true;
	}

	public bool RefreshObjectiveDecision(ObjectiveArbiterSnapshot input, long evidenceVersion, long optionsVersion, long ledgerVersion, out ObjectiveArbiterDecision decision)
	{
		decision = ObjectiveDecision;
		if (IsDisposed || (_hasObjectiveInput && _objectiveInput == input && _objectiveEvidenceVersion == evidenceVersion && _objectiveOptionsVersion == optionsVersion && _objectiveLedgerVersion == ledgerVersion))
		{
			return false;
		}
		_objectiveInput = input;
		_objectiveEvidenceVersion = evidenceVersion;
		_objectiveOptionsVersion = optionsVersion;
		_objectiveLedgerVersion = ledgerVersion;
		_hasObjectiveInput = true;
		decision = ObjectiveArbiter.Decide(in input);
		return SetObjectiveDecision(decision);
	}

	public void ClearObjectiveDecision()
	{
		ObjectiveDecision = default;
		HasObjectiveDecision = false;
		_hasObjectiveInput = false;
	}

	public void Dispose()
	{
		if (!IsDisposed)
		{
			IsDisposed = true;
			_objectiveIds.Clear();
			ClearObjectiveDecision();
		}
	}
}
