using System;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

public sealed class ExitPolicyController
{
	private RunContext? _ctx;

	private LeaveDutyFlow? _leaveFlow;

	private DateTime _startTime = DateTime.MinValue;

	private DateTime _hoardGraceStartedAtUtc = DateTime.MinValue;

	private int _startHoardCount;

	private bool _hasStartHoardCount;

	public bool IsLeaveActive => _leaveFlow != null;

	public void Initialize(RunContext context)
	{
		_leaveFlow?.Dispose();
		_ctx = context;
		_leaveFlow = null;
		_startTime = DateTime.Now;
		_hoardGraceStartedAtUtc = DateTime.MinValue;
		_hasStartHoardCount = TryReadHoardCount(out _startHoardCount);
	}

	public void Evaluate()
	{
		// Cover Immediate, timed exits and a leave request queued on the
		// previous floor, not just AfterFinishDungeon.
		if (_ctx?.BlockRewardExit == true && !_ctx.CanExitForSettlement)
		{
			_leaveFlow?.Dispose();
			_leaveFlow = null;
			return;
		}
		if (_ctx == null || _leaveFlow != null || !_ctx.Duty.IsInDuty || _ctx.Duty.IsTransitioning)
		{
			return;
		}
		if (_ctx.FarmingPlan != null && !_ctx.DutyFailureObserved)
		{
			IPlayerCharacter localPlayer = Service.LocalPlayer;
			if (localPlayer != null && localPlayer.IsDead)
			{
				return;
			}
		}
		FarmingPlan? farmingPlan = _ctx.FarmingPlan;
		if ((object)farmingPlan != null && farmingPlan.HoldAfterClear && _ctx.DutyCompletionObserved && !_ctx.DutyFailureObserved)
		{
			return;
		}
		if (_ctx.PendingSummit!=null)
        {
            if (_ctx.CanExitForSettlement) TriggerLeaveFlow();
            return;
        }
        switch (_ctx.RunOptions.Current.LeaveMode)
		{
		case LeaveMode.Immediate:
			TriggerLeaveFlow();
			break;
		case LeaveMode.AfterHoard:
			if (TryReadHoardCount(out var count) && ShouldExitAfterHoard(count, _ctx.Knowledge.Floor, DateTime.UtcNow))
			{
				TriggerLeaveFlow();
			}
			break;
		case LeaveMode.AfterFinishDungeon:
			if (_ctx.DutyCompletionObserved && !_ctx.DutyFailureObserved && !_ctx.TerminalRewardsRequired)
			{
				TriggerLeaveFlow();
			}
			break;
		case LeaveMode.OnBossFloorEntry:
			if (_ctx.Duty.IsBossFloor)
			{
				TriggerLeaveFlow();
			}
			break;
		case LeaveMode.AfterNMinutes:
		{
			int num = Math.Max(1, _ctx.RunOptions.Current.LeaveAfterMinutes);
			if (_startTime != DateTime.MinValue && DateTime.Now - _startTime >= TimeSpan.FromMinutes(num))
			{
				TriggerLeaveFlow();
			}
			break;
		}
		}
	}

	public void Update(IFramework framework)
	{
		if (_ctx!=null && (!_ctx.BlockRewardExit || _ctx.CanExitForSettlement)) _leaveFlow?.Update(framework);
	}

	public void Dispose()
	{
		_leaveFlow?.Dispose();
		_leaveFlow = null;
		_ctx = null;
		_startTime = DateTime.MinValue;
		_hoardGraceStartedAtUtc = DateTime.MinValue;
		_startHoardCount = 0;
		_hasStartHoardCount = false;
	}

	internal bool ShouldExitAfterHoard(int count, FloorKnowledge? floor, DateTime utcNow)
	{
		if (!_hasStartHoardCount)
		{
			_startHoardCount = count;
			_hasStartHoardCount = true;
			return false;
		}
		if (count < _startHoardCount + 1)
		{
			_hoardGraceStartedAtUtc = DateTime.MinValue;
			return false;
		}
		if (floor?.HasPendingHoardChest == true)
		{
			return false;
		}
		if (floor?.HoardChestRetry.HasResolvedOrExhausted == true)
		{
			return true;
		}
		if (_hoardGraceStartedAtUtc == DateTime.MinValue)
		{
			_hoardGraceStartedAtUtc = utcNow;
			return false;
		}
		if (utcNow - _hoardGraceStartedAtUtc < TimeSpan.FromSeconds(3.0))
		{
			return false;
		}
		return true;
	}

	private bool TryReadHoardCount(out int count)
	{
		count = 0;
		try
		{
			if (_ctx == null || !_ctx.Duty.IsInDuty || _ctx.Duty.StateReadFailed)
			{
				return false;
			}
			count = Math.Max(0, _ctx.Duty.HoardCount);
			return true;
		}
		catch (Exception value)
		{
			Service.Log.Error($"[ExitPolicy] Failed to read hoard count: {value}");
			return false;
		}
	}

	private void TriggerLeaveFlow()
	{
		if (_ctx != null && _leaveFlow == null)
		{
			_leaveFlow = new LeaveDutyFlow(_ctx.RunOptions.Current.RequireValidatedAbandonPrompt);
			_leaveFlow.Prepare(_ctx);
		}
	}
}
