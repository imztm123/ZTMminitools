using System;
using DeepDungeon.Fsd.Core;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

public sealed class ChatWatchers : IDisposable
{
	public sealed record StateChangedInfo(string Reason, SightUseState SightState, bool UsedIntuitionThisFloor, uint? GoldChestOvercapSlotIndex, long EvidenceAttemptId, byte EvidenceTargetFloor, uint? SilverChestOvercapRowId, byte? UsedMagiciteTypeId)
	{
		public uint SilverNoticeDungeon { get; init; }

		public bool EvidenceAccepted
		{
			get
			{
				if (EvidenceAttemptId != 0L)
				{
					string reason = Reason;
					return reason == "LogMessage7272" || reason == "LogMessage7273";
				}
				return false;
			}
		}
	}

	private readonly NativeDeepDungeonLogMessageSource _logMessageSource;

	private readonly Action<NativeDeepDungeonLogMessage> _logMessageHandler;

	private long _nextEvidenceAttemptId;

	private (long Id, byte Floor) _expectedIntuition;

	public SightUseState SightState { get; private set; }

	public bool UsedIntuitionThisFloor { get; private set; }

	public long SightLogSequence { get; private set; }

	public long MazerootLogSequence { get; private set; }

	public event Action<StateChangedInfo>? StateChanged;

    internal event Action<NativeDeepDungeonLogMessage> GoldNotification;

	public ChatWatchers(NativeDeepDungeonLogMessageSource logMessageSource)
	{
		_logMessageSource = logMessageSource ?? throw new ArgumentNullException("logMessageSource");
		_logMessageHandler = OnLogMessage;
		_logMessageSource.MessageReceived += _logMessageHandler;
	}

	public void BeginReadyFloor()
	{
		if (SightState == SightUseState.Attempted)
		{
			Service.Log.Warning("[ChatWatchers] Sight attempt ended without confirmation before floor reset.");
		}
		SightState = SightUseState.None;
		UsedIntuitionThisFloor = false;
		_expectedIntuition = default;
		SightLogSequence = 0L;
		MazerootLogSequence = 0L;
		NotifyStateChanged("BeginReadyFloor", 0L, 0);
	}

	public void Dispose()
	{
		if (SightState == SightUseState.Attempted)
		{
			Service.Log.Warning("[ChatWatchers] Sight attempt ended without confirmation before watcher disposal.");
		}
		_logMessageSource.MessageReceived -= _logMessageHandler;
	}

	public void MarkIntuitionUsedThisFloor()
	{
		if (!UsedIntuitionThisFloor)
		{
			UsedIntuitionThisFloor = true;
			NotifyStateChanged("MarkIntuitionUsedThisFloor", 0L, 0);
		}
	}

	public long ExpectIntuitionResult(byte floor)
	{
		long num = ++_nextEvidenceAttemptId;
		_expectedIntuition = (Id: num, Floor: floor);
		NotifyStateChanged("IntuitionEvidenceExpected", num, floor);
		return num;
	}

	public bool CompleteExpectedIntuitionResult(long attemptId)
	{
		if (attemptId == 0L || _expectedIntuition.Id != attemptId)
		{
			return false;
		}
		_expectedIntuition = default;
		return true;
	}

	public void CancelExpectedIntuitionResult(long attemptId)
	{
		if (CompleteExpectedIntuitionResult(attemptId))
		{
			NotifyStateChanged("IntuitionEvidenceExpectationCancelled", 0L, 0);
		}
	}

	public void MarkSightAttemptedThisFloor()
	{
		SightUseState sightUseState = SightUseStateMachine.MarkAttempted(SightState);
		if (sightUseState != SightState)
		{
			SightState = sightUseState;
			NotifyStateChanged("MarkSightAttemptedThisFloor", 0L, 0);
		}
	}

	public void ConfirmSightThisFloor(string reason)
	{
		if (SightState != SightUseState.Confirmed)
		{
			SightState = SightUseStateMachine.MarkConfirmed(SightState);
			NotifyStateChanged(reason, 0L, 0);
		}
	}

	private void OnLogMessage(NativeDeepDungeonLogMessage message)
	{
		// Never reinterpret string-only payloads as numeric row IDs.
		switch (message.Id)
		{
		case 7222u:
            if (GoldNotification!=null)
            {
                GoldNotification.Invoke(message);
                break;
            }
		{
			if (!message.HasString && message.ParameterCount > 0 && TryMapGoldChestOvercapSlot(message.Value1, out var slotIndex))
			{
				NotifyStateChanged("GoldChestOvercapObserved", 0L, 0, slotIndex);
			}
			break;
		}
		case 9208u:
		case 10287u:
			if (!message.HasString && message.ParameterCount > 0)
			{
				uint area = SilverChestOvercapPolicy.NoticeDungeon(message.Id, message.Value1);
				if (area != 0)
					NotifyStateChanged("SilverChestOvercapObserved", silverChestOvercapRowId: message.Value1,
						silverNoticeDungeon: area);
			}
			break;
		case 9209u:
			if (!message.HasString && message.ParameterCount > 1)
			{
				uint value = message.Value2;
				if (value >= 1 && value <= 4)
				{
					long attemptId2 = 0L;
					byte? usedMagiciteTypeId = (byte)message.Value2;
					NotifyStateChanged("MagiciteUseObserved", attemptId2, 0, null, null, usedMagiciteTypeId);
				}
			}
			break;
		case 9217u:
			NotifyStateChanged("FalsePassageObserved", 0L, 0);
			break;
		case 7256u:
			SightLogSequence++;
			SightState = SightUseStateMachine.MarkConfirmed(SightState);
			NotifyStateChanged("LogMessage7256", 0L, 0);
			break;
		case 11251u:
			if (!message.HasString && message.ParameterCount > 1 && message.Value2 == 4)
			{
				MazerootLogSequence++;
				SightState = SightUseStateMachine.MarkConfirmed(SightState);
				NotifyStateChanged("LogMessage11251Mazeroot", 0L, 0);
			}
			break;
		case 7272u:
			NotifyStateChanged("LogMessage7272", _expectedIntuition.Id, _expectedIntuition.Floor);
			break;
		case 7273u:
			NotifyStateChanged("LogMessage7273", _expectedIntuition.Id, _expectedIntuition.Floor);
			break;
		case 7274u:
			NotifyStateChanged("LogMessage7274Observed", 0L, 0);
			break;
		}
	}

	private void NotifyStateChanged(string reason, long attemptId = 0L, byte expectedFloor = 0, uint? goldChestOvercapSlotIndex = null, uint? silverChestOvercapRowId = null, byte? usedMagiciteTypeId = null, uint silverNoticeDungeon = 0)
	{
		StateChanged?.Invoke(new StateChangedInfo(reason, SightState, UsedIntuitionThisFloor, goldChestOvercapSlotIndex, attemptId, expectedFloor, silverChestOvercapRowId, usedMagiciteTypeId) { SilverNoticeDungeon = silverNoticeDungeon });
	}

	private unsafe static bool TryMapGoldChestOvercapSlot(uint rawPomanderId, out uint slotIndex)
	{
		slotIndex = 0u;
		if (rawPomanderId == 0)
		{
			return false;
		}
		EventFramework* ptr = EventFramework.Instance();
		InstanceContentDeepDungeon* ptr2 = ((ptr != null) ? ptr->GetInstanceContentDeepDungeon() : null);
		uint num = (uint)((ptr2 != null) ? ptr2->DeepDungeonId : 0);
		return TryMapGoldChestOvercapSlot(rawPomanderId,num,out slotIndex);
    }

    internal static bool TryMapGoldChestOvercapSlot(uint rawPomanderId,uint num,out uint slotIndex)
    {
        uint num2;
        switch (rawPomanderId)
		{
		case 1u:
		case 23u:
			num2 = 0u;
			break;
		case 2u:
		case 24u:
			num2 = 1u;
			break;
		case 3u:
		case 25u:
			num2 = 2u;
			break;
		case 4u:
		case 26u:
			num2 = 3u;
			break;
		case 5u:
		case 27u:
			num2 = 4u;
			break;
		case 6u:
		case 28u:
			num2 = 5u;
			break;
		case 7u:
		case 29u:
			num2 = 6u;
			break;
		case 8u:
		case 30u:
			num2 = 7u;
			break;
		case 9u:
		case 31u:
			num2 = 8u;
			break;
		case 10u:
		case 32u:
			num2 = 9u;
			break;
		case 11u:
		case 33u:
			num2 = 10u;
			break;
		case 14u:
		case 34u:
			num2 = 13u;
			break;
		case 15u:
		case 35u:
			num2 = 14u;
			break;
		case 12u:
			if (num == 1)
			{
				num2 = 11u;
				break;
			}
			goto default;
		case 13u:
			if (num == 1)
			{
				num2 = 12u;
				break;
			}
			goto default;
		case 16u:
			if (num == 1)
			{
				num2 = 15u;
				break;
			}
			goto default;
		case 17u:
			if (num == 2)
			{
				num2 = 11u;
				break;
			}
			goto default;
		case 18u:
			if (num == 2)
			{
				num2 = 12u;
				break;
			}
			goto default;
		case 19u:
			if (num == 2)
			{
				num2 = 15u;
				break;
			}
			goto default;
		case 20u:
			if (num == 3)
			{
				num2 = 11u;
				break;
			}
			goto default;
		case 21u:
			if (num == 3)
			{
				num2 = 12u;
				break;
			}
			goto default;
		case 22u:
			if (num == 3)
			{
				num2 = 15u;
				break;
			}
			goto default;
		case 36u:
			if (num == 4)
			{
				num2 = 11u;
				break;
			}
			goto default;
		case 37u:
			if (num == 4)
			{
				num2 = 12u;
				break;
			}
			goto default;
		case 38u:
			if (num == 4)
			{
				num2 = 15u;
				break;
			}
			goto default;
		default:
			num2 = uint.MaxValue;
			break;
		}
		slotIndex = num2;
		return slotIndex != uint.MaxValue;
	}
}
