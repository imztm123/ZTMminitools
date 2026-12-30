using System;
using System.Numerics;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace DeepDungeon.Fsd.Dalamud.Encounter;

internal sealed class MechanicActionGate : IDisposable
{
	private readonly EncounterMechanicHost _host;

	private Hook<ActionManager.Delegates.UseAction>? _use;

	private Hook<ActionManager.Delegates.UseActionLocation>? _location;

	internal bool ActionsBlocked { get; set; }
    internal bool GazeActive { get; set; }

    // Sprint is self-only and cannot retarget a gaze source. The separate
    // item transaction pause and actual no-actions mechanics take precedence.
    internal static bool Blocked(bool restricted, bool gaze, ActionType type, uint id = 0, bool itemPause = false) =>
        restricted || type == ActionType.Action && (itemPause || gaze && id != 3);

	internal bool CapturesActionCalls
	{
		get
		{
			Hook<ActionManager.Delegates.UseAction>? use = _use;
			if (use != null && use.IsEnabled)
			{
				return _location?.IsEnabled ?? false;
			}
			return false;
		}
	}

	internal unsafe MechanicActionGate(EncounterMechanicHost host)
	{
		_host = host;
		try
		{
			_use = Service.GameInteropProvider.HookFromAddress<ActionManager.Delegates.UseAction>((nint)ActionManager.MemberFunctionPointers.UseAction, Use);
			_location = Service.GameInteropProvider.HookFromAddress<ActionManager.Delegates.UseActionLocation>((nint)ActionManager.MemberFunctionPointers.UseActionLocation, UseLocation);
			_use.Enable();
			_location.Enable();
		}
		catch
		{
			Dispose();
			throw;
		}
	}

	private unsafe bool Use(ActionManager* self, ActionType type, uint id, ulong target, uint extra, ActionManager.UseActionMode mode, uint route, bool* area)
	{
		CombatActionEvidence? combatActionEvidence = _host.CombatActionEvidence;
		bool actionsBlocked = Blocked(ActionsBlocked, GazeActive, type, id, _host.WaitingForSerenity);
		ushort? before = null;
		ulong? hardTarget = null;
		if (combatActionEvidence != null)
		{
			try
			{
				before = ((self == null) ? ((ushort?)null) : new ushort?(self->LastUsedActionSequence));
			}
			catch
			{
			}
			try
			{
				hardTarget = CurrentHardTarget();
			}
			catch
			{
			}
		}
		if (actionsBlocked)
		{
			if (combatActionEvidence != null)
			{
				try
				{
					Observe(combatActionEvidence, self, before, groundTargeted: false, type, id, target, hardTarget, mode, blocked: true, result: false);
				}
				catch
				{
				}
			}
			return false;
		}
		long sprintCallId = _host.PrepareSprintUse(type, id, target);
		if (_host.IsSprintUseDirect(sprintCallId))
		{
			_host.NotifySprintUseCompleted(sprintCallId, type, id, result: true, exceptional: false, null);
			if (combatActionEvidence != null)
			{
				try
				{
					Observe(combatActionEvidence, self, before, groundTargeted: false, type, id, target, hardTarget, mode, blocked: false, result: true);
				}
				catch
				{
				}
			}
			return false;
		}
		bool notified = false;
		string? failure = null;
		try
		{
			bool result = _use.Original(self, type, id, target, extra, mode, route, area);
			_host.NotifySprintUseCompleted(sprintCallId, type, id, result, exceptional: false, null);
			notified = true;
			if (combatActionEvidence != null)
			{
				try
				{
					Observe(combatActionEvidence, self, before, groundTargeted: false, type, id, target, hardTarget, mode, actionsBlocked, result);
				}
				catch
				{
				}
			}
			return result;
		}
		catch (Exception ex)
		{
			failure = ex.GetType().Name + ": " + ex.Message;
			if (!notified)
			{
				_host.NotifySprintUseCompleted(sprintCallId, type, id, result: false, exceptional: true, failure);
				notified = true;
			}
			throw;
		}
		finally
		{
			if (!notified && sprintCallId != 0L)
			{
				_host.NotifySprintUseCompleted(sprintCallId, type, id, result: false, exceptional: true, failure ?? "sprint-hook-interrupted");
			}
		}
	}

	private unsafe bool UseLocation(ActionManager* self, ActionType type, uint id, ulong target, Vector3* location, uint extra, byte a7)
	{
		CombatActionEvidence combatActionEvidence = _host.CombatActionEvidence;
		bool actionsBlocked = Blocked(ActionsBlocked, GazeActive, type, id, _host.WaitingForSerenity);
		if (combatActionEvidence == null)
		{
			if (!actionsBlocked)
			{
				return _location.Original(self, type, id, target, location, extra, a7);
			}
			return false;
		}
		ushort? before = ((self == null) ? ((ushort?)null) : new ushort?(self->LastUsedActionSequence));
		ulong? hardTarget = CurrentHardTarget();
		bool result = !actionsBlocked && _location.Original(self, type, id, target, location, extra, a7);
		Observe(combatActionEvidence, self, before, groundTargeted: true, type, id, target, hardTarget, null, actionsBlocked, result);
		return result;
	}

	private static ulong? CurrentHardTarget()
	{
		if (!Service.Framework.IsInFrameworkUpdateThread)
		{
			return null;
		}
		return Service.TargetManager.Target?.GameObjectId;
	}

	private unsafe static void Observe(CombatActionEvidence evidence, ActionManager* self, ushort? before, bool groundTargeted, ActionType type, uint id, ulong target, ulong? hardTarget, ActionManager.UseActionMode? mode, bool blocked, bool result)
	{
		ushort? newSequence = ((self != null && before.HasValue && self->LastUsedActionSequence != before.Value) ? new ushort?(self->LastUsedActionSequence) : ((ushort?)null));
		bool flag = self != null && self->ActionQueued;
		evidence.Observe(new CombatActionEvidence.ActionCall(DateTime.UtcNow, groundTargeted, type, id, target, hardTarget, mode, blocked, result, newSequence, flag ? new uint?(self->QueuedActionId) : ((uint?)null), flag ? new ulong?(self->QueuedTargetId.Id) : ((ulong?)null)));
	}

	public void Dispose()
	{
		ActionsBlocked = false;
        GazeActive = false;
		_location?.Dispose();
		_location = null;
		_use?.Dispose();
		_use = null;
	}
}
