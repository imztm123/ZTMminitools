#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;

/// <summary>
/// Member-side fixed-party lifecycle: lobby standby (never queues), duty
/// confirmation, reuse of normal FSD combat/exploration, return-to-entrance,
/// safe deletion, then a fresh scenario instance via RunHost's non-cycle loop.
/// </summary>
internal sealed class FixedPartyMemberScenario : IScenario
{
	private readonly FarmingSession _session;
	private readonly DungeonData _dungeon;
	private readonly FixedPartyHandshakeState _handshake = new();
	private RunContext? _context;
	private FixedPartyChatTransceiver? _chat;
	private MemberDutyConfirmController? _confirm;
	private DungeonExitController? _exit;
	private GenericDeleteSaveFlow? _delete;
	private readonly FixedPartySaveWindowOpener _saveOpener = new();
	private bool _entered;
	private bool _complete;
	private bool _cleaned;
	private bool _restDone;
	private int _entryFloor;
	private int _lastObservedFloor;
	private int _preferredSlot = -1;
	private string _lastStatus = "";

	public string Name => "固定队队员待命";
	public bool IsComplete => _complete;
	public bool ShouldLoop => true;
	public bool RequiresDutyCompletionEvent => _entered;
	public bool CountsAsCycle => false;
	public bool RecoversDutyFailure => true;

	public FixedPartyMemberScenario(FarmingSession session)
	{
		_session = session;
		_dungeon = DungeonCatalog.TryGetByDungeonId(session.Plan.DungeonId, out DungeonData dungeon) ? dungeon : DungeonCatalog.PilgrimsTraverse;
	}

	public void Initialize(RunContext context)
	{
		_context = context;
		context.ResetAttemptState();
		context.FarmingPlan = _session.Plan;
		context.RunOptions.Set(new RunOptions
		{
			OpenGold = _session.OpenGold,
			OpenSilver = _session.OpenSilver,
			OpenBronze = _session.OpenBronze,
			BandedEnabled = false,
			LeaveMode = LeaveMode.AfterFinishDungeon,
			RequireValidatedAbandonPrompt = true
		});
		context.EntryReadyForDuty = false;
        context.Entrance.Begin(context,_session);
		_chat = new FixedPartyChatTransceiver(OnChat);
		RefreshParty();
	}

	private void RefreshParty()
	{
		IPlayerCharacter? local = Service.LocalPlayer;
		List<string> names = new List<string>();
		for (int i = 0; i < Service.PartyList.Length; i++)
		{
			if (Service.PartyList[i] is { } member)
			{
				names.Add(member.Name.TextValue);
			}
		}
		string selfName = local?.Name.TextValue ?? string.Empty;
		if (string.IsNullOrWhiteSpace(selfName) && local != null)
		{
			for (int i = 0; i < Service.PartyList.Length; i++)
			{
				if (Service.PartyList[i] is { } member && member.EntityId == local.EntityId)
				{
					selfName = member.Name.TextValue;
					break;
				}
			}
		}
		_handshake.Configure(names, selfName, isLeader: false);
	}

	private void OnChat(string sender, FixedPartyChatKind kind, ulong contentId)
	{
		DateTime now = DateTime.UtcNow;
		RefreshParty();
		_handshake.Observe(sender, kind, contentId, now);
		if (kind == FixedPartyChatKind.Ping && !_entered && _handshake.ShouldSendReady(now))
		{
			SendReady(now);
		}
	}

	private void SendReady(DateTime now)
	{
		if (_context?.Entrance.Ready == true && _chat != null && _handshake.ShouldSendReady(now) && _chat.SendReady(now, Service.PlayerState.ContentId))
		{
			_handshake.MarkSelfReady(now);
			SetStatus("队员已回报 [DDH:READY]，大厅待命");
		}
	}

	public void Update(IFramework framework)
	{
		RunContext? context = _context;
		if (context == null || _complete)
		{
			return;
		}
		if (context.StatusIsError)
		{
			_complete = true;
			return;
		}
		DateTime now = DateTime.UtcNow;
		if (!_entered)
		{
			if (context.Duty.IsInDuty)
			{
				_entryFloor = _session.Plan.StartFloor;
				_lastObservedFloor = context.Duty.Floor;
				_entered = true;
				context.EntryReadyForDuty = true;
				SetStatus("固定队队员进入副本，开始复用现有探索/战斗逻辑");
				return;
			}
            if (!context.Entrance.Update(context,_session.Plan)) return;
			_confirm ??= new MemberDutyConfirmController(_dungeon.DutyDungeonId, _session.Plan.StartFloor);
			_confirm.Update(context, now);
			RefreshParty();
			if (_handshake.ShouldSendReady(now))
			{
				SendReady(now);
			}
			return;
		}
		if (context.Duty.IsInDuty)
		{
			_lastObservedFloor = context.Duty.Floor;
			return;
		}
		if (context.BlockRewardExit)
		{
			context.StatusLine = "固定队队员尚未完成终局奖励验收，停止自动清理。";
			context.StatusIsError = true;
			_complete = true;
			return;
		}
		_exit ??= new DungeonExitController(returnToEntrance: true, _dungeon.NpcDataId);
		if (!_restDone)
		{
			if (!_exit.IsPrepared)
			{
				_exit.Prepare(context);
			}
			if (_exit.Update() != ExitOutcome.Completed)
			{
				return;
			}
			_restDone = true;
		}
		if (!_cleaned)
		{
			if (!TryDeleteRunSave(context, framework)) return;
			_cleaned = true;
		}
		if (!context.Grips.Update(context, _dungeon) || context.StatusIsError) return;
		FinishAttempt(now);
	}

	private bool TryDeleteRunSave(RunContext context, IFramework framework)
	{
		if (!_saveOpener.TryReadSlots(context, _dungeon, out IReadOnlyList<SaveSlotSnapshot> slots, out string openStatus, out bool timedOut))
		{
			if (timedOut)
			{
				context.StatusLine = "固定队队员等待删除存档列表超时，拒绝自动删除，请手动处理。";
				context.StatusIsError = true;
				_complete = true;
				return false;
			}
			SetStatus(openStatus);
			return false;
		}
		FixedPartySaveDecision decision = FixedPartySaveMatcher.Decide(
			slots,
			_entryFloor,
			slot => !string.IsNullOrWhiteSpace(slot.Progress),
			_preferredSlot >= 0 ? _preferredSlot : null);
		if (decision.Match == FixedPartySaveMatch.None)
		{
			_saveOpener.CloseOpenedWindows();
			Service.Log.Info("[FixedParty] member delete skipped: no matching run save");
			return true;
		}
		if (decision.Match == FixedPartySaveMatch.Ambiguous)
		{
			context.StatusLine = "固定队队员检测到多个模糊匹配的练级存档，拒绝自动删除，请手动处理。";
			context.StatusIsError = true;
			_complete = true;
			return false;
		}
		if (_delete == null)
		{
			int target = decision.Slot;
			_delete = new GenericDeleteSaveFlow(_dungeon, target, list =>
				list.Any(slot => slot.Index == target && !slot.Empty) ? null : "绑定槽位在删除前已变空或不存在。", reuseOpenSaveData: true);
			_delete.Prepare(context);
		}
		if (!_delete.Update(framework))
		{
			return false;
		}
		_session.BindCreatedSave(decision.Slot);
		_session.ConfirmOwnedSaveDeleted();
		_preferredSlot = decision.Slot;
		Service.Log.Info($"[FixedParty] member deleted bound run save slot={decision.Slot}");
		return true;
	}

	private void FinishAttempt(DateTime now)
	{
		_complete = true;
		_entered = false;
		_restDone = false;
		_exit?.Dispose();
		_exit = null;
		_delete?.Dispose();
		_saveOpener.ResetInteraction();
		_delete = null;
		_confirm?.Dispose();
		_confirm = null;
        // The new scenario will confirm arrival before announcing the next set.
	}

	public void Dispose()
	{
		_chat?.Dispose();
		_chat = null;
		_confirm?.Dispose();
		_exit?.Dispose();
		_delete?.Dispose();
		_saveOpener.Dispose();
		_context = null;
	}

	private void SetStatus(string status)
	{
		if (_lastStatus != status)
		{
			_lastStatus = status;
			Service.Log.Info("[FixedParty] " + status);
			if (_context != null)
			{
				_context.StatusLine = status;
			}
		}
	}
}
