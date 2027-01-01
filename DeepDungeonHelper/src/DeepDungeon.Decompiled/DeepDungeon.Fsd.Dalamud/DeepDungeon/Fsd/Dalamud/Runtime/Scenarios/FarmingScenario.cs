#nullable enable
#nullable disable warnings
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;

internal sealed partial class FarmingScenario(FarmingSession session) : IScenario, IDisposable
{
	private readonly DungeonData _dungeon = (DungeonCatalog.TryGetByDungeonId(session.Plan.DungeonId, out DungeonData dungeon) ? dungeon : DungeonCatalog.PilgrimsTraverse);

	private RunContext? _context;

	private DungeonEntryController? _entry;

	private DungeonEntryController? _verification;

	private DungeonExitController? _exit;

	private GenericDeleteSaveFlow? _delete;
    private bool _reportedDecision;

	private bool _creatingSave;

	private bool _entered;
    private bool _entranceReady;

	private bool _settled;
	private bool _restDone;

	private bool _complete;

	private bool _recoverFailure;

	private bool _aborted;

	private int _entryFloor;

	private DutyTimeoutObservation? _timeout;

	private TeamLobby? _team;
	private MemberDutyConfirmController? _memberConfirm;
	private readonly HashSet<int> _emptyBefore = new();
	private bool _memberPrepared;
	private SaveSlotSnapshot? _memberBound;

	private FixedPartyHandshakeState? _leaderHandshake;

	private FixedPartyChatTransceiver? _leaderChat;

	private DateTime _leaderRetryAtUtc = DateTime.MinValue;

	private int _leaderRetryDelaySeconds = 3;

	private DateTime _lastLeaderGateLogAtUtc = DateTime.MinValue;

	private readonly FixedPartySaveWindowOpener _manualSaveOpener = new();

	internal bool CanRequestPause
	{
		get
		{
			if (_entered && !_complete && (!Directed || !_settled))
			{
				FarmingPlan plan = session.Plan;
				if ((object)plan != null && plan.Mode is (FarmingMode.DeepProgression or FarmingMode.Hoard) && !plan.EmergencyTakeover && EurekaOrthosPolicy.AllowsProgressionPause(plan.DungeonId) && !plan.HoldAfterClear && !plan.StopAfterFloor.HasValue)
				{
					RunContext context = _context;
					if (context != null)
					{
						DutyState duty = context.Duty;
						if (duty != null && duty.IsInDuty && !context.DutyFailureObserved)
						{
							return !context.AttemptAborted;
						}
					}
					return false;
				}
			}
			return false;
		}
	}

	public string Name => Directed ? DirectedName() : session.Plan.IsSavedClimb
		? L10n.Text($"{DungeonShortLabel(session.Plan.DungeonId)} 从存档接手登顶（{session.NextFloor}–{session.Plan.MaxFloor} 层）",
			$"Climb from save (F{session.NextFloor}–{session.Plan.MaxFloor})")
		: session.Plan.EmergencyTakeover
		? $"{DungeonShortLabel(session.Plan.DungeonId)} 紧急接手 ({session.Plan.StartFloor}–{session.Plan.StopAfterFloor ?? (session.Plan.StartFloor + 9)} 层)"
		: $"{DungeonShortLabel(session.Plan.DungeonId)} {session.Plan.DisplayName} ({((session.Plan.SaveUse == SaveUse.Prepared) ? session.Source.Description : $"{session.NextFloor} 层")})";

	public bool IsComplete => _complete;

	public bool ShouldLoop => !_aborted && !session.Plan.EmergencyTakeover && (!session.Plan.IsSavedClimb || !CountsAsCycle || session.Plan.AnotherClimb && _climbSettled);

	public bool CountsAsCycle { get; private set; }

	public bool RecoversDutyFailure => _recoverFailure;

	public bool RequiresDutyCompletionEvent
	{
		get
		{
			if (!session.Plan.ReusesSave && !_recoverFailure)
			{
				return !_aborted;
			}
			return false;
		}
	}

	internal FarmingSession Session => session;

	internal bool IsVerifyingEntry => _verification != null;

	internal bool IsEntering => _entry != null;

	internal bool IsCreatingSave => _creatingSave;

	internal bool IsLeavingDuty => _exit != null;

	internal bool IsDeletingSave => _delete != null;

	public void Initialize(RunContext context)
	{
		_context = context;
		context.ResetAttemptState();
		context.FarmingPlan = session.Plan;
		FarmingPlan plan = session.Plan;
		context.RunOptions.Set(new RunOptions
		{
			OpenGold = session.OpenGold && !(plan.TeamMember && plan.Mode == FarmingMode.DeepProgression),
			OpenSilver = session.OpenSilver && !(plan.TeamMember && plan.Mode == FarmingMode.DeepProgression),
			OpenBronze = session.OpenBronze,
			BandedEnabled = (plan.Mode != FarmingMode.SpeedLeveling && session.BandedEnabled),
			HarvestChestsRequired = plan.Mode == FarmingMode.Aetherpool || (plan.TeamMember && plan.Mode == FarmingMode.Hoard),
			DiscoveryOnly = (plan.Mode == FarmingMode.HoardDiscovery),
			LeaveMode = LeaveMode.AfterFinishDungeon,
			RequireValidatedAbandonPrompt = true
		});
		context.EntryReadyForDuty = false;
		context.Entrance.Begin(context,session);
		if (plan.TeamMember) _manualSaveOpener.ResumeMember(session);
        if (!plan.IsTeam && plan.FixedParty.Enabled && plan.FixedParty.Role == FixedPartyRole.Leader)
		{
			_leaderHandshake = new FixedPartyHandshakeState();
			_leaderChat = new FixedPartyChatTransceiver(OnLeaderChat);
			RefreshLeaderParty();
		}
	}

	private void RefreshLeaderParty()
	{
		if (_leaderHandshake == null)
		{
			return;
		}
		List<string> names = new List<string>();
		IPlayerCharacter? local = Service.LocalPlayer;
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
		List<(ulong ContentId, string Name)> members = new List<(ulong, string)>();
		for (int i = 0; i < Service.PartyList.Length; i++)
		{
			if (Service.PartyList[i] is { } member)
			{
				members.Add(((ulong)member.ContentId, member.Name.TextValue));
			}
		}
		_leaderHandshake.ConfigureContentMembers(members, Service.PlayerState.ContentId, isLeader: true);
	}

	private void OnLeaderChat(string sender, FixedPartyChatKind kind, ulong contentId)
	{
        // Ignore old READY messages received before assembly or during a regroup.
        if (_entered || _context?.Entrance.Ready != true) return;
		RefreshLeaderParty();
		_leaderHandshake?.Observe(sender, kind, contentId, DateTime.UtcNow);
	}

	private bool LeaderLobbyReady(DateTime now, RunContext context)
	{
		if (_leaderHandshake == null)
		{
			return true;
		}
		if (context.Duty.IsInDuty)
		{
			_leaderHandshake.BeginRound();
			return true;
		}
		RefreshLeaderParty();
		if (_leaderHandshake.AllMembersReady())
		{
			return true;
		}
		IReadOnlyList<string> missing = _leaderHandshake.MissingReadyMembers();
		if (FixedPartyLeaderPolicy.ShouldSendLobbyPing(true, _entered, context.Duty.IsInDuty, _leaderHandshake.AllMembersReady(), _leaderHandshake.ShouldPing(now)) && _leaderChat != null)
		{
			bool sent = _leaderChat.SendPing(now);
			if (sent) _leaderHandshake.MarkPing(now);
			Service.Log.Info($"[FixedParty] leader lobby gate wait partyCount={_leaderHandshake.MemberCount} readyCount={_leaderHandshake.ReadyCount} missingCount={missing.Count} pingSent={sent} inDuty={context.Duty.IsInDuty} transitioning={context.Duty.IsTransitioning}");
		}
		else if (now - _lastLeaderGateLogAtUtc >= TimeSpan.FromSeconds(9.0))
		{
			_lastLeaderGateLogAtUtc = now;
			Service.Log.Info($"[FixedParty] leader lobby gate wait partyCount={_leaderHandshake.MemberCount} readyCount={_leaderHandshake.ReadyCount} missingCount={missing.Count} inDuty={context.Duty.IsInDuty} transitioning={context.Duty.IsTransitioning}");
		}
		return false;
	}

	public void Update(IFramework framework)
	{
		RunContext context = _context;
		if (context == null || _complete)
		{
			return;
		}
		if (Directed && !_entered && session.Owner!=default && !context.Duty.IsTransitioning &&
            !context.Duty.StateReadFailed && !DutyState.IsClientTransitioning && Service.LocalPlayer!=null &&
            CreatedSaveProof.Current()!=session.Owner)
        {
            StopTarget(context,L10n.Text("入场前角色或职业已变更。","Character or job changed before entry."));
            return;
        }
        // The temporary speed plan belongs solely to the floor runtime.
        // The save reader requires the exact original session plan on both sides of a duty.
        if (Directed && (!_entered || _restDone))
            context.FarmingPlan=session.Plan;
        if (Directed && _entered && context.Duty.IsInDuty && !context.Duty.IsTransitioning &&
            context.Duty.DungeonId==session.Plan.DungeonId && context.Duty.Floor>=_entryFloor &&
            context.Duty.Floor<_entryFloor+10) _sacks.Observe(context.Duty.HoardCount);
        if (context.Activity is { Expelled:true } removal)
        {
            context.StatusLine=removal.StopMessage;
            context.StatusIsError=_complete=true;
            return;
        }
		// Once save cleanup has committed, only poll the exchange. Never
		// run deletion, pause verification or cycle accounting a second time.
		if (_settled)
		{
			_complete = context.Grips.Update(context, _dungeon);
			return;
		}
		bool fixedLeader = session.Plan.Mode == FarmingMode.SpeedLeveling && session.Plan.FixedParty.Enabled && session.Plan.FixedParty.Role == FixedPartyRole.Leader;
		if (fixedLeader && !_entered && context.StatusIsError && _entry?.SaveBlocked!=true)
		{
			// A fixed-party queue can be rejected while members are still
			// deleting/loading. Treat it as a retryable lobby state, not a fatal stop.
			context.StatusIsError = false;
			_entry?.Dispose();
			_entry = null;
			_leaderRetryAtUtc = DateTime.UtcNow.AddSeconds(_leaderRetryDelaySeconds);
			_leaderRetryDelaySeconds = Math.Min(8, _leaderRetryDelaySeconds + 2);
			context.StatusLine = "固定队暂未就绪；退避后重试。";
		}
		else if (context.StatusIsError)
		{
			_complete = true;
		}
		else if (context.TerminalReviewRequested)
		{
			_aborted = true;
			_complete = true;
		}
		else
		{
            if ((!_entered || _restDone) && !CheckSeries(context)) return;
			if (BorrowedParty && !_entered)
            {
                if (!CheckPartyOwner(context)) return;
                if (session.AttachFloor!=0 && !AgreeInside(context)) return;
                if (session.NeedsPartyScan && _manualSaveOpener.InspectingClimb)
                {
                    InspectClimb(context);
                    return;
                }
            }
            if (session.Plan.EmergencyTakeover && !_entered)
			{
				if (!context.Duty.StateReadFailed && !context.Duty.IsTransitioning && context.Duty.IsInDuty && context.Duty.DungeonId == _dungeon.DutyDungeonId && context.Duty.Floor > 0)
				{
					int segmentStart = EmergencyTakeoverPolicy.GetSegmentStartFloor(context.Duty.Floor);
					int segmentEnd = EmergencyTakeoverPolicy.GetSegmentEndFloor(context.Duty.Floor);
					context.StatusLine = $"紧急接手已启动：第 {context.Duty.Floor} 层（本组 {segmentStart}–{segmentEnd} 层），打完自动退本并停止。";
					Service.Log.Info($"[EmergencyTakeover] attached in-duty dungeon={context.Duty.DungeonId} floor={context.Duty.Floor} segment={segmentStart}-{segmentEnd}");
					BeginDuty(context, segmentStart);
				}
				else
				{
					context.StatusLine = "紧急接手需要已进入目标深层迷宫副本内。";
					context.StatusIsError = true;
					_aborted = true;
					_complete = true;
					return;
				}
			}
			bool finishingAutomaticEntry=SaveEventCompat.Strict && fixedLeader && context.Duty.IsInDuty && _entry?.HasSelectionReceipt==true;
            if (!finishingAutomaticEntry && FixedPartyLeaderPolicy.ShouldAttachManualDuty(fixedLeader, _entered, context.Duty.IsInDuty, context.Duty.StateReadFailed, context.Duty.DungeonId, _dungeon.DutyDungeonId))
			{
				// Manual queue / starting already inside the target duty must never
				// wait for lobby READY or emit PING. Attach immediately and reset the
				// stale handshake so the next lobby cycle starts clean.
				_leaderHandshake?.BeginRound();
				context.StatusLine = "检测到队长已在目标副本内，绕过大厅握手直接接管。";
				Service.Log.Info($"[FixedParty] leader already in duty; bypass lobby gate dungeon={context.Duty.DungeonId} floor={context.Duty.Floor}");
				BeginDuty(context, session.NextFloor);
			}
            // An owned window can itself block Entrance.Update. Finish this operation
            // before polling travel again, without reopening the list or emitting READY.
            if (!_entered && session.Plan.TeamMember)
            {
                if (!_entranceReady && _team == null && !_manualSaveOpener.FinishHandoff(context, _dungeon, session)) return;
                if (_manualSaveOpener.PreparingMember)
                {
                    if (PrepareMember(context)) context.Entrance.RevalidateMember();
                    return;
                }
            }
            if (!_entered && !context.Duty.IsInDuty && !context.Entrance.Update(context,session.Plan))
            {
                if (context.StatusIsError)
                {
                    _aborted = _complete = true;
                    return;
                }
                if (context.Entrance.KeepHandshake) return;
                if (session.Plan.IsTeam) _entry?.PauseForRegroup();
                // Never reuse a READY received before a party member left the entrance.
                if (_team!=null) { _team.Dispose(); _team=null; _memberPrepared=false; }
                if (session.NeedsPartyScan) ResetClimbCheck();
                if (_entranceReady) _leaderHandshake?.BeginRound();
                _entranceReady=false;
                return;
            }
            if (!_entered && !context.Duty.IsInDuty) _entranceReady=true;
            if (BorrowedParty && !_entered && session.NeedsPartyScan && !AgreeOutside(context)) return;
            if (session.Plan.IsTeam && !_entered)
                _team ??= new TeamLobby(session.Plan,session.NextFloor,context,TeamLobbyStatus.Source(session),
                    Directed ? new TargetHoardParty(session,false) : null);
			if (fixedLeader && !_entered && !finishingAutomaticEntry)
			{
				if (DateTime.UtcNow < _leaderRetryAtUtc || !LeaderLobbyReady(DateTime.UtcNow, context))
				{
					_entry?.PauseForRegroup();
					context.StatusLine = "等待固定队全员回到大厅并回报 READY。";
					return;
				}
			}
			if (_team != null && !_entered)
			{
				if (session.Plan.TeamMember && !_memberPrepared && !PrepareMember(context)) return;
                if (BorrowedParty && _memberPrepared) _team.MemberVerified();
				if (!_team.Update(context))
				{
					_entry?.PauseForRegroup();
					return;
				}
			}
			if (!_entered && !PrepareTarget(context)) return;
            if ((!_entered && !TryEnterDuty(context)) || context.Duty.StateReadFailed || context.Duty.IsTransitioning || DutyState.IsClientTransitioning)
			{
				return;
			}
			ObserveDutyCompletion(context);
            // A discovery permits only a normal exit. Do not advance the return,
            // loop, save, hoard, team or exchange flows before the actual credit.
            if (context.PendingSummit is { } pending && !UpdateSummitPayment(context,pending)) return;
			if (session.Plan.HoldAfterClear && context.DutyCompletionObserved && !context.DutyFailureObserved && !context.TerminalRewardsRequired)
			{
				context.EntryReadyForDuty = false;
				context.Navigator.CancelAll();
				context.StatusLine = "王战已通关；保留副本现场，未退本、未清理存档。";
				_aborted = true;
				_complete = true;
				Service.Log.Info("[Farming] HoldAfterClear: retaining duty and owned save for exit validation");
				return;
			}
			if (context.Duty.IsInDuty)
			{
				if (context.BlockRewardExit && (context.AttemptAborted || context.DutyFailureObserved))
				{
					context.StatusLine = L10n.Text("终局奖励尚未核验，已停止并留在副本内，请手动确认。",
						"Reward unverified. Stopped inside the duty for manual review.");
					context.StatusIsError = _complete = true;
					return;
				}
				if (context.AttemptAborted)
				{
					_aborted = true;
					if (!context.TryHoldFailedAttempt(context.AttemptAbortReason))
					{
						RequestLeave();
					}
				}
				else if (context.DutyFailureObserved)
				{
					if (!context.TryHoldFailedAttempt("攻略失败") && !session.Plan.EmergencyTakeover && (session.Plan.Mode == FarmingMode.DeepProgression || session.Plan.Mode == FarmingMode.SpeedLeveling || session.Plan.Mode == FarmingMode.Hoard) && EurekaOrthosPolicy.AllowsSaveDeletion(session.Plan.DungeonId))
					{
						_recoverFailure = !session.Plan.IsSavedClimb;
						RequestLeave();
					}
				}
				else if (session.Plan.ReusesSave && HoardDiscoveryPomanderPolicy.ShouldProtectPreparedSaveFloor(session.Plan.Mode, context.Duty.Floor, _entryFloor, context.Duty.IsBossFloor, context.HarvestComplete))
				{
					if (!context.HarvestComplete)
					{
						_aborted = true;
						context.AttemptAborted = true;
						context.AttemptAbortReason = "已到存档保护边界；停止速刷，不计完成轮数。";
					}
					else
					{
						context.HarvestComplete = true;
					}
					RequestLeave();
				}
				return;
			}
			if (context.BlockRewardExit)
			{
				context.StatusLine = (context.TerminalRoomObserved ? "最终奖励房尚未完成验收；探索已停止，请检查终局奖励纪录。" : "尚未观测到最终奖励房；探索已停止并保留现场，请检查终局物件与奖励。");
				context.StatusIsError = true;
				_complete = true;
				return;
			}
			if (_exit == null)
			{
				_exit = new DungeonExitController(returnToEntrance: true, _dungeon.NpcDataId);
			}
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
                if (Directed) context.FarmingPlan=session.Plan;
			}
			_aborted |= context.AttemptAborted;
			FarmingAttemptResult result = new FarmingAttemptResult(_entryFloor, context.DutyCompletionObserved, context.DutyFailureObserved, context.HarvestComplete, _aborted)
                { InactivityExpelled = context.Activity?.Expelled == true };
			if (session.Plan.EmergencyTakeover)
			{
				_aborted = true;
				_complete = true;
				int endFloor = session.Plan.StopAfterFloor ?? (_entryFloor + 9);
				context.StatusLine = (result.DutyCompleted && !result.DutyFailed && !result.Aborted)
					? $"紧急接手已完成（已通关至第 {endFloor} 层并退本）；已自动停止，未删除存档、未进入下一层。"
					: "紧急接手已结束；已自动停止并保留游戏内存档，未删除存档。";
				Service.Log.Info($"[EmergencyTakeover] finished: completed={result.DutyCompleted} failed={result.DutyFailed} aborted={result.Aborted} range={_entryFloor}-{endFloor}");
				return;
			}
			if (FarmingSessionPolicy.ReachedStopBoundary(session.Plan, in result))
			{
				_aborted = true;
				_complete = true;
				context.StatusLine = $"已通过 {session.Plan.StopAfterFloor} 层；停止并保留存档，等待验收。";
				Service.Log.Info($"[Farming] Progression stop boundary reached: cleared={_entryFloor + 9}, next={_entryFloor + 10}, ownedSlot={session.OwnedSlot}");
				return;
			}
			FarmingSessionDecision decision = FarmingSessionPolicy.Decide(session.Plan, in result, session.ConsecutiveFailures);
            if (SaveEventCompat.Strict && !_reportedDecision)
            {
                _reportedDecision = true;
                TwTrace.Emit("tw-save-cleanup", new
                {
                    step = "decision", dungeon = session.Plan.DungeonId, mode = session.Plan.Mode.ToString(),
                    entry = _entryFloor, slot = session.OwnedSlot, owned = CreatedSaveProof.Get(session) != null,
                    result.DutyCompleted, result.DutyFailed, result.Aborted, decision.DeleteOwnedSave,
                    decision.CountCycle, decision.NextFloor, decision.RecoverFailure, error = decision.Error.Length != 0
                });
            }
			if (Directed && !SettleTarget(context,decision)) return;
            if (session.Plan.ClimbSeries && decision.CountCycle && decision.Error.Length==0)
            {
                if (!SettleClimb(context)) return;
                if (session.PersistPause!=null)
                {
                    FinishPause(context,L10n.Text("本轮登顶已完成，已按要求停止并保留存档。",
                        "Summit complete. Stopped as requested with saves kept."));
                    return;
                }
                if (!SettleClimb(context)) return;
            }
            if (MetQuantity && !decision.CountCycle)
            {
                // A partial tier is still a usable save. Do not reset it merely because the item goal was met.
                _complete=true;
                return;
            }
            IReadOnlyList<SaveSlotSnapshot>? justBound = null;
			if (!BorrowedParty && session.Plan.TeamMember && session.OwnedSlot < 0 && decision.Error.Length == 0
				&& (decision.DeleteOwnedSave || !decision.CountCycle) && !BindMember(context, decision.NextFloor, decision.DeleteOwnedSave, out justBound))
				return;
			if (Directed && !decision.CountCycle && session.PauseHoard!=null &&
                !PinTargetPause(context,decision.NextFloor,justBound)) return;
            Func<SaveSlotSnapshot, string> persistPause = session.PersistPause;
			if (persistPause != null)
			{
				if (!result.DutyCompleted || result.DutyFailed || result.Aborted || decision.Error.Length > 0)
				{
					FinishPause(context, "本组未正常通关，没有可续跑的存档。", error: true);
					return;
				}
				if (!decision.CountCycle)
				{
					VerifyPauseSave(context, decision.NextFloor, persistPause, justBound);
					return;
				}
			}
			if (session.Plan.ReusesSave)
			{
				if (_verification == null)
				{
					_verification = new DungeonEntryController(_dungeon, session.Source.ExpectedFloor.GetValueOrDefault(), 0, session.Source, verifyOnly: true);
				}
				if (!_verification.IsPrepared)
				{
					_verification.Prepare(context);
				}
				if (_verification.Update().Outcome == EntryOutcome.Pending)
				{
					return;
				}
				if (context.StatusIsError)
				{
					_complete = true;
					return;
				}
			}
			if (decision.DeleteOwnedSave && !session.Plan.IsSavedClimb && EurekaOrthosPolicy.AllowsSaveDeletion(session.Plan.DungeonId))
			{
				bool skipManualDelete = false;
				bool reuseOpenedManualSaveList = _memberBound != null;
				if (RequireCreatedProof && !CreatedSaveProof.CanPollCleanup(session, _delete))
                {
                    context.StatusLine="無法核對本次新建的存檔。已停止並保留存檔，請手動確認。";
                    context.StatusIsError=true;
                    _complete=true;
                    TwTrace.Emit("tw-duty-transition",new {step="cleanup-refused-unowned"});
                    TwTrace.Emit("tw-save-cleanup",new {step="unowned", slot=session.OwnedSlot, inProgress=_delete!=null});
                    return;
                }
                if (session.OwnedSlot < 0 && fixedLeader)
				{
					if (!_manualSaveOpener.TryReadSlots(context, _dungeon, out IReadOnlyList<SaveSlotSnapshot> manualSlots, out string openStatus, out bool timedOut))
					{
						if (timedOut)
						{
							context.StatusLine = "等待手动进本后的练级存档列表超时，拒绝自动删除，请手动处理。";
							context.StatusIsError = true;
							_complete = true;
							Service.Log.Warning("[FixedParty] leader manual-entry save list open timed out");
						}
						else
						{
							context.StatusLine = openStatus;
						}
						return;
					}
					FixedPartySaveDecision manualDecision = FixedPartyManualDeletePolicy.DecideLeaderFallback(manualSlots, _entryFloor);
					if (manualDecision.Match == FixedPartySaveMatch.Ambiguous)
					{
						context.StatusLine = "固定队队长手动进本后发现多个模糊匹配的练级存档，拒绝自动删除，请手动处理。";
						context.StatusIsError = true;
						_complete = true;
						return;
					}
					if (manualDecision.Match == FixedPartySaveMatch.None)
					{
						skipManualDelete = true;
						_manualSaveOpener.CloseOpenedWindows();
						Service.Log.Info($"[FixedParty] leader manual-entry delete skipped: no unique save in range {_entryFloor}..{_entryFloor + 10}");
					}
					else
					{
						session.BindCreatedSave(manualDecision.Slot);
						reuseOpenedManualSaveList = true;
						Service.Log.Info($"[FixedParty] leader manual-entry matched save slot={manualDecision.Slot}");
					}
				}
				if (!skipManualDelete && session.OwnedSlot < 0)
				{
					context.StatusLine = "无法识别本任务建立的存档；停止清理。";
					context.StatusIsError = true;
					_complete = true;
					return;
				}
				if (!skipManualDelete && _delete == null)
				{
                    if (VerifyNewClimb && !CanConfirmClimbReset())
                    {
                        RejectEntry(context,L10n.Text("无法核对登顶计划，已保留存档。","Climb verification failed. Saves kept."));
                        return;
                    }
                    if (Directed && _entryFloor==session.Plan.TerminalEntryFloor &&
                        CreatedSaveProof.Get(session)?.PermitSummit(session,context.TerminalRewardVerified)!=true)
                    {
                        StopTarget(context,L10n.Text("未确认终局奖励或存档归属。","Unverified reward or save owner."));
                        return;
                    }
					_delete = new GenericDeleteSaveFlow(_dungeon, session.OwnedSlot, (IReadOnlyList<SaveSlotSnapshot> slots) => ValidateOwnedSave(slots), reuseOpenSaveData: reuseOpenedManualSaveList)
                    {
						Proof = RequireCreatedProof ? CreatedSaveProof.Get(session) : null,
						ConfirmOwner = VerifyNewClimb ? CanConfirmClimbReset : Directed ? CanConfirmTargetReset : _timeout is { Confirmed:true } timeout
							? () => timeout.SameOwner(session.Plan.DungeonId, session.OwnedSlot, _entryFloor, CreatedSaveProof.Current())
							: null
					};
					_delete.Prepare(context);
				}
				if (!skipManualDelete && !_delete.Update(framework))
				{
					return;
				}
				if (context.StatusIsError)
				{
					_complete = true;
					return;
				}
				TwTrace.Emit("tw-save-cleanup", new {step="finished", slot=session.OwnedSlot, dungeon=session.Plan.DungeonId, decision.CountCycle, decision.NextFloor});
                session.ConfirmOwnedSaveDeleted();
			}
			CountsAsCycle = decision.CountCycle;
			_recoverFailure = decision.RecoverFailure;
			TwTrace.Emit("tw-duty-transition",new {step="attempt-complete",decision.NextFloor,decision.CountCycle,decision.RecoverFailure,decision.DeleteOwnedSave});
            session.CompleteAttempt(in result, in decision, context.HoardDiscoveries);
			if (session.PersistPause != null)
			{
				FinishPause(context, "已完成最终层与收尾，任务已停止。");
				return;
			}
			if (decision.Error.Length > 0)
			{
				context.StatusLine = session.Plan.IsSavedClimb
					? context.AttemptAbortReason + L10n.Text("接手登顶未正常通关，已停止并保留原存档。", "Climb stopped before completion. Your save was preserved.")
					: context.AttemptAbortReason + decision.Error + " 探索已停止。";
				context.StatusIsError = true;
			}
			else
			{
				ref string statusLine = ref context.StatusLine;
				string text;
				if (decision.RecoverFailure)
				{
					text = $"攻略失败 {session.Failures} 次；从第 {session.NextFloor} 层重开。";
				}
				else
				{
					text = session.Plan.IsSavedClimb
						? decision.CountCycle
							? session.Plan.AnotherClimb
                                ? L10n.Text("已登顶并保留原档。下一轮将检查空槽。","Original save kept. Checking for a free slot next.")
                                : L10n.Text("已登顶，保留原存档。", "Summit reached. Save preserved.")
							: L10n.Text($"本组通关，将从原存档继续第 {session.NextFloor} 层。", $"Set cleared. Continuing the same save at floor {session.NextFloor}.")
						: (decision.CountCycle ? (session.Plan.ClimbSeries && !decision.DeleteOwnedSave
                            ? L10n.Text("已完成登顶计划，末轮存档已保留。","Climbs complete. Final save kept.") : "本轮完成；存档收尾已验证。") : $"本组通关；将接续 {session.NextFloor} 层。");
				}
				statusLine = text;
			}
			Service.Log.Info($"[Farming] mode={session.Plan.Mode}, entry={_entryFloor}, clear={context.DutyCompletionObserved}, failure={context.DutyFailureObserved}, harvest={context.HarvestComplete}, discoveries={context.HoardDiscoveries}, aborted={_aborted}, reason={context.AttemptAbortReason}, cycle={CountsAsCycle}, next={session.NextFloor}, deleteOwned={decision.DeleteOwnedSave}, source={session.Source.Description}");
			_settled = true;
			_complete = context.StatusIsError || _aborted || _recoverFailure || context.Grips.Update(context, _dungeon);
		}
	}

	private void VerifyPauseSave(RunContext ctx, int nextFloor, Func<SaveSlotSnapshot, string?> persist, IReadOnlyList<SaveSlotSnapshot>? slots)
	{
		if (session.OwnedSlot < 0 && !session.Plan.IsSavedClimb)
		{
			FinishPause(ctx, "无法辨认本任务的存档槽位。", error: true);
			return;
		}
		if (session.Plan.TeamMember)
		{
			if (slots == null && !_manualSaveOpener.InspectMember(ctx, _dungeon, session, MemberRead.Pause, _entryFloor, nextFloor, out slots)) return;
			session.Source.ConfigureForEntry(false,nextFloor,session.OwnedSlot>=0 ? session.OwnedSlot : null,session.Plan.MaxFloor);
			if (!session.Source.Observe(slots, out var current, out var error))
			{
				FinishPause(ctx, error, true);
				return;
			}
			var problem = persist(current);
			FinishPause(ctx, problem ?? $"已暂停。继续时从第 {nextFloor} 层开始。", problem != null);
			return;
		}
		if (_verification == null)
		{
			_verification = new DungeonEntryController(_dungeon, nextFloor, 0, session.PrepareSource(nextFloor), verifyOnly: true)
            { Proof=RequireCreatedProof ? CreatedSaveProof.Get(session) : null };
			_verification.Prepare(ctx);
		}
		EntryResult entryResult = _verification.Update();
		if (entryResult.Outcome == EntryOutcome.Pending)
		{
			return;
		}
		if (entryResult.Outcome == EntryOutcome.SourceVerified)
		{
			SaveSlotSnapshot? pinned = session.Source.Pinned;
			if (pinned.HasValue)
			{
				SaveSlotSnapshot valueOrDefault = pinned.GetValueOrDefault();
				string text = persist(valueOrDefault);
				FinishPause(ctx, text ?? $"已暂停。继续时从第 {nextFloor} 层开始。", text != null);
				return;
			}
		}
		FinishPause(ctx, entryResult.Reason, error: true);
	}

	private void FinishPause(RunContext ctx, string status, bool error = false)
	{
		_aborted = true;
		_complete = true;
		ctx.StatusLine = status;
		ctx.StatusIsError = error;
		ctx.RecordDiagnostic?.Invoke(error ? "farming-pause-failed" : "farming-pause-complete", new
		{
			floor = _entryFloor,
			slot = session.Source.Pinned?.Index ?? session.OwnedSlot,
			status = status
		});
	}

	private static bool RejectEntry(RunContext ctx, string message)
	{
		ctx.StatusIsError = true;
		ctx.StatusLine = message;
		return false;
	}

	private bool PrepareMember(RunContext ctx)
	{
		if (ctx.Duty.IsInDuty) return RejectEntry(ctx, "未核对队员存档，已停止。");
		if (!_manualSaveOpener.InspectMember(ctx, _dungeon, session, MemberRead.Prepare, session.NextFloor, session.NextFloor, out var slots))
			return false;
		if (BorrowedParty)
        {
            if (!session.SelectPartySave(session.NextFloor,slots,out var failure)) return RejectEntry(ctx,failure);
        }
        else if (session.OwnedSlot >= 0)
        {
            if (!session.PrepareSource().Observe(slots, out _, out var reason)) return RejectEntry(ctx, reason);
            if ((Directed || VerifyNewClimb) && !ContinueMember(ctx,slots)) return false;
		}
		else
		{
			_emptyBefore.Clear();
            if(Directed || VerifyNewClimb) _memberBefore=new List<SaveSlotSnapshot>(slots);
			foreach (var slot in slots)
				if (slot.Empty && slot.Index is 0 or 1) _emptyBefore.Add(slot.Index);
            if (session.Plan.PreservedClimbSlot!=null && !session.Plan.MayCreateIn(0,slots) &&
                !session.Plan.MayCreateIn(1,slots))
                return RejectEntry(ctx,L10n.Text("请确认队员原档仍在，且另有一个可用空槽。","Check the original save and a separate free slot."));
			if (_emptyBefore.Count == 0) return RejectEntry(ctx, "队员没有空闲存档槽位。");
		}
		ctx.RecordDiagnostic?.Invoke("member-save-verified", new { stage = "prepare", floor = session.NextFloor, bound = session.OwnedSlot >= 0 });
		_team?.MemberVerified();
		return _memberPrepared = true;
	}

	private bool BindMember(RunContext ctx, int next, bool deleting, out IReadOnlyList<SaveSlotSnapshot> slots)
	{
		if (!_manualSaveOpener.InspectMember(ctx, _dungeon, session, deleting ? MemberRead.Delete : MemberRead.Bind,
			_entryFloor, next, out slots)) return false;
		// Do not change OwnedSlot while closing. The outer guard would skip
		// this operation on the next frame and settle the attempt prematurely.
		if (!MemberSaveCheck.TryBind(session, slots, _emptyBefore, _entryFloor, next, deleting, out var error))
			return RejectEntry(ctx, error);
		if ((Directed || VerifyNewClimb) && !BindMemberReceipt(ctx,slots,next,deleting)) return false;
        if (deleting) _memberBound = slots[session.OwnedSlot];
		else _manualSaveOpener.RememberHandoff(session);
		ctx.RecordDiagnostic?.Invoke("member-save-verified", new { stage = deleting ? "delete" : "bind", entry = _entryFloor, target = next, bound = true });
		return true;
	}

	private bool TryEnterDuty(RunContext ctx)
	{
		if (session.Plan.IsSavedClimb)
		{
			// During a zone change ContentId may temporarily read as zero.
			// Do not inspect a save or report a character change until ready.
			if (ctx.Duty.IsTransitioning || DutyState.IsClientTransitioning || ctx.Duty.StateReadFailed ||
				Service.LocalPlayer == null || Service.PlayerState.ContentId == 0)
			{
				ctx.StatusLine = L10n.Text("等待角色与楼层载入。", "Waiting for character and floor data.");
				return false;
			}
			if (!session.Plan.IsTeam && !ctx.Duty.IsInDuty && Service.PartyList.Length > 1)
				return RejectEntry(ctx, L10n.Text("当前已组队，单人接手登顶已停止，保留原档。", "A party was formed. Solo climb stopped. Save preserved."));
		}
		ulong? resumeCharacter = session.ResumeCharacter;
		if (resumeCharacter.HasValue)
		{
			ulong valueOrDefault = resumeCharacter.GetValueOrDefault();
			if (Service.PlayerState.ContentId != valueOrDefault)
			{
				ctx.StatusLine = session.Plan.IsSavedClimb
					? L10n.Text("角色已变更，接手登顶已停止。", "Character changed. Climb stopped.")
					: "继续期间角色已变更，请使用暂停时的角色重试。";
				ctx.StatusIsError = true;
				return false;
			}
		}
		if (session.Plan.TeamMember)
		{
			if (!ctx.Duty.IsInDuty)
			{
				ctx.Metrics?.PreparingEntry(session.NextFloor);
				_memberConfirm ??= new MemberDutyConfirmController(_dungeon.DutyDungeonId, session.NextFloor)
                { AllowedEntrances=EntranceMask };
				_memberConfirm.Update(ctx, DateTime.UtcNow);
				return false;
			}
			if (ctx.Duty.Floor <= 0 || ctx.Duty.DungeonId == 0) return false;
			if (Directed)
            {
                int actual=ctx.Duty.Floor;
                if (_memberConfirm?.ConfirmedFloor!=actual || ctx.Duty.DungeonId!=session.Plan.DungeonId ||
                    (session.OwnedSlot<0 ? !session.SelectEntrance(actual) :
                        CreatedSaveProof.Get(session)?.ConfirmDuty(ctx.Duty.DungeonId,actual,CreatedSaveProof.Current(),true)!=true))
                    return StopTarget(ctx,L10n.Text("队员入场层段或存档凭据不符。","Member entry or save evidence mismatch."));
            }
            if (VerifyNewClimb && (_memberConfirm?.ConfirmedFloor!=session.NextFloor ||
                session.OwnedSlot>=0 && CreatedSaveProof.Get(session)?.ConfirmDuty(ctx.Duty.DungeonId,
                    ctx.Duty.Floor,CreatedSaveProof.Current(),true)!=true))
                return RejectEntry(ctx,L10n.Text("队员新档入场凭据不符，已保留存档。","Unverified member entry. Saves kept."));
            if (ctx.Duty.DungeonId != _dungeon.DutyDungeonId || ctx.Duty.Floor != session.NextFloor)
				return RejectEntry(ctx, "队员入场地宫或层段不符，已停止。");
			if (session.ConfirmResume != null && session.ConfirmResume() is string failure) return RejectEntry(ctx, failure);
            if (session.ConfirmResume!=null || BorrowedParty) session.MarkResumed();
            BeginDuty(ctx, session.NextFloor);
			return true;
		}
		if (_entry == null)
		{
			FarmingEntryFacts facts = new FarmingEntryFacts(!ctx.Duty.StateReadFailed && !ctx.Duty.IsTransitioning && !DutyState.IsClientTransitioning, ctx.Duty.IsInDuty, ctx.Duty.DungeonId, ctx.Duty.Floor);
			FarmingEntryDecision farmingEntryDecision = session.DecideEntry(in facts, _dungeon.DutyDungeonId);
			ctx.StatusLine = farmingEntryDecision.Reason;
			if (farmingEntryDecision.Action == FarmingEntryAction.Wait)
			{
				return false;
			}
			ctx.RecordDiagnostic?.Invoke("farming-entry-observed", new
			{
				action = farmingEntryDecision.Action.ToString(),
				facts = facts,
				expectedDungeon = _dungeon.DutyDungeonId,
				entryFloor = session.NextFloor,
				savedClimb = session.Plan.IsSavedClimb,
				ownedSlot = session.OwnedSlot
			});
			if (farmingEntryDecision.Action == FarmingEntryAction.Conflict)
			{
				ctx.StatusIsError = true;
				return false;
			}
			if (farmingEntryDecision.Action == FarmingEntryAction.Attach)
			{
				if (session.ConfirmResume != null)
				{
					ctx.StatusLine = "继续前须在副本外验证原存档。";
					ctx.StatusIsError = true;
					return false;
				}
				BeginDuty(ctx, session.NextFloor);
				if (session.Plan.IsSavedClimb)
				{
					ctx.StatusLine = L10n.Text($"已接手第 {ctx.Duty.Floor} 层，将继续至第 {session.Plan.MaxFloor} 层。",
						$"Took over on floor {ctx.Duty.Floor}. Climbing to floor {session.Plan.MaxFloor}.");
					return true;
				}
				ctx.PreparedSaveDescription = L10n.English ? $"Resume in duty, save {session.OwnedSlot + 1}, floor {_entryFloor}" : L10n.Chinese($"原副本接续，存档 {session.OwnedSlot + 1}，起点 {_entryFloor} 层");
				ctx.StatusLine = $"原副本接续：第 {ctx.Duty.Floor} 层。";
				Service.Log.Info($"[Farming] Resumed existing duty: floor={ctx.Duty.Floor}, entryFloor={_entryFloor}, ownedSlot={session.OwnedSlot}, holdOnFailure={session.Plan.HoldOnFailure}");
				return true;
			}
			if (session.Plan.IsSavedClimb || session.Plan.SaveUse == SaveUse.Prepared || session.OwnedSlot >= 0)
			{
				if ((Directed || VerifyNewClimb) && CreatedSaveProof.Get(session)==null)
                    return StopTarget(ctx,L10n.Text("缺少原档凭据。","Missing continued-save receipt."));
                PreparedSaveBinding preparedSaveBinding = session.PrepareSource();
				_entry = new DungeonEntryController(_dungeon, preparedSaveBinding.ExpectedFloor.GetValueOrDefault(), 0, preparedSaveBinding)
                { Proof=RequireCreatedProof ? CreatedSaveProof.Get(session) : null };
			}
			else
			{
				_creatingSave = true;
				_entry = new DungeonEntryController(_dungeon, session.NextFloor) { AllowedEntrances=EntranceMask };
			}
			_entry.Prepare(ctx);
			ctx.Metrics?.PreparingEntry(_entry.SourceFloor);
		}
		EntryResult entryResult = _entry.Update();
		if (entryResult.Outcome == EntryOutcome.SourceConflict)
		{
			session.RejectResumeSource?.Invoke(entryResult.Reason);
		}
		if (entryResult.Outcome != EntryOutcome.Entered)
		{
			return false;
		}
		if (ctx.Duty.DungeonId != _dungeon.DutyDungeonId || ctx.Duty.Floor != entryResult.Floor)
		{
			ctx.StatusLine = "入场地宫／楼层与来源不符；请手动退本并检查存档。";
			ctx.StatusIsError = true;
			return false;
		}
		if (session.Plan.IsSavedClimb && !session.AcceptClimbSlot(entryResult.Slot))
			return RejectEntry(ctx, L10n.Text("入场存档与选定槽位不符，接手已停止。", "Entered save does not match the selected slot. Climb stopped."));
		if (Directed && _creatingSave && !session.SelectEntrance(entryResult.Floor))
            return StopTarget(ctx,L10n.Text("实际入口不属于目标路线。","Unexpected target entry."));
        if (_creatingSave && ((RequireCreatedProof && _entry.Proof==null) || !session.BindCreatedSave(entryResult.Slot)))
		{
			ctx.StatusLine = "入场来源未由本任务建立；停止自动化，请手动退本。";
			ctx.StatusIsError = true;
			return false;
		}
		if (RequireCreatedProof && _creatingSave && _entry.Proof!=null)
        {
            CreatedSaveProof.Remember(session,_entry.Proof);
            TwTrace.Emit("tw-save-cleanup", new { step="bound", dungeon=session.Plan.DungeonId,
                slot=session.OwnedSlot, entry=entryResult.Floor, owned=CreatedSaveProof.Get(session)!=null });
        }
        Func<string> confirmResume = session.ConfirmResume;
		if (confirmResume != null)
		{
			string text = confirmResume();
			if (text != null)
			{
				ctx.StatusLine = text;
				ctx.StatusIsError = true;
				return false;
			}
			session.MarkResumed();
		}
		BeginDuty(ctx, entryResult.Floor);
		return true;
	}

	private void BeginDuty(RunContext ctx, int entryFloor)
	{
		_team?.Dispose();
		_entryFloor = entryFloor;
        if (Directed)
        {
            session.Source.ReleaseCheckpointPin();
            ApplyTargetSet(ctx,entryFloor);
        }
		_entered = true;
		bool selected = _entry is { HasSelectionReceipt: true } &&
			_entry.SourceSlot == session.OwnedSlot && _entry.SourceFloor == entryFloor;
		_timeout = DutyTimeoutObservation.Begin(session, entryFloor, selected);
		ctx.RecordDiagnostic?.Invoke("duty-timeout-watch", new
		{
			dungeon = session.Plan.DungeonId, entryFloor, selected, armed = _timeout != null,
			cfc = _timeout?.ConditionId, minutes = _timeout?.LimitMinutes
		});
		ctx.TerminalRewardsRequired = (_entryFloor == 91 && ResultAltarPolicy.TryGet(_dungeon.DungeonId, 100, out var _)) || (_entryFloor == 191 && Potd200RewardPolicy.IsTerminal(_dungeon.DungeonId, 200));
		ctx.EntryReadyForDuty = true;
        try { ctx.Activity?.Enter(ctx.FarmingPlan ?? session.Plan); }
        catch (Exception error) { ctx.Activity?.Record("entry-failed",new { reason=error.GetType().Name }); }
	}

	internal void ObserveDutyTimeout(global::Dalamud.Game.Chat.IChatMessage message)
	{
		if (_context?.Activity?.Expelled == true || _timeout is not { Confirmed:false } timer || !timer.InTimeWindow(Environment.TickCount64) ||
			!_entered || _settled || _complete || _aborted ||
			_exit != null || _context is not { EntryReadyForDuty:true } ctx ||
			ctx.StatusIsError || ctx.AttemptAborted || ctx.DutyCompletionObserved || ctx.DutyFailureObserved ||
			ctx.TerminalRoomObserved || ctx.TerminalRewardVerified || ctx.BlockRewardExit ||
			!ctx.Duty.IsInDuty || ctx.Duty.IsTransitioning || ctx.Duty.StateReadFailed) return;
		try
		{
			if (message.LogKind != global::Dalamud.Game.Text.XivChatType.SystemMessage ||
				!DeepDungeonScope.TryReadLive(out var live, out _) ||
				live.DungeonId != ctx.Duty.DungeonId || live.Floor != ctx.Duty.Floor ||
				!timer.Observe(message.LogKind, message.OriginalSender.IsEmpty, message.OriginalMessage.ToString(), Environment.TickCount64,
					Service.ClientState.TerritoryType, live.DungeonId, live.Floor, session.OwnedSlot, CreatedSaveProof.Current())) return;
			// Only publish the result. The normal scenario controls exit, ownership
			// checks, observed-empty confirmation, retry limits and the next entry.
			ctx.MarkDutyFailed();
			ctx.RecordDiagnostic?.Invoke("duty-timeout-confirmed", new
			{
				dungeon = live.DungeonId, floor = live.Floor, entryFloor = _entryFloor,
				territory = Service.ClientState.TerritoryType, cfc = timer.ConditionId, slot = session.OwnedSlot
			});
			Service.Log.Info($"[Farming] Duty time limit confirmed. Dungeon={live.DungeonId} floor={live.Floor} slot={session.OwnedSlot + 1}");
		}
		catch (Exception ex)
		{
			Service.Log.Warning($"[Farming] Timeout evidence processing failed ({ex.GetType().Name}).");
		}
	}

	private void ObserveDutyCompletion(RunContext ctx)
	{
		if (!ctx.DutyCompletionObserved && !ctx.DutyFailureObserved && ctx.Duty.IsInDuty && ctx.Duty.DungeonId == _dungeon.DutyDungeonId && ctx.Duty.Floor >= _entryFloor && ctx.Duty.Floor < _entryFloor + 10 && ctx.Duty.IsBossFloor && ctx.Duty.PassageOpen && !Service.DutyState.IsDutyStarted && !Service.Condition[ConditionFlag.InCombat] && !Eo99TransitionPolicy.ShouldDeferDutyCompletion(ctx.TerminalRewardsRequired, ctx.Duty.Floor))
		{
			IPlayerCharacter localPlayer = Service.LocalPlayer;
			if (localPlayer != null && !localPlayer.IsDead)
			{
				ctx.MarkDutyCompleted();
				ctx.RecordDiagnostic?.Invoke("observed-completed-duty", new
				{
					floor = ctx.Duty.Floor,
					passageOpen = ctx.Duty.PassageOpen,
					ownedSlot = session.OwnedSlot
				});
			}
		}
	}

	private static string DungeonShortLabel(uint dungeonId)
	{
		return dungeonId switch
		{
			1u => "死宫", 
			2u => "天宫", 
			EurekaOrthosPolicy.DungeonId => "EO",
			_ => "PT", 
		};
	}

	private string? ValidateOwnedSave(IReadOnlyList<SaveSlotSnapshot> slots)
	{
		if (VerifyNewClimb && (!CanConfirmClimbReset() ||
                !CompletedClimbRow(session.Plan,slots,session.OwnedSlot,_entryFloor) ||
                CreatedSaveProof.Get(session)?.CanSelect(session.Plan.DungeonId,session.OwnedSlot,slots)!=true))
                return L10n.Text("结算档、队伍或奖励与本轮不符，拒绝重置。","Save, party or reward mismatch. Reset refused.");
            if (Directed && (!CanConfirmTargetReset() || !ctxConfirmed() ||
            CreatedSaveProof.Get(session)?.CanSelect(session.Plan.DungeonId,session.OwnedSlot,slots)!=true ||
            !TargetHoard.ValidCompletionRow(session.Plan,slots,session.OwnedSlot,_entryFloor)))
            return L10n.Text("无法确认定向挖宝的结算存档，拒绝删除。","Could not verify the completed save. Reset refused.");
        bool ctxConfirmed() => _context is { DutyCompletionObserved:true, DutyFailureObserved:false, AttemptAborted:false };
        if (_timeout is { Confirmed:true } timer &&
			!timer.MatchesCleanup(session.Plan.DungeonId, session.OwnedSlot, _entryFloor, CreatedSaveProof.Current(), slots))
			return L10n.Text("超时后的角色、职业或存档来源已变化，停止清理并保留存档。", "Save ownership changed after timeout. Stopped and kept the save.");
		if (_memberBound is { } expected)
		{
			foreach (var slot in slots)
				if (slot.Index == expected.Index && slot != expected)
					return "队员存档已变化，拒绝删除。";
		}
		return OwnedSavePolicy.ValidateForDeletion(slots, session.OwnedSlot, _entryFloor, session.Source.Pinned);
	}

	private void RequestLeave()
	{
		_context?.RunOptions.Update((RunOptions o) =>
		{
			o.LeaveMode = LeaveMode.Immediate;
		});
	}

	public void Dispose()
	{
		_entry?.Dispose();
		_verification?.Dispose();
		_exit?.Dispose();
		_delete?.Dispose();
		_receipts?.Dispose();
        ResetClimbCheck();
		_memberConfirm?.Dispose();
		_manualSaveOpener.Dispose();
		_team?.Dispose();
		_leaderChat?.Dispose();
		_leaderChat = null;
		_context = null;
	}
}
