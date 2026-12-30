// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-22.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;

public sealed class GenericDungeonScenario : IScenario, IDisposable
{
	private readonly DungeonData _dungeon;

	private readonly int _desiredStartFloor;

	private int _slotIndex = -1;

	private RunContext? _ctx;

	private DungeonEntryController? _entry;

	private bool _complete;

	private bool _wasEverInDuty;

	private GenericDeleteSaveFlow? _deleter;

	private int _createdSlotIndex = -1;

	private DungeonExitController? _ptRestExitFlow;

	private bool _ptRestExitComplete;

	public string Name { get; }

	public bool IsComplete => _complete;

	public bool ShouldLoop => true;

	public bool RequiresDutyCompletionEvent => true;

	public GenericDungeonScenario(DungeonData dungeon, string name, int desiredStartFloor = 1)
	{
		_dungeon = dungeon;
		Name = name;
		_desiredStartFloor = desiredStartFloor;
	}

	public void Initialize(RunContext context)
	{
		_ctx = context;
		_ctx.ResetAttemptState();
		_complete = false;
		_wasEverInDuty = false;
		_deleter = null;
		_createdSlotIndex = -1;
		_ptRestExitFlow = null;
		_ptRestExitComplete = false;
		if (_dungeon.NpcDataId != 0)
		{
			_slotIndex = 0;
			_entry = new DungeonEntryController(_dungeon, _desiredStartFloor, _slotIndex);
			_entry.Prepare(context);
		}
		else
		{
			_entry = null;
		}
	}

	public void Update(IFramework framework)
	{
		if (_ctx == null)
		{
			return;
		}
		if (_entry != null && !_ctx.EntryReadyForDuty)
		{
			_entry.Update();
			if (_ctx.StatusIsError)
			{
				_complete = true;
				return;
			}
			if (!_ctx.EntryReadyForDuty)
			{
				return;
			}
		}
		bool isInDuty = _ctx.Duty.IsInDuty && _ctx.Duty.Floor > 0 && !_ctx.Duty.IsTransitioning && (_dungeon.DutyDungeonId == 0 || _ctx.Duty.DungeonId == _dungeon.DutyDungeonId);
		ScenarioPostDutyDecision scenarioPostDutyDecision = ScenarioPostDutyPlanner.Decide(new ScenarioPostDutySnapshot
		{
			WasEverInDuty = _wasEverInDuty,
			IsInDuty = isInDuty,
			IsTransitioning = _ctx.Duty.IsTransitioning,
			StatusIsError = _ctx.StatusIsError,
			DutyCompletionObserved = _ctx.DutyCompletionObserved,
			DutyFailureObserved = _ctx.DutyFailureObserved
		});
		switch (scenarioPostDutyDecision.Action)
		{
		case ScenarioPostDutyAction.CompleteBeforeEntryError:
			_complete = true;
			return;
		case ScenarioPostDutyAction.ContinueEntry:
			if (_entry != null)
			{
				_entry.Update();
			}
			else
			{
				MarkAutoEntryUnsupported();
			}
			return;
		case ScenarioPostDutyAction.WaitForTransition:
			return;
		case ScenarioPostDutyAction.RunCleanup:
			UpdatePostDutyCleanup(framework, _ctx, scenarioPostDutyDecision.Outcome);
			return;
		}
		_wasEverInDuty = true;
		if (!_ctx.StatusIsError && _createdSlotIndex < 0)
		{
			_createdSlotIndex = _entry?.SourceSlot ?? (-1);
		}
	}

	public void Dispose()
	{
		try
		{
			_entry?.Dispose();
		}
		catch
		{
		}
		try
		{
			_ptRestExitFlow?.Dispose();
		}
		catch
		{
		}
		_deleter?.Dispose();
		_deleter = null;
	}

	private void MarkAutoEntryUnsupported()
	{
		if (_ctx != null)
		{
			_ctx.StatusLine = Name + ": auto-entry metadata is missing for " + _dungeon.Name + ". Start inside the duty or add DungeonCatalog entry metadata.";
			_ctx.StatusIsError = true;
		}
		_complete = true;
	}

	private void UpdatePostDutyCleanup(IFramework framework, RunContext ctx, ScenarioRunOutcome outcome)
	{
		if (_dungeon.DungeonId == DungeonCatalog.PilgrimsTraverse.DungeonId && !_ptRestExitComplete)
		{
			if (_ptRestExitFlow == null)
			{
				_ptRestExitFlow = new DungeonExitController(returnToEntrance: true);
			}
			if (!_ptRestExitFlow.IsPrepared)
			{
				_ptRestExitFlow.Prepare(ctx);
			}
			if (_ptRestExitFlow.Update() != ExitOutcome.Completed)
			{
				return;
			}
			_ptRestExitComplete = true;
		}
		if (!CanDeleteCreatedSave(ctx))
		{
			FinalizePostDutyRun(ctx, outcome);
			return;
		}
		if (_deleter == null)
		{
			_deleter = new GenericDeleteSaveFlow(_dungeon, _createdSlotIndex) { Proof=_entry?.Proof };
			_deleter.Prepare(ctx);
		}
		if (_deleter.Update(framework))
		{
			_deleter = null;
			FinalizePostDutyRun(ctx, outcome);
		}
	}

	private bool CanDeleteCreatedSave(RunContext ctx)
	{
		if (_entry == null || _dungeon.NpcDataId == 0)
		{
			return false;
		}
		if (_createdSlotIndex < 0)
		{
			_createdSlotIndex = ctx.SaveSlots.LastUsedSlotIndex;
		}
		if (_createdSlotIndex >= 0)
		{
			return true;
		}
		ctx.StatusLine = Name + ": cannot identify created save slot for cleanup.";
		ctx.StatusIsError = true;
		_complete = true;
		return false;
	}

	private void FinalizePostDutyRun(RunContext ctx, ScenarioRunOutcome outcome)
	{
		if (ctx.StatusIsError)
		{
			_complete = true;
			return;
		}
		if (outcome == ScenarioRunOutcome.Completed)
		{
			_complete = true;
			return;
		}
		ctx.StatusLine = ((outcome == ScenarioRunOutcome.Failed) ? (Name + ": Deep Dungeon run failed; save cleanup completed and loop will not be counted.") : (Name + ": duty ended before completion; save cleanup completed and loop will not be counted."));
		ctx.StatusIsError = true;
		_complete = true;
	}
}
