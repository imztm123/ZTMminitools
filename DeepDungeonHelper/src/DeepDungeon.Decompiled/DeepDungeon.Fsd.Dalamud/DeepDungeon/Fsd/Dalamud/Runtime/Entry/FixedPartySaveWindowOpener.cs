#nullable enable
using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Dalamud.moveHelper;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

/// <summary>
/// Shared three-layer save-list opener for fixed-party deletion. It reuses the
/// existing entrance approach primitives (OutsideApproachController,
/// NpcInteractionGuard, NavigationHelper) and the same Talk fire(0) dialog
/// advancement used by LeaveDutyFlow. No new interaction path is introduced.
/// </summary>
internal sealed partial class FixedPartySaveWindowOpener : IDisposable
{
	private readonly OutsideApproachController _approach = new();
	private NavigationHelper? _navigation;
	private DateTime _nextOperationUtc = DateTime.MinValue;
	private DateTime _waitStartedUtc = default;

	public unsafe bool TryReadSlots(RunContext context, DungeonData dungeon, out IReadOnlyList<SaveSlotSnapshot> slots, out string status, out bool timedOut)
	{
		slots = Array.Empty<SaveSlotSnapshot>();
		timedOut = false;
		DateTime now = DateTime.UtcNow;
		if (_waitStartedUtc == default) _waitStartedUtc = now;
		if (FixedPartyManualDeletePolicy.IsOpenTimedOut(now, _waitStartedUtc))
		{
			timedOut = true;
			status = "等待存档列表超时，拒绝自动删除，请手动处理。";
			CloseOpenedWindows();
			return false;
		}
		bool saveOpen = DeepDungeonUi.TryGetAddon("DeepDungeonSaveData", out AtkUnitBase* saveAddon);
		bool deleteListOpen = saveOpen && DeepDungeonUi.IsSaveListForDeletion(saveAddon);
		bool menuOpen = DeepDungeonUi.TryGetAddon("DeepDungeonMenu", out _);
		bool talkOpen = DeepDungeonUi.TryGetTalk(out AtkUnitBase* talkAddon);
		if (saveOpen && !deleteListOpen)
		{
			status = "发现非删除模式的存档窗，节流关闭后重新走入口交互。";
			if (FixedPartyManualDeletePolicy.ShouldAttemptOpen(now, _nextOperationUtc))
			{
				DeepDungeonUi.TryCloseAddon("DeepDungeonSaveData");
				_nextOperationUtc = now.AddSeconds(FixedPartyManualDeletePolicy.OpenRetrySeconds);
			}
			return false;
		}
		FixedPartySaveWindowAction action = FixedPartySaveWindowPolicy.Decide(deleteListOpen, menuOpen, talkOpen);
		if (action == FixedPartySaveWindowAction.UseOpenDeleteList)
		{
			if (DeepDungeonUi.TryReadSaveSlots(out slots, out string error,dungeon.DutyDungeonId,true))
			{
				_nextOperationUtc = DateTime.MinValue;
				_waitStartedUtc = default;
				status = "已读取删除模式存档列表。";
				return true;
			}
			status = "等待删除模式存档列表渲染：" + error;
			return false;
		}
		status = action switch
		{
			FixedPartySaveWindowAction.OpenFromMenu => "从 DeepDungeonMenu 打开删除存档列表",
			FixedPartySaveWindowAction.AdvanceTalk => "推进入口 NPC 对话",
			_ => "靠近并交互入口 NPC 打开 DeepDungeonMenu"
		};
		if (!FixedPartyManualDeletePolicy.ShouldAttemptOpen(now, _nextOperationUtc))
		{
			return false;
		}
		_nextOperationUtc = now.AddSeconds(FixedPartyManualDeletePolicy.OpenRetrySeconds);
		switch (action)
		{
			case FixedPartySaveWindowAction.OpenFromMenu:
				bool opened = DeepDungeonUi.OpenDeleteSaveViaAgent(dungeon.DutyDungeonId);
				Service.Log.Info($"[FixedParty] save-window open-from-menu attempted={opened}");
				break;
			case FixedPartySaveWindowAction.AdvanceTalk:
				bool fired = DeepDungeonUi.Fire(talkAddon, 0);
				Service.Log.Info($"[FixedParty] save-window advance-talk fired={fired}");
				break;
			default:
				ApproachAndInteract(context, dungeon, now);
				break;
		}
		return false;
	}

	private ulong ApproachAndInteract(RunContext context, DungeonData dungeon, DateTime now, bool memberCheck = false)
	{
		IGameObject? npc = dungeon.NpcDataId == 0 ? null : NpcInteractionGuard.FindByBaseId(dungeon.NpcDataId);
		IPlayerCharacter? local = Service.LocalPlayer;
        if (!memberCheck && !context.Duty.IsInDuty && !context.EntryReadyForDuty &&
            (npc == null || local == null || !EntranceRoute.Near(local.Position,npc.Position)) &&
            context.Entrance.RecheckApproach())
        {
            _approach.Reset();
            _waitStartedUtc=default;
            return 0;
        }
		if (npc == null || local == null)
		{
			_approach.Reset();
			Service.Log.Info("[FixedParty] save-window waiting for entry NPC/player");
			return 0;
		}
		if (memberCheck && (!EntranceRoute.TryGet(dungeon.DutyDungeonId, out var route) ||
			!route.MatchesNpc(npc.BaseId, npc.Position))) return 0;
		_navigation ??= new NavigationHelper(context.Navigator);
		if (!NpcInteractionGuard.InteractionRange.HasArrived(local.Position, npc.Position))
		{
			OutsideApproachDecision decision = _approach.Update(npc.Position, local.Position, NpcInteractionGuard.InteractionRange.Radius,
				Service.Condition[ConditionFlag.InCombat], local.IsDead,
				DutyState.IsClientTransitioning || context.Duty.IsTransitioning, VNav.NavmeshReady(), now, out string approachStatus);
			switch (decision)
			{
				case OutsideApproachDecision.UseVNav:
					_navigation.Navigate(npc.Position, local.Position, NpcInteractionGuard.InteractionRange);
					break;
				case OutsideApproachDecision.Stopped:
				case OutsideApproachDecision.Failed:
					Service.Log.Info("[FixedParty] save-window approach stopped: " + approachStatus);
					break;
			}
			return 0;
		}
		_navigation.Cancel();
		if (!context.EntryView.Prepare(context,npc,dungeon.NpcDataId,dungeon.TerritoryIdOutside,
            memberCheck ? "party-check" : "party-reset")) return 0;
        var interacted=npc.GameObjectId;
        if (!NpcInteractionGuard.TryEnter(dungeon.NpcDataId,interacted,out string interactStatus,out _))
		{
			Service.Log.Info("[FixedParty] save-window NPC interaction failed: " + interactStatus);
            return 0;
		}
		return interacted;
	}

	public void CloseOpenedWindows()
	{
		try
		{
			DeepDungeonUi.TryCloseAddon("DeepDungeonSaveData");
			DeepDungeonUi.TryCloseAddon("DeepDungeonMenu");
			DeepDungeonUi.TryCloseAddon("Talk");
			DeepDungeonUi.TryCloseAddon("EventTalk");
		}
		catch
		{
		}
		_approach.Reset();
		_navigation?.Cancel();
		_nextOperationUtc = DateTime.UtcNow.AddSeconds(FixedPartyManualDeletePolicy.OpenRetrySeconds);
		_waitStartedUtc = default;
	}

	public void ResetInteraction()
	{
		_approach.Reset();
		_navigation?.Cancel();
		_nextOperationUtc = DateTime.MinValue;
		_waitStartedUtc = default;
	}

	public void Dispose()
	{
		_approach.Dispose();
		_navigation?.Cancel();
		_navigation = null;
	}
}
