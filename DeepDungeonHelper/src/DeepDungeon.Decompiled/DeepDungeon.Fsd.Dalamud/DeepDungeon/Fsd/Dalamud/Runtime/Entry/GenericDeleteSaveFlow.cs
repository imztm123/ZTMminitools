// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-22.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
#nullable enable annotations
using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Dalamud.moveHelper;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

public sealed class GenericDeleteSaveFlow
{
	private EntranceWindowCleanup _cleanup = new EntranceWindowCleanup();

	private RunContext? _ctx;

	private readonly DungeonData _dungeon;

	private readonly Func<IReadOnlyList<SaveSlotSnapshot>, string?>? _validateSource;

	private readonly int _slotIndex;

	private readonly bool _reuseOpenSaveData;

	private readonly Dictionary<string, DateTime> _cooldowns = new Dictionary<string, DateTime>();

	private readonly Dictionary<string, DateTime> _seenSince = new Dictionary<string, DateTime>();

	private DateTime _nextTry = DateTime.MinValue;

	private string _lastStatus = string.Empty;

	private DateTime _lastLog = DateTime.MinValue;

	private DateTime _lastProgress = DateTime.MinValue;

	private DateTime _postInteractUntil = DateTime.MinValue;

	private DateTime _noWindowSince = DateTime.MinValue;

	private DateTime _lastMenuFire = DateTime.MinValue;

	private bool _firstProbeDone;

	private bool _deleteSlotClickSent;

    internal CreatedSaveProof Proof {get;init;}
    internal Func<bool>? ConfirmOwner { get; init; }
    private SaveSlotSnapshot[] _requestedRows;
    private readonly SaveReadWait _requestWait=new();
    private long _deleteClickAt;
    private nint _deleteWindow;
    private ushort _deleteWindowId;

	private long? _deleteSubmittedAt;

	private bool _targetSlotObservedEmptyAfterDelete;

	private bool _freshListRequested;

	private DateTime _lastNpcNotFound = DateTime.MinValue;

	private NavigationHelper? _npcNavHelper;

	private readonly OutsideApproachController _approach = new OutsideApproachController();

	private static readonly TimeSpan StabilityShort = TimeSpan.FromMilliseconds(150L);

	private static readonly TimeSpan StabilityNormal = TimeSpan.FromMilliseconds(250L);

	private static readonly TimeSpan DeleteVerificationWindow = TimeSpan.FromSeconds(10L);

	public GenericDeleteSaveFlow(DungeonData dungeon, int slotIndex, Func<IReadOnlyList<SaveSlotSnapshot>, string?>? validateSource = null, bool reuseOpenSaveData = false)
	{
		_dungeon = dungeon;
		_validateSource = validateSource;
		if (slotIndex < 0)
		{
			throw new ArgumentOutOfRangeException("slotIndex");
		}
		_slotIndex = slotIndex;
		_reuseOpenSaveData = reuseOpenSaveData;
	}

	public void Prepare(RunContext context)
	{
		_ctx = context;
        if(SaveEventCompat.Strict)SaveEventCompat.ResetRead();
		_cleanup = new EntranceWindowCleanup();
		_cooldowns.Clear();
		_seenSince.Clear();
		_lastProgress = DateTime.Now;
		_nextTry = DateTime.MinValue;
		_postInteractUntil = DateTime.MinValue;
		_noWindowSince = DateTime.Now;
		_lastMenuFire = DateTime.MinValue;
		_firstProbeDone = false;
		_deleteSlotClickSent = false;
		_deleteSubmittedAt = null;
		_targetSlotObservedEmptyAfterDelete = false;
		_freshListRequested = false;
		_npcNavHelper = new NavigationHelper(context.Navigator);
		if (_ctx != null)
		{
			_ctx.StatusLine = _dungeon.Name + " Del: prepared";
			try
			{
				Service.Log.Info("[GenericDeleteSaveFlow] " + _dungeon.Name + " Del: prepared");
			}
			catch
			{
			}
		}
	}

	public unsafe bool Update(IFramework framework)
	{
		if (_ctx == null)
		{
			return false;
		}
		if (DutyState.IsClientTransitioning || _ctx.Duty.IsInDuty)
		{
			_approach.Reset();
			return false;
		}
		if (SaveEventCompat.Strict && !_targetSlotObservedEmptyAfterDelete)
        {
            if (Proof==null || Proof.Consumed)
                return Fail("無法證明存檔為本次探索新建，保留存檔。");
            if ((_freshListRequested || _deleteSlotClickSent || _deleteSubmittedAt.HasValue) && _requestWait.Expired(Environment.TickCount64))
                return Fail("等待刪除清單或確認結果逾時。請手動檢查存檔，未重送指令。");
        }
        RefreshCloseNpcApproach();
		if (DateTime.Now < _nextTry)
		{
			return false;
		}
		bool reusePreopenedDeleteList = false;
		if (_reuseOpenSaveData && DeepDungeonUi.TryGetAddon("DeepDungeonSaveData", out var preopenedSaveData) && DeepDungeonUi.IsSaveListForDeletion(preopenedSaveData))
		{
			reusePreopenedDeleteList = true;
			_freshListRequested = true;
		}
		if (!reusePreopenedDeleteList && !_cleanup.Ready(_ctx))
		{
			return false;
		}
		bool flag = DeepDungeonUi.TryGetSelectYesNo(out var addon);
		bool flag2 = DeepDungeonUi.TryGetAddon("DeepDungeonSaveData", out var addon2);
		bool flag3 = DeepDungeonUi.TryGetAddon("DeepDungeonMenu", out var _);
		MarkPresence("yesno", flag);
		MarkPresence("save", flag2);
		MarkPresence("menu", flag3);
		bool flag4 = flag | flag2 | flag3;
        if (SaveEventCompat.Strict && flag4 && !_targetSlotObservedEmptyAfterDelete && _requestWait.Expired(Environment.TickCount64))
            return Fail("存檔視窗未就緒，已停止。請匯出日誌，未重送指令。");
		UpdateNoWindow(flag4);
		if (flag4)
		{
			_approach.Reset();
			_npcNavHelper?.Cancel();
		}
		if (flag)
		{
			if (_deleteSubmittedAt.HasValue)
			{
				if (!_targetSlotObservedEmptyAfterDelete && DeleteVerificationExpired("yesno"))
				{
					return Fail($"已送出存档 {_slotIndex + 1} 的删除确认，但对话仍阻止重新读取该槽。删除结果未确认。");
				}
				SetStatus(_dungeon.Name + " Del: waiting for the same slot's delete result");
				return false;
			}
			if (!SeenStable("yesno", StabilityShort) || IsOnCooldown("yesno"))
			{
				return false;
			}
			if (!_deleteSlotClickSent)
			{
				SetStatus(_dungeon.Name + " Del: waiting for confirmation with a known target slot");
				return false;
			}
			if (!DeepDungeonUi.IsDeleteSaveConfirmationPrompt(addon, out string error))
			{
				TwTrace.Emit("tw-duty-transition",new {step="delete-prompt-not-verified",slot=_slotIndex},"delete-blocked","unexpected-prompt");
                SetStatus(SaveEventCompat.Strict?"等待核對刪除確認，未操作。":_dungeon.Name + " Del: waiting for unrelated confirmation (" + error + ")");
				return false;
			}
			if (SaveEventCompat.Strict)
            {
                if (!flag2 || addon2==null || (nint)addon2!=_deleteWindow || addon2->Id!=_deleteWindowId ||
                    _requestedRows==null || Environment.TickCount64-_deleteClickAt>8000)
                    return Fail("刪除確認的來源視窗已變更，未送出確認。");
                if (!SaveEventCompat.ReadConfirmation(_dungeon.DutyDungeonId,_slotIndex,out var current))
                    return false;
                if (Proof==null || !Proof.CanSelect(_dungeon.DutyDungeonId,_slotIndex,current) ||
                    !current.SequenceEqual(_requestedRows) || _validateSource?.Invoke(current)!=null)
                    return Fail("刪除確認前存檔內容已變更，未送出確認。");
            }
            if (ConfirmOwner?.Invoke() == false)
				return Fail(L10n.Text("超时后的存档归属已变化，未确认删除。", "Save ownership changed. Deletion was not confirmed."));
			SetStatus(_dungeon.Name + " Del: confirming delete");
			if (!DeepDungeonUi.Fire(addon, 0))
			{
				return Fail(_dungeon.Name + " Del: delete confirmation callback failed");
			}
			_deleteSubmittedAt = Environment.TickCount64;
            _requestWait.Clear();
            TwTrace.Emit("tw-duty-transition",new {step="delete-submitted",slot=_slotIndex});
			_freshListRequested = false;
			SetCooldown("yesno", InteractionTiming.GetRetryInterval());
			_lastProgress = DateTime.Now;
			_nextTry = DateTime.Now.Add(InteractionTiming.GetRetryInterval());
			return false;
		}
		if (flag2 && SeenStable("save", StabilityNormal) && !IsOnCooldown("save-slot"))
		{
			if (!_freshListRequested)
			{
				SetStatus(_dungeon.Name + " Del: closing residual save list before refresh");
				DeepDungeonUi.TryCloseAddon("DeepDungeonSaveData");
				_nextTry = DateTime.Now.Add(InteractionTiming.GetRetryInterval());
				return false;
			}
			if (!DeepDungeonUi.IsSaveListForDeletion(addon2))
			{
				SetStatus(_dungeon.Name + " Del: closing a non-delete save list");
				DeepDungeonUi.TryCloseAddon("DeepDungeonSaveData");
				_nextTry = DateTime.Now.Add(InteractionTiming.GetRetryInterval());
				return false;
			}
			if (!DeepDungeonUi.TryReadSaveSlots(out IReadOnlyList<SaveSlotSnapshot> slots, out string _,_dungeon.DutyDungeonId,true) || !slots.Any((SaveSlotSnapshot slot) => slot.Index == _slotIndex))
			{
				if (!_targetSlotObservedEmptyAfterDelete && DeleteVerificationExpired("save"))
				{
					return Fail($"已送出删除确认，但无法从重新开启的列表读取存档 {_slotIndex + 1}。删除结果未确认。");
				}
				SetStatus(_dungeon.Name + " Del: waiting for save slot state");
				_nextTry = DateTime.Now.AddMilliseconds(250.0);
				return false;
			}
			if (SaveEventCompat.Strict && !_targetSlotObservedEmptyAfterDelete &&
                (Proof==null || !Proof.Matches(_dungeon.DutyDungeonId,_slotIndex,slots,CreatedSaveProof.Current())))
                return Fail("存檔來源、角色或另一槽位已變更，停止清理。");
            if (slots.Single((SaveSlotSnapshot slot) => slot.Index == _slotIndex).Empty)
			{
				if (!_targetSlotObservedEmptyAfterDelete)
					_ctx?.RecordDiagnostic?.Invoke("save-cleanup-verified", new
					{
						slot = _slotIndex, submitted = _deleteSubmittedAt.HasValue,
						slots = slots.Select(s => new { s.Index, s.Empty, s.Enterable, s.StartFloor }).ToArray()
					});
				if(SaveEventCompat.Strict && !_targetSlotObservedEmptyAfterDelete)
                {
                    Proof?.Consume();
                    TwTrace.Emit("tw-duty-transition",new {step="cleanup-empty",submitted=_deleteSubmittedAt.HasValue,slot=_slotIndex});
                }
                _targetSlotObservedEmptyAfterDelete = true;
				SetStatus($"{_dungeon.Name} Del: slot {_slotIndex + 1} verified empty");
				DeepDungeonUi.TryCloseAddon("DeepDungeonSaveData");
				_lastProgress = DateTime.Now;
				_nextTry = DateTime.Now.Add(InteractionTiming.GetRetryInterval());
				return false;
			}
			if (_deleteSubmittedAt.HasValue)
			{
				if (SaveEventCompat.Strict && Environment.TickCount64-_deleteSubmittedAt.Value<10000)
                {
                    _nextTry=DateTime.Now.AddMilliseconds(250);
                    return false;
                }
                return Fail($"已送出删除确认，但重新读取后存档 {_slotIndex + 1} 仍非空，无法确认删除结果。");
			}
			if (SaveEventCompat.Strict)
            {
                if (_deleteSlotClickSent)
                {
                    if (Environment.TickCount64-_deleteClickAt>8000 || _requestedRows==null || !_requestedRows.SequenceEqual(slots))
                        return Fail("未能確認同一筆刪除操作，已停止。");
                    return false;
                }
                if (Proof==null || !Proof.CanSelect(_dungeon.DutyDungeonId,_slotIndex,slots))
                    return Fail("無法核對本次建立的可操作存檔，保留原檔。");
            }
            string text = _validateSource?.Invoke(slots);
			if (!string.IsNullOrEmpty(text))
			{
				return Fail(text);
			}
			SetStatus($"{_dungeon.Name} Del: clicking slot {_slotIndex + 1}");
			if (!DeepDungeonUi.ClickSaveSlotForDelete(_slotIndex,_dungeon.DutyDungeonId,slots,Proof))
			{
				SetStatus(_dungeon.Name + " Del: slot click failed");
				_nextTry = DateTime.Now.Add(InteractionTiming.GetRetryInterval());
				return false;
			}
			_deleteSlotClickSent = true;
            if(SaveEventCompat.Strict)
            {
                _requestedRows=slots.ToArray();
                _deleteClickAt=Environment.TickCount64;
                _deleteWindow=(nint)addon2;
                _deleteWindowId=addon2->Id;
                _requestWait.Clear();
                TwTrace.Emit("tw-duty-transition",new {step="delete-selected",slot=_slotIndex});
            }
			SetCooldown("save-slot", InteractionTiming.GetRetryInterval());
			_lastProgress = DateTime.Now;
			_nextTry = DateTime.Now.Add(InteractionTiming.GetRetryInterval());
			return false;
		}
		if (flag2)
		{
			return false;
		}
		if (flag3 && SeenStable("menu", StabilityShort) && !_targetSlotObservedEmptyAfterDelete && !IsOnCooldown("menu-open-save") && DateTime.Now - _lastMenuFire >= InteractionTiming.GetRetryInterval())
		{
			SetStatus(_deleteSlotClickSent ? (_dungeon.Name + " Del: opening save data to verify slot") : (_dungeon.Name + " Del: opening save data via Agent"));
			_freshListRequested = DeepDungeonUi.OpenDeleteSaveViaAgent(_dungeon.DutyDungeonId);
			_lastMenuFire = DateTime.Now;
			SetCooldown("menu-open-save", InteractionTiming.GetRetryInterval());
			_lastProgress = DateTime.Now;
			_nextTry = DateTime.Now.Add(InteractionTiming.GetRetryInterval());
			return false;
		}
		if (_targetSlotObservedEmptyAfterDelete & flag3)
		{
			SetStatus(_dungeon.Name + " Del: closing entry windows");
			DeepDungeonUi.TryCloseAddon("DeepDungeonMenu");
			_nextTry = DateTime.Now.Add(InteractionTiming.GetRetryInterval());
			return false;
		}
		if (_targetSlotObservedEmptyAfterDelete && !flag2 && !flag3 && !flag && DateTime.Now - _lastProgress > TimeSpan.FromMilliseconds(400L))
		{
			_approach.Reset();
			_npcNavHelper?.Cancel();
			SetStatus(_dungeon.Name + " Del: finished");
			return true;
		}
		if (_targetSlotObservedEmptyAfterDelete)
		{
			return false;
		}
		if (!flag4 && !IsOnCooldown("npc-probe"))
		{
			bool flag5 = DateTime.Now < _postInteractUntil;
			bool flag6 = _noWindowSince != DateTime.MinValue && DateTime.Now - _noWindowSince >= InteractionTiming.GetRetryInterval();
			bool flag7 = !_firstProbeDone;
			bool flag8 = _lastNpcNotFound != DateTime.MinValue;
			if ((flag7 | flag8) || (!flag5 & flag6))
			{
				SetStatus(_dungeon.Name + " Del: interacting with NPC");
				InteractWithDungeonNpc();
				SetCooldown("npc-probe", InteractionTiming.GetRetryInterval());
				_firstProbeDone = true;
				_lastProgress = DateTime.Now;
				_nextTry = DateTime.Now.Add(InteractionTiming.GetRetryInterval());
				return false;
			}
		}
		_nextTry = DateTime.Now.AddMilliseconds(150.0);
		return false;
		bool DeleteVerificationExpired(string window)
		{
			long? deleteSubmittedAt = _deleteSubmittedAt;
			if (deleteSubmittedAt.HasValue)
			{
				long valueOrDefault = deleteSubmittedAt.GetValueOrDefault();
				if ((double)(Environment.TickCount64 - valueOrDefault) >= DeleteVerificationWindow.TotalMilliseconds)
				{
					return SeenStable(window, DeleteVerificationWindow);
				}
			}
			return false;
		}
		bool Fail(string s)
        {
            TwTrace.Emit("tw-duty-transition",new {step="cleanup-stopped",slot=_slotIndex,proof=Proof!=null,selected=_deleteSlotClickSent,submitted=_deleteSubmittedAt.HasValue});
			_approach.Reset();
			_npcNavHelper?.Cancel();
			SetStatus(s);
			if (_ctx != null)
			{
				_ctx.StatusIsError = true;
			}
			return true;
		}
		void InteractWithDungeonNpc()
		{
			if (_dungeon.NpcDataId == 0)
			{
				SetStatus(_dungeon.Name + " Del: NPC id unset");
			}
			else
			{
				IGameObject gameObject = NpcInteractionGuard.FindByBaseId(_dungeon.NpcDataId);
				if (gameObject == null)
				{
					_approach.Reset();
					_lastNpcNotFound = DateTime.Now;
					SetStatus(_dungeon.Name + " Del: NPC not found, waiting for load...");
				}
				else
				{
					IPlayerCharacter localPlayer = Service.LocalPlayer;
					if (localPlayer == null)
					{
						_approach.Reset();
						SetStatus(_dungeon.Name + " Del: waiting for player");
					}
					else
					{
						float value = NpcInteractionGuard.InteractionRange.Distance(localPlayer.Position, gameObject.Position);
						if (!NpcInteractionGuard.InteractionRange.HasArrived(localPlayer.Position, gameObject.Position))
						{
							OutsideApproachDecision approachDecision = _approach.Update(
								gameObject.Position,
								localPlayer.Position,
								NpcInteractionGuard.InteractionRange.Radius,
								Service.Condition[ConditionFlag.InCombat],
								localPlayer.IsDead,
								DutyState.IsClientTransitioning || (_ctx?.Duty.IsTransitioning ?? false),
								VNav.NavmeshReady(),
								DateTime.UtcNow,
								out string approachStatus);
							switch (approachDecision)
							{
							case OutsideApproachDecision.UseVNav:
								{
									NavigationState navigationState = _npcNavHelper?.Navigate(gameObject.Position, localPlayer.Position, NpcInteractionGuard.InteractionRange) ?? NavigationState.Failed;
									SetStatus((navigationState == NavigationState.StuckGiveUp || navigationState == NavigationState.Failed) ? $"{_dungeon.Name} Del: NPC navigation failed ({value:F1}m)" : $"{_dungeon.Name} Del: moving to NPC ({value:F1}m)");
									break;
								}
							case OutsideApproachDecision.WaitingForVNav:
								SetStatus(_dungeon.Name + " Del: waiting for navigation fallback (" + approachStatus + ")");
								break;
							case OutsideApproachDecision.MovingDirect:
								SetStatus(_dungeon.Name + " Del: native straight-line move (" + approachStatus + ")");
								break;
							case OutsideApproachDecision.Stopped:
							case OutsideApproachDecision.Failed:
								SetStatus(_dungeon.Name + " Del: approach stopped (" + approachStatus + ")");
								break;
							case OutsideApproachDecision.Arrived:
								_npcNavHelper?.Cancel();
								break;
							}
						}
						else
						{
							_approach.Reset();
							_npcNavHelper?.Cancel();
							if (!NpcInteractionGuard.TryInteract(_dungeon.NpcDataId, _dungeon.Name + " Del", out string status))
							{
								_lastNpcNotFound = DateTime.Now;
								SetStatus(status);
							}
							else
							{
								SetStatus(status);
								_postInteractUntil = DateTime.Now.Add(InteractionTiming.GetRetryInterval());
							}
						}
					}
				}
			}
		}
		bool IsOnCooldown(string key)
		{
			if (_cooldowns.TryGetValue(key, out var value))
			{
				return DateTime.Now < value;
			}
			return false;
		}
		void MarkPresence(string key, bool present)
		{
			if (present)
			{
				if (!_seenSince.ContainsKey(key))
				{
					_seenSince[key] = DateTime.Now;
				}
			}
			else if (_seenSince.ContainsKey(key))
			{
				_seenSince.Remove(key);
			}
		}
		bool SeenStable(string key, TimeSpan minStable)
		{
			if (_seenSince.TryGetValue(key, out var value))
			{
				return DateTime.Now - value >= minStable;
			}
			return false;
		}
		void SetCooldown(string key, TimeSpan duration)
		{
			_cooldowns[key] = DateTime.Now.Add(duration);
		}
		void SetStatus(string s)
		{
			if (_ctx != null)
			{
				_ctx.StatusLine = s;
				if (!string.Equals(_lastStatus, s, StringComparison.Ordinal) || (DateTime.Now - _lastLog).TotalSeconds >= 2.0)
				{
					_lastStatus = s;
					_lastLog = DateTime.Now;
					try
					{
						Service.Log.Info("[GenericDeleteSaveFlow] " + s);
					}
					catch
					{
					}
				}
			}
		}
		void UpdateNoWindow(bool hasAnyUiNow)
		{
			if (hasAnyUiNow)
			{
				_noWindowSince = DateTime.MinValue;
			}
			else if (_noWindowSince == DateTime.MinValue)
			{
				_noWindowSince = DateTime.Now;
			}
		}
	}

	public void Dispose()
	{
		_approach.Dispose();
		_npcNavHelper?.Cancel();
		_npcNavHelper = null;
		_ctx = null;
	}

	private void RefreshCloseNpcApproach()
	{
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		IGameObject? gameObject = _dungeon.NpcDataId == 0 ? null : NpcInteractionGuard.FindByBaseId(_dungeon.NpcDataId);
		if (localPlayer == null || gameObject == null)
		{
			_approach.Reset();
			return;
		}
		if (_approach.RefreshDirectMovement(gameObject.Position, localPlayer.Position, NpcInteractionGuard.InteractionRange.Radius))
		{
			_npcNavHelper?.Cancel();
		}
	}
}
