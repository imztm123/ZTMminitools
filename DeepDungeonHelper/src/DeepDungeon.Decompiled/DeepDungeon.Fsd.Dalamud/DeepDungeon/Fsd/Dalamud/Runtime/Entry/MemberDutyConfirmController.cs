using System;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

/// <summary>
/// Member-side duty popup confirmation. It intentionally does not require a
/// local save binding: fixed-party members never open the entrance NPC/save UI.
/// Only the native ContentsFinderConfirm button is used.
/// </summary>
internal sealed class MemberDutyConfirmController : IDisposable
{
	private readonly PtEntryText _text;
	private readonly int _floor;
	private DateTime _nextRead = DateTime.MinValue;
	private DateTime _lastClickAtUtc = DateTime.MinValue;
	private string _status = "";

	public string Status => _status;
    internal int AllowedEntrances { get; init; }
    internal int ConfirmedFloor { get; private set; }

	public MemberDutyConfirmController(uint dungeonDutyId, int floor)
	{
		_text = PtEntryText.ForDungeon(dungeonDutyId);
		_floor = floor;
	}

	public bool Update(RunContext context, DateTime now)
	{
		if (context.Duty.IsInDuty || context.Duty.IsTransitioning || DutyState.IsClientTransitioning || now < _nextRead)
		{
			return context.Duty.IsInDuty;
		}
		_nextRead = now.AddMilliseconds(150);
		EntryUiObservation ui = EntryUiReader.Read(_text, _floor,AllowedEntrances);
		if (ui.Kind != EntryUiKind.DutyConfirmation
			|| !ui.QueueMatches
			|| ui.QueueState != ContentsFinderQueueState.Ready
			|| ui.ConfirmDisabled)
		{
			_status = "等待固定队进本确认窗（目标地宫/层段匹配且 Ready）";
			return false;
		}
		if (AllowedEntrances!=0 && (ui.ChosenFloor==0 || (HoardBand.Bit(ui.ChosenFloor)&AllowedEntrances)==0))
            return false;
		if (now - _lastClickAtUtc < TimeSpan.FromMilliseconds(900))
		{
			return false;
		}
		bool clicked = DeepDungeonUi.ClickCommenceButton();
		if (clicked)
		{
			ConfirmedFloor=AllowedEntrances==0?_floor:ui.ChosenFloor;
			_lastClickAtUtc = now;
            context.Entrance.Commenced();
			_status = "已点击 ContentsFinderConfirm 确认按钮，等待进入副本";
		}
		return clicked;
	}

	public void Dispose()
	{
	}
}
