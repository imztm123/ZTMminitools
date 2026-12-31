#nullable enable
using System;
using Dalamud.Game.ClientState.Conditions;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.moveHelper;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OmenTools.Extensions;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

// Owned by one RunContext. Nothing is restored from disk or shared across attempts.
internal sealed partial class GripExchangeController : IDisposable
{
	private enum Phase { Idle, Baseline, Approach, Menu, Confirm, Receipt, Closing, WaitClear, Return, Done }
	private Phase _phase;
	private readonly OutsideApproachController _approach = new();
	private NavigationHelper? _nav;
	private static bool EnglishDialogue => Service.DataManager.Language == global::Dalamud.Game.ClientLanguage.English;
	private GripVendor _vendor;
    private GripMenuIdentity? _identity;
    private long _nextMenuTrace, _nextWaitTrace;
    private (int Count, int Index, bool Disabled, bool Owner, bool CanClose)? _menuObservation;
    private uint _resolvedVendorItem;
	private GripBatch? _batch;
	private uint _dungeon;
	private ulong _character;
	private ulong _npc;
    private long _since, _targetLost, _stableAt, _logAt;
    private int _retries;
    private readonly GripDialogCleanup _cleanup = new();
    private string? _vendorSpeaker;
    private ulong _interactedNpc;
    private bool _receivedEarly;
    private int _sampleFloor;
    private Phase? _failedAt;
    private GripDialogLayer _lastLayer;
    private ushort _promptId;
    private string? _prompt;
    private bool _promptValid;
    private static readonly NavigationRange ApproachRange = new(4.9f, NavigationDistanceMetric.Spatial);
    internal int Cost => _vendor.AetherpoolCost;
    private string GripName => L10n.English ? _vendor.ItemId switch
    {
        23165 => "Aetherpool Grip", 23166 => "Empyrean Aetherpool Grip",
        38943 => "Orthos Aetherpool Grip", _ => "Illumed Aetherpool Grip"
    } : L10n.Chinese(GripVendor.For(_dungeon)?.Name ?? _vendor.Name);
	private readonly GripCountSample _stock = new();
	private int _initialReserve;
	private long _nextRead, _deadline, _nextAction, _sampleTime;
	private bool _enabledAtSample;
    private RunContext? _owner;
    partial void ResolveClientGrip();
    partial void ResolveMenuIndex(string[] labels,ref int index);
    partial void VerifyClientPrompt(string prompt,ref bool valid);
    partial void ObserveGripBudget(RunContext context,GripLevels levels);

    private int MenuIndex(string[] labels)
    {
        int index=_vendor.FindMenuIndex(labels, EnglishDialogue);
        ResolveMenuIndex(labels,ref index);
        return index;
    }

    internal void BeginAttempt()
    {
        if (Active) return; // Never clear an outstanding receipt to restart the same trade.
        _phase = Phase.Idle;
        _batch = null;
        _prompt = null;
        _promptValid = false;
        _npc = _interactedNpc = 0;
        _since = _targetLost = _stableAt = _nextAction = _logAt = 0;
        _retries = 0;
        _vendorSpeaker = null;
        _nextMenuTrace = _nextWaitTrace = 0;
        _menuObservation = null;
        _receivedEarly = false;
        _sampleFloor = 0;
        _failedAt = null;
        _lastLayer = GripDialogLayer.None;
        _cleanup.Reset();
        _stock.Reset();
        _owner = null;
        _sample = null;
        _sampleTime = _nextRead = 0;
        _enabledAtSample = false;
    }
	private GripLevels? _sample;
	internal GripLevels? Levels => _batch?.Levels ?? _sample;
	internal int Received => _batch?.Received ?? 0;
	internal int Available(int reserve) => _batch?.Remaining(reserve) ?? _sample?.Available(reserve, Cost) ?? 0;
	internal bool Active => _phase is not (Phase.Idle or Phase.Done);

	internal unsafe void Capture(RunContext ctx)
	{
		if (_phase != Phase.Idle || !ctx.Configuration.AutoExchangeGrips || !ctx.EntryReadyForDuty || !ctx.Duty.IsInDuty || ctx.Duty.IsTransitioning
			|| ctx.Duty.StateReadFailed || ctx.FarmingPlan is not { } plan || plan.DungeonId != ctx.Duty.DungeonId) return;
		long now = Environment.TickCount64;
		if (now < _nextRead) return;
		_nextRead = now + 400;
		var framework = EventFramework.Instance();
		if (framework == null || GripVendor.For(plan.DungeonId) is not { } vendor) return;
		var dd = framework->GetInstanceContentDeepDungeon();
		if (dd == null || dd->DeepDungeonId != plan.DungeonId || dd->Floor == 0) return;
		var levels = new GripLevels(dd->WeaponLevel, dd->ArmorLevel);
        ObserveGripBudget(ctx,levels);
		if (!levels.Valid || Service.PlayerState.ContentId == 0) return;
		if (_resolvedVendorItem != vendor.ItemId)
        {
            _resolvedVendorItem = vendor.ItemId;
            _vendor = vendor;
            if (!EnglishDialogue)
            {
                try
                {
                    string? localName = Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>()
                        .GetRowOrDefault(vendor.ItemId)?.Name.ToString();
                    if (!string.IsNullOrWhiteSpace(localName)) _vendor = vendor with { Name = localName };
                }
                catch (Exception ex)
                {
                    Service.Log.Warning($"[Grip] Item {vendor.ItemId} unavailable ({ex.GetType().Name}), exact fallback dialogue required");
                }
            }
            ResolveClientGrip();
            _identity=GripMenuIdentity.Load(vendor.ItemId);
        }
		_dungeon = plan.DungeonId;
		_character = Service.PlayerState.ContentId;
		_owner = ctx;
        _sample = levels;
		_sampleFloor = dd->Floor;
		_sampleTime = now;
		_enabledAtSample = levels.Available(ctx.Configuration.GripReserve, Cost) > 0;
	}

	private unsafe bool ReadCount(out int count)
	{
		count = 0;
		var inventory = InventoryManager.Instance();
		if (inventory == null) return false;
		for (int i = 0; i < 4; ++i)
		{
			var bag = inventory->GetInventoryContainer((InventoryType)((int)InventoryType.Inventory1 + i));
			if (bag == null || !bag->IsLoaded) return false;
		}
		return DeepDungeonLootTracker.TryGetItemCount(_vendor.ItemId, out count, out _) && count >= 0;
	}

    // Never hand a live unknown prompt to the entry or save controllers.
    // Skipping a purchase does not invalidate a completed floorset.
	internal bool Update(RunContext ctx, DungeonData dungeon)
	{
		try { return Tick(ctx, dungeon); }
		catch (Exception ex)
		{
            long now=Environment.TickCount64;
            if (_phase==Phase.WaitClear)
            {
                _nextAction=now+1000;
                if (now>=_nextWaitTrace)
                {
                    _nextWaitTrace=now+5000;
                    ctx.RecordDiagnostic?.Invoke("grip-wait-error",new {error=ex.GetType().Name,Received});
                }
                return false;
            }
            Service.Log.Error(ex, "[Grip] skipping optional exchange");
            ctx.RecordDiagnostic?.Invoke("grip-exception", new {phase=_phase.ToString(),error=ex.GetType().Name,Received});
            return WaitClear(ctx,now);
		}
	}

	private unsafe bool Tick(RunContext ctx, DungeonData dungeon)
	{
		var settings = ctx.Configuration;
		long now = Environment.TickCount64;
		int reserve = settings.GripReserve;
		if (_phase == Phase.Done) return true;
		if (_phase == Phase.Idle)
		{
			if (!settings.AutoExchangeGrips) return true;
            var levels = _sample.GetValueOrDefault();
            long age = now - _sampleTime;
            bool sameAttempt = ReferenceEquals(_owner, ctx) && ctx.FarmingPlan?.DungeonId == _dungeon;
            ulong character = Service.PlayerState.ContentId;
            bool canStart = _enabledAtSample && levels.CanStart(reserve, _dungeon, dungeon.DungeonId,
                age, sameAttempt, _character, character) && !ctx.AttemptAborted && !ctx.DutyFailureObserved && !ctx.StatusIsError;
            ctx.RecordDiagnostic?.Invoke("grip-settlement", new { sampleAgeMs = _sample.HasValue ? age : -1,
                enabledAtSample = _enabledAtSample, levels.Weapon, levels.Armor, reserve, sameAttempt,
                dungeonMatch = _dungeon == dungeon.DungeonId, characterMatch = character == _character,
                ctx.AttemptAborted, ctx.DutyFailureObserved, ctx.StatusIsError, canStart });
#if DDH_TW
            TwTrace.Emit("tw-grip-flow",new { stage="budget",area=_dungeon,canStart,
                _enabledAtSample,sameAttempt,reserve,levels.Weapon,levels.Armor,ctx.DutyFailureObserved,
                sampleAgeMs=_sample.HasValue?age:-1,emergency=ctx.FarmingPlan?.EmergencyTakeover==true });
#endif
            if (!canStart)
            {
                Service.Log.Info($"[Grip] skipped sampleAgeMs={age} enabledAtSample={_enabledAtSample} levels={_sample} reserve={reserve} sameAttempt={sameAttempt} dungeonMatch={_dungeon == dungeon.DungeonId} characterMatch={character == _character} canStart=false");
                _phase = Phase.Done;
                return true;
            }
			// The in-duty sample determines only the budget. Inventory may still
			// be synchronizing during the transition to the entrance.
			_initialReserve = reserve;
			Service.Log.Info($"[Grip] dungeon={_dungeon} weapon={levels.Weapon} armor={levels.Armor} reserve={reserve} available={levels.Available(reserve, Cost)}");
			Go(Phase.Baseline, now, 12000, 600);
		}

        if (ctx.Token.IsCancellationRequested || ctx.Duty.IsInDuty ||
            (_character!=0 && Service.PlayerState.ContentId!=0 && Service.PlayerState.ContentId!=_character))
            return Fail(ctx, L10n.Text("角色或副本状态已变更", "Character or duty changed."));
        if (now < _nextAction) return false;
        if (ctx.Duty.IsTransitioning || DutyState.IsClientTransitioning || Service.PlayerState.ContentId==0 ||
            Service.LocalPlayer is not { IsDead:false } player || Service.Condition[ConditionFlag.InCombat] ||
            DeepDungeonUi.IsAddonVisible("ContentsFinderConfirm"))
            return WaitClear(ctx,now);
        bool prompt = DeepDungeonUi.TryGetVisibleAddon("SelectYesno", out var yes);
        bool menu = EntryUiReader.TryGetActiveAddon("SelectString", out var choices);
        bool talk = DeepDungeonUi.TryGetVisibleAddon("Talk", out var dialog);
        bool eventTalk = DeepDungeonUi.TryGetVisibleAddon("EventTalk", out var eventDialog);
        bool foreign = DeepDungeonUi.IsAddonVisible("DeepDungeonSaveData") || DeepDungeonUi.IsAddonVisible("DeepDungeonMenu");
        var layer = GripDialogCleanup.Top(prompt, menu, talk, eventTalk, foreign, Service.Condition[ConditionFlag.OccupiedInQuestEvent]);
        _lastLayer = layer;
        bool busy = layer != GripDialogLayer.None;
        AtkUnitBase* active = prompt ? yes : menu ? choices : talk ? dialog : eventDialog;

#if DDH_TW
        if (_phase==Phase.Confirm)
        {
            if (!prompt || foreign)
            {
                _twConsent.Lost();
                TraceDialog(foreign?"foreign-window":"waiting-prompt");
            }
        }
#endif
        if (_phase == Phase.WaitClear)
        {
            _nextAction=now+250;
            if (ResumeWhenClear(ctx,now,layer)) return false;
            // A slow menu may become readable only after the initial close
            // window. Retain the original per-layer budget, never send Yes.
            if (layer==GripDialogLayer.Menu && _cleanup.MenuAttempts<3 && IsCurrentVendor())
                TryDismiss(ctx,now,layer,active);
            if (now>=_nextWaitTrace)
            {
                _nextWaitTrace=now+5000;
                ctx.RecordDiagnostic?.Invoke("grip-wait-clear",new {layer=layer.ToString(),prompt,menu,talk,eventTalk,foreign,waitMs=now-_since});
            }
            return false;
        }
        if (_phase == Phase.Closing)
        {
            switch (_cleanup.Poll(now, _deadline, layer))
            {
                case GripCleanupStep.Return:
                    Go(Phase.Return, now, 25000);
                    break;
                case GripCleanupStep.Fail:
                    ctx.RecordDiagnostic?.Invoke("grip-close-timeout", new { layer=layer.ToString(), prompt, menu, talk, eventTalk,
                        foreign, interacted=_vendorSpeaker != null, hasSpeaker=!string.IsNullOrEmpty(_vendorSpeaker),
                        _cleanup.PromptAttempts, _cleanup.MenuAttempts, _cleanup.TalkAttempts, Received });
                    return WaitClear(ctx,now);
                case GripCleanupStep.Inspect:
                    TryDismiss(ctx, now, layer, active);
                    break;
            }
            return false;
        }
        if ((_phase is Phase.Return or Phase.Approach) && _vendorSpeaker != null)
        {
            var step = _cleanup.PollHandoff(now, _since, _deadline, layer);
            if (step is GripCleanupStep.Wait or GripCleanupStep.Inspect)
            {
                StopMovement();
                _stableAt = 0;
                if (step == GripCleanupStep.Inspect)
                {
                    // A vendor in dialogue may no longer be targetable. A new
                    // object with the same base ID does not inherit ownership.
                    var vendor = Service.GameObjects.SearchById(_interactedNpc);
                    if (vendor != null && GripRecovery.SameVendor(_interactedNpc, vendor.GameObjectId,
                        _vendor.NpcId, vendor.BaseId, NpcInteractionGuard.InteractionRange.Distance(player.Position, vendor.Position),
                        _vendorSpeaker, PtEntryText.Normalize(vendor.Name.TextValue)))
                        TryDismiss(ctx, now, layer, active);
                }
                return false;
            }
            // Fail is handled by the original phase timeout below.
        }
        if (now >= _deadline)
        {
            if (_phase == Phase.Return)
            {
                if (busy) return WaitClear(ctx,now);
                StopMovement();
                Go(Phase.Done, now, 0);
                return true;
            }
            if (_phase == Phase.Receipt)
                ctx.RecordDiagnostic?.Invoke("grip-receipt-timeout", new { _vendor.ItemId, Received });
            return Skip(ctx, now, busy, L10n.Text("等待超时", "Timed out"));
        }
		if (_phase == Phase.Return)
		{
			ctx.StatusLine = L10n.Text($"已核实兑换 {Received} 个{GripName}，返回入口", $"Verified {Received} × {GripName}. Returning to entrance.");
			if (busy) { StopMovement(); return false; }
            var entrance = NpcInteractionGuard.FindByBaseId(dungeon.NpcDataId);
            if (entrance == null) { StopMovement(); return false; }
            if (!Arrive(ctx, dungeon.NpcDataId, entrance)) return ctx.StatusIsError;
            // The run may stop here. Let the next admission own selection and turning.
            float meters = NpcInteractionGuard.InteractionRange.Distance(player.Position, entrance.Position);
            ctx.RecordDiagnostic?.Invoke("grip-return", new {
                area = _dungeon, Received, vendor = _vendor.NpcId, entrance = dungeon.NpcDataId,
                selectedBaseId = Service.TargetManager.Target?.BaseId,
                distance = float.IsFinite(meters) ? meters : (float?)null,
                onScreen = NpcViewTarget.OnScreen(entrance.Position),
                facingErrorDegrees = EntranceNpcRetry.Angle(player.Position, entrance.Position, player.Rotation)
            });
			Go(Phase.Done, now, 0);
			return true;
		}
		if (!ReadCount(out int count)) { _stock.Reset(); return false; }
		if (_phase == Phase.Baseline)
		{
			ctx.StatusLine = L10n.Text("核对出本后的聚魔柄库存", "Checking grip inventory after duty.");
			if (busy) { _stock.Reset(); return false; }
			if (!_stock.Stable(count, now)) return false;
			_batch = new GripBatch(_sample!.Value, _initialReserve, count, Cost);
			Service.Log.Info($"[Grip] item={_vendor.ItemId} baseline={count}");
			ctx.RecordDiagnostic?.Invoke("grip-baseline", new { _vendor.ItemId, count, _batch.Levels, reserve, cost=Cost });
			Go(Phase.Approach, now, 25000);
		}
        // A vendor may become untargetable once its menu opens. Resolve the
        // object we actually interacted with, never a replacement of the same type.
        var npc = busy && _interactedNpc!=0 ? Service.GameObjects.SearchById(_interactedNpc)
            : NpcInteractionGuard.FindByBaseId(_vendor.NpcId);
        float? distance = npc == null ? null : NpcInteractionGuard.InteractionRange.Distance(player.Position, npc.Position);
        bool inRange = GripRecovery.InRange(_vendor.NpcId, npc?.BaseId, distance);
        if (busy && _phase is (Phase.Menu or Phase.Confirm)) inRange &= IsCurrentVendor();
        if (now >= _logAt || (npc != null && npc.GameObjectId != _npc))
        {
            var selected = Service.TargetManager.Target;
            ctx.RecordDiagnostic?.Invoke("grip-target-check", new { phase=_phase.ToString(), expectedNpcBaseId=_vendor.NpcId,
                npcId=_npc, resolvedId=npc?.GameObjectId, targetId=selected?.GameObjectId, targetBaseId=selected?.BaseId,
                targetNull=selected==null, targetable=npc?.IsTargetable, distance, inRange, menu, prompt, talk, eventTalk });
            _logAt = now + 1000;
        }
        if (npc != null && _npc != npc.GameObjectId) { _npc=npc.GameObjectId; _stableAt=0; }
		var batch = _batch!;
		if (count != batch.ExpectedCount && !_stock.Stable(count, now)) return false;
		if (count == batch.ExpectedCount) _stock.Reset();
		// Confirm is reached only after verifying the NPC and exact crafting option.
		// Accept a stable +1 without sending Yes if that dialogue has already closed.
		bool closedBeforeConfirm = _phase == Phase.Confirm && !busy;
		var receipt = batch.ObserveCount(count, closedBeforeConfirm);
#if DDH_TW
        if (receipt!=GripReceipt.Waiting)
            TwTrace.Emit("tw-grip-flow",new { stage="receipt",area=_dungeon,_vendor.ItemId,
                count,expected=batch.ExpectedCount,batch.Received,batch.Pending,closedBeforeConfirm,
                result=receipt.ToString() });
#endif
        if (receipt != GripReceipt.Waiting)
            ctx.RecordDiagnostic?.Invoke("grip-balance", new { _vendor.ItemId, cost=Cost, count, batch.Received, batch.Pending, rawText=_prompt, validated=_promptValid, receipt=receipt.ToString() });
		if (receipt == GripReceipt.Unexpected)
		{
			// Never confirm another purchase with an unverified balance. Return
			// only after the vendor has closed every dialogue.
			if (busy) return Skip(ctx, now, busy, L10n.Text("库存变化异常", "Unexpected inventory change."));
			Service.Log.Warning($"[Grip] skip remaining phase={_phase} expected={batch.ExpectedCount} actual={count} received={batch.Received}");
			ctx.RecordDiagnostic?.Invoke("grip-unexpected-count", new { phase = _phase.ToString(), _vendor.ItemId, expected = batch.ExpectedCount, count, batch.Received, batch.Pending });
			Go(Phase.Return, now, 25000);
			return false;
		}
		if (closedBeforeConfirm && receipt == GripReceipt.Received)
        {
            // A stable +1 is final, even when the prompt closed before DDH
            // could see it. Do not select the recipe again during cleanup.
            _receivedEarly = true;
            Go(Phase.Receipt, now, 15000);
        }
        if (_phase == Phase.Receipt)
		{
			ctx.StatusLine = L10n.Text($"核对{GripName}到账，已兑换 {batch.Received} 个", $"Checking receipt of {GripName}. Verified: {batch.Received}");
            var step = _cleanup.PollReceipt(now, _deadline, layer, batch.Pending);
            if (step == GripCleanupStep.Inspect && GripDialogCleanup.CanDismissDuringReceipt(layer, batch.Pending))
                TryDismiss(ctx, now, layer, active);
            if (step != GripCleanupStep.Return || batch.Pending) return false;
			ctx.RecordDiagnostic?.Invoke("grip-verified", new { _vendor.ItemId, count, batch.Received, batch.Levels, closedBeforeConfirm = _receivedEarly, remaining = batch.Remaining(reserve) });
			Service.Log.Info($"[Grip] verified item={_vendor.ItemId} count={count} exchanged={batch.Received} remaining={batch.Remaining(reserve)}");
			Go(settings.AutoExchangeGrips && batch.Remaining(reserve) > 0 ? Phase.Approach : Phase.Return, now, 25000, 550);
			return false;
		}
		// An early close can also clear the NPC target before the inventory refresh.
		// Only observe here. Never repeat the purchase or relax the prompt checks.
		if (_phase == Phase.Confirm && !prompt && !talk && !eventTalk) return false;
        if (foreign)
        {
            if (_phase == Phase.Approach) { StopMovement(); _stableAt = 0; }
            return false;
        }
        if (_phase == Phase.Confirm && prompt)
        {
#if DDH_TW
            if (!TryReadGripBody(yes,out var text))
            {
                TraceDialog("unreadable-prompt");
                return false;
            }
#else
            if (!DeepDungeonUi.TryGetConfirmationPromptText(yes, out var text, out _, plainText:true) || string.IsNullOrWhiteSpace(text)) return false;
#endif
            if (_prompt != text || _promptId != yes->Id)
            {
                _promptId = yes->Id;
                _prompt = text;
                _promptValid = _vendor.MatchesPrompt(text, EnglishDialogue);
                VerifyClientPrompt(text,ref _promptValid);
                ctx.RecordDiagnostic?.Invoke(_promptValid ? "grip-confirm-seen" : "grip-confirm-mismatch",
                    new { rawText=text, normalizedText=GripVendor.Normalize(text), expected=_vendor.ExpectedPrompt(EnglishDialogue),
                        EnglishDialogue, _vendor.ItemId, _vendor.Name, expectedCost=Cost, count, batch.Received, valid=_promptValid });
            }
            if (!_promptValid) return Skip(ctx, now, busy, L10n.Text("确认框物品或强化消耗不符", "Item or aetherpool cost mismatch."));
        }
		if (!settings.AutoExchangeGrips || batch.Remaining(reserve) == 0)
		{
			if (_phase != Phase.Approach || busy) return Skip(ctx,now,busy,L10n.Text("已取消兑换","Exchange cancelled"));
			Go(Phase.Return, now, 25000);
			return false;
		}
		var inventory = InventoryManager.Instance();
		if (inventory == null) return false;
		if (!GripBatch.HasBagSpace(count, inventory->GetEmptySlotsInBag()))
		{
			if (_phase != Phase.Approach) return Skip(ctx,now,busy,L10n.Text("背包已满","Inventory full"));
			Service.Log.Warning("[Grip] 背包已满，跳过剩余兑换");
			Go(Phase.Return, now, 25000);
			return false;
		}

		ctx.StatusLine = L10n.Text($"兑换{GripName}，已兑换 {batch.Received} 个，还可兑换 {batch.Remaining(reserve)} 个",
            $"Exchanging {GripName}. Verified: {batch.Received}, remaining: {batch.Remaining(reserve)}");
        if (_phase == Phase.Approach)
        {
            if (busy || npc == null) { StopMovement(); _stableAt=0; return false; }
            if (!Arrive(ctx, _vendor.NpcId, npc)) { _stableAt = 0; return false; }
            if (_stableAt == 0)
            {
                _stableAt = now;
                ctx.EntryView.Aim(npc.GameObjectId, _vendor.NpcId, dungeon.TerritoryIdOutside, now);
            }
            if (now - _stableAt < 350 ||
                (now - _stableAt < NpcViewTarget.TurnBudget && NpcViewTarget.OnScreen(npc.Position) == false)) return false;
            string speaker = PtEntryText.Normalize(npc.Name.TextValue);
            if (NpcInteractionGuard.TryInteract(_vendor.NpcId, "Grip", out _, out var interacted, _npc))
            {
                _npc = _interactedNpc = interacted;
                _vendorSpeaker = speaker;
                Go(Phase.Menu, now, 12000, 400);
            }
            else _nextAction = now + 400;
            return false;
        }

        if (_phase == Phase.Menu && prompt)
            return Skip(ctx, now, busy, L10n.Text("出现非预期确认框", "Unexpected confirmation."));
        if (!inRange || (_phase == Phase.Menu && !busy))
        {
            if (_targetLost == 0) _targetLost = now;
            var step = GripRecovery.LostTarget(now - _targetLost, busy, _phase == Phase.Menu, _retries);
            if (step == GripRecovery.Step.Wait) return false;
            if (step == GripRecovery.Step.Reapproach)
            {
                _retries++;
                Go(Phase.Approach, now, 12000, 300);
                return false;
            }
            return Skip(ctx, now, busy, L10n.Text("未找到可交互的兑换 NPC", "Exchange NPC unavailable."));
        }
        _targetLost=0;
        if (layer is GripDialogLayer.Talk or GripDialogLayer.EventTalk)
        {
            if (IsVendorTalk(active))
            {
                _nextAction = now + 500;
                DeepDungeonUi.Fire(active, 0);
            }
            return false;
        }
		if (_phase == Phase.Menu && menu)
		{
			if (!EntryUiReader.TryReadMenu(choices, out var labels, out var list))
            {
                TwTrace.Emit("tw-grip",new {stage="menu-not-ready",_vendor.ItemId},"grip-menu","pending");
                if (now>=_nextMenuTrace)
                {
                    _nextMenuTrace=now+3000;
                    ctx.RecordDiagnostic?.Invoke("grip-menu-unreadable", new {_vendor.ItemId,_vendor.NpcId,
                        ready=choices!=null && choices->IsAddonAndNodesReady(), elapsed=now-_since});
                }
                return false;
            }
            int index=MenuIndex(labels);
            bool disabled=index>=0 && list->GetItemDisabledState(index);
            bool owner=IsCurrentVendor();
            ObserveMenu(ctx,now,labels,index,disabled,owner);
            if (!owner || index<0 || disabled)
                return Skip(ctx, now, busy, disabled
                    ? L10n.Text("制作选项不可用","The crafting option is disabled.")
                    : L10n.Text("无法唯一确认兑换选项或 NPC","Could not verify the vendor or crafting option."));
#if DDH_TW
            // Read before Fire, which may close the menu synchronously.
            _twMenuId=choices->Id;
            _twConsent=new();
            _twDialogState=null;
            _prompt=null;
            _promptValid=false;
#endif
			if (!DeepDungeonUi.Fire(choices, index)) return Skip(ctx, now, busy, L10n.Text("选择制作选项失败", "Could not select crafting option."));
			batch.RecordMenuSelection();
			Go(Phase.Confirm, now, 12000, 350);
			ctx.RecordDiagnostic?.Invoke("grip-menu-selected", new { _vendor.NpcId, _vendor.ItemId, count, batch.Received });
			return false;
		}
		if (_phase == Phase.Confirm && prompt)
		{
#if DDH_TW
            var consent=ReviewGrip(yes,batch,reserve,count,inRange,now);
            if (consent==TwConsentAction.Stop)
                return Skip(ctx,now,busy,L10n.Text("无法核实兑换确认窗口，未提交兑换", "Exchange dialog could not be verified. No confirmation sent."));
            if (consent!=TwConsentAction.Submit) return false;
#else
			var button = ((AddonSelectYesno*)yes)->YesButton;
			if (button == null || !button->IsEnabled) return false;
#endif
			if (!GripRecovery.Authorize(batch, reserve, count, _promptValid, inRange)) return Skip(ctx, now, busy, L10n.Text("底线或库存校验失败", "Reserve or inventory check failed."));
			Go(Phase.Receipt, now, 15000, 350);
			if (!DeepDungeonUi.Fire(yes, 0)) return Skip(ctx, now, busy, L10n.Text("确认结果未知，停止重试", "Confirmation uncertain. No retry."));
#if DDH_TW
            TraceGrip("confirm-sent");
#endif
			ctx.RecordDiagnostic?.Invoke("grip-confirm-sent", new { _vendor.ItemId, count, batch.Received, rawText=_prompt, expectedCost=Cost, validated=_promptValid });
		}
		return false;
	}

    private unsafe bool IsVendorTalk(AtkUnitBase* addon)
    {
        if (string.IsNullOrEmpty(_vendorSpeaker) || addon == null || !addon->IsAddonAndNodesReady()) return false;
        for (int i = 0; i < Math.Min(96, (int)addon->AtkValuesCount); ++i)
            if (GripDialogCleanup.MatchesSpeaker(_vendorSpeaker, EntryUiReader.StringAt(addon, i)))
                return true;
        return false;
    }

    private bool IsCurrentVendor()
    {
        if (_interactedNpc==0 || Service.LocalPlayer is not { } player ||
            Service.TargetManager.Target is { } selected && selected.GameObjectId!=_interactedNpc) return false;
        var vendor=Service.GameObjects.SearchById(_interactedNpc);
        return vendor is { Address:not 0 } && GripRecovery.SameVendor(_interactedNpc,vendor.GameObjectId,
            _vendor.NpcId,vendor.BaseId,NpcInteractionGuard.InteractionRange.Distance(player.Position,vendor.Position),
            _vendorSpeaker,PtEntryText.Normalize(vendor.Name.TextValue));
    }

    private bool ObserveMenu(RunContext ctx,long now,string[] labels,int index,bool disabled,bool owner)
    {
        bool close = GripMenuIdentity.MayClose(owner,index,labels,_identity);
        var key=(labels.Length,index,disabled,owner,close);
        if (_menuObservation!=key || now>=_nextMenuTrace)
        {
            _menuObservation=key;
            _nextMenuTrace=now+3000;
            ctx.RecordDiagnostic?.Invoke("grip-menu-check",new {
                phase=_phase.ToString(),_vendor.NpcId,_vendor.ItemId,choices=labels.Length,
                hint=_vendor.MenuIndex,index,disabled,owner,close,localized=_identity!=null,
                language=Service.DataManager.Language.ToString()
            });
        }
        return close;
    }

    private unsafe void TryDismiss(RunContext ctx, long now, GripDialogLayer layer, AtkUnitBase* active)
    {
        // Only an actual interaction grants ownership. Do not close by name:
        // SelectString can have multiple instances and only one was checked.
        if (_vendorSpeaker == null || active == null || !active->IsAddonAndNodesReady()) return;
        switch (layer)
        {
            case GripDialogLayer.Prompt:
                if (_phase != Phase.Closing ||
#if DDH_TW
                    !TryReadGripBody(active, out var current) ||
#else
                    !DeepDungeonUi.TryGetConfirmationPromptText(active, out var current, out _, plainText:true) ||
#endif
                    !GripDialogCleanup.CanDecline(_vendor, EnglishDialogue, _promptId, _prompt, active->Id, current) &&
                    !(TwTrace.Enabled && _promptValid && active->Id==_promptId && current==_prompt)) return;
                var no = ((AddonSelectYesno*)active)->NoButton;
                if (no == null || !no->IsEnabled) return;
                break;
            case GripDialogLayer.Menu:
                if (!EntryUiReader.TryReadMenu(active, out var labels, out var list)) return;
                int index=MenuIndex(labels);
                if (!ObserveMenu(ctx,now,labels,index,index>=0 && list->GetItemDisabledState(index),IsCurrentVendor())) return;
                break;
            case GripDialogLayer.Talk:
            case GripDialogLayer.EventTalk:
                if (!IsVendorTalk(active)) return;
                break;
            default:
                return;
        }
        if (!_cleanup.TryDispatch(layer, now, out int attempt)) return;
        bool sent;
        switch (layer)
        {
            case GripDialogLayer.Prompt:
                sent = DeepDungeonUi.Fire(active, 1); // No
                break;
            case GripDialogLayer.Menu:
                if (attempt==1) { active->FireCloseCallback(); sent=true; }
                else sent=active->Close(fireCallback:true);
                break;
            case GripDialogLayer.Talk:
            case GripDialogLayer.EventTalk:
                sent = DeepDungeonUi.Fire(active, 0); // Next line
                break;
            default:
                return;
        }
        ctx.RecordDiagnostic?.Invoke("grip-dialog-dismiss", new { phase=_phase.ToString(), layer=layer.ToString(), attempt, sent, Received });
    }

	private bool Arrive(RunContext ctx, uint npcId, global::Dalamud.Game.ClientState.Objects.Types.IGameObject? resolved = null)
	{
		var target = resolved ?? NpcInteractionGuard.FindByBaseId(npcId);
		var player = Service.LocalPlayer;
		if (target == null || player == null || !target.IsTargetable)
		{
			StopMovement();
			return false;
		}
		_nav ??= new NavigationHelper(ctx.Navigator);
		var range = ApproachRange;
		var decision = _approach.Update(target.Position, player.Position, range.Radius, false, false, false,
			VNav.NavmeshReady(), DateTime.UtcNow, out var reason);
		switch (decision)
		{
			case OutsideApproachDecision.Arrived:
				StopMovement();
				return true;
			case OutsideApproachDecision.UseVNav:
				_nav.Navigate(target.Position, player.Position, range);
				break;
			case OutsideApproachDecision.Stopped:
			case OutsideApproachDecision.Failed:
				StopMovement();
                Service.Log.Warning("[Grip] " + reason);
                if (_phase == Phase.Approach && _retries++ >= 2) Skip(ctx, Environment.TickCount64, false, L10n.Text("未能接近兑换 NPC", "Could not approach exchange NPC."));
                else _nextAction = Environment.TickCount64 + 1000;
				break;
		}
		return false;
	}

    internal bool ResumeWhenClear(RunContext ctx,long now,GripDialogLayer layer)
    {
        if (_phase!=Phase.WaitClear || _cleanup.Poll(now,long.MaxValue,layer)!=GripCleanupStep.Return)
            return false;
        ctx.RecordDiagnostic?.Invoke("grip-resume",new {Received,waitMs=now-_since, pending=_batch?.Pending??false});
        Go(Phase.Return,now,25000);
        return true;
    }

    internal bool WaitClear(RunContext ctx,long now)
    {
        if (_phase!=Phase.WaitClear)
        {
            StopMovement();
            Go(Phase.WaitClear,now,0);
            ctx.StatusLine=L10n.Text("已跳过兑换。请关闭未识别的对话，解除占用后将自动继续。",
                "Exchange skipped. Close any remaining dialog. Exploration will resume when free.");
            ctx.RecordDiagnostic?.Invoke("grip-wait-begin",new { layer=_lastLayer.ToString(), Received, pending=_batch?.Pending??false });
            Service.Chat?.Print("[DDH] "+ctx.StatusLine);
        }
        _nextAction=now+500;
        return false;
    }

	private bool Skip(RunContext ctx, long now, bool busy, string reason)
    {
        StopMovement();
#if DDH_TW
        TraceGrip("skipped",reason);
#endif
        ctx.RecordDiagnostic?.Invoke("grip-skipped", new { reason, phase=_phase.ToString(), busy, Received, cost=Cost });
        Service.Log.Warning($"[Grip] {_phase}: {reason}");
        Service.Chat.Print(L10n.Text($"[深宫引路人] 跳过本轮剩余聚魔柄兑换。{reason}", $"[DDH] Skipping remaining grip exchanges. {reason}"));
        // UI gaps between the prompt, menu and a final Talk can look idle.
        Go(Phase.Closing, now, 6000);
        return false;
    }

    private void Go(Phase next, long now, int timeout, int delay = 0)
    {
#if DDH_TW
        TraceGrip("transition",next.ToString());
#endif
        _owner?.RecordDiagnostic?.Invoke("grip-phase-transition", new { from=_phase.ToString(), to=next.ToString(),
            elapsedMs=_since == 0 ? 0 : now-_since, retries=_retries, _vendor.ItemId, cost=Cost, Received });
        _since = now;
        _stableAt=_targetLost=_logAt=0;
        // Preserve the previous NPC and its cleanup budget until another
        // interaction succeeds. Reapproach after losing a target starts clean.
        if (next is Phase.Approach or Phase.Return)
        {
            _prompt = null;
            _promptValid = false;
        }
        if (next == Phase.Menu)
        {
            _menuObservation=null;
            _receivedEarly = false;
            _cleanup.Reset();
        }
        else if (_phase == Phase.Approach || (next == Phase.Approach && _phase != Phase.Receipt))
        {
            // A failed/abandoned approach never owns a new dialog. In
            // particular, Closing must not act on a previous purchase.
            _vendorSpeaker = null;
            _interactedNpc = 0;
        }
        _phase = next;
		_deadline = now + timeout;
		_nextAction = now + delay;
	}

	private bool Fail(RunContext ctx, string reason)
	{
		Service.Log.Warning($"[Grip] phase={_phase} dungeon={_dungeon} verified={Received} reason={reason}");
        _failedAt = _phase;
		_phase = Phase.Done;
		StopMovement();
		ctx.StatusLine = L10n.Text("聚魔柄兑换已停止，", "Grip exchange stopped. ") + reason;
		ctx.StatusIsError = true;
		return true;
	}

    // Quick export includes only two full runs. Keep the reason and the
    // preceding exchange events even after a failed restart and a takeover.
    internal void CaptureInterruption(DeepDungeonRunRecorder recorder, string reason)
    {
        if (!Active && !_failedAt.HasValue) return;
        recorder.TryCaptureIncidentSnapshot("grip-interrupted", _sampleFloor, "聚魔柄兑换期间停止探索",
            new { reason, dungeon = _dungeon, phase = (_failedAt ?? _phase).ToString(),
                layer = _lastLayer.ToString(), elapsedMs = _since == 0 ? 0 : Environment.TickCount64 - _since,
                _vendor.ItemId, Received, pending = _batch?.Pending ?? false,
                _cleanup.PromptAttempts, _cleanup.MenuAttempts, _cleanup.TalkAttempts });
    }

	private void StopMovement()
	{
		_approach.Reset();
		_nav?.Cancel();
	}

	public void Dispose()
	{
		_approach.Dispose();
		_nav?.Cancel();
	}
}

internal static class GripRecovery
{
    internal enum Step { Wait, Reapproach, Skip }
    internal static bool InRange(uint expected, uint? resolved, float? meters) =>
        expected != 0 && expected == resolved && meters >= 0 && meters <= NpcInteractionGuard.MaxInteractDistance;
    internal static bool SameVendor(ulong interacted, ulong liveId, uint expected, uint actual, float distance,
        string? speaker, string name) =>
        interacted != 0 && interacted == liveId && InRange(expected, actual, distance) &&
        GripDialogCleanup.MatchesSpeaker(speaker, name);

    internal static bool Authorize(GripBatch batch, int reserve, int count, bool validPrompt, bool inRange) =>
        validPrompt && inRange && batch.BeginConfirmation(reserve, count);
    internal static Step LostTarget(long ms, bool busy, bool beforeSelection, int retries) =>
        ms < 1800 ? Step.Wait : !busy && beforeSelection && retries < 2 ? Step.Reapproach : Step.Skip;
}

internal sealed class GripCountSample
{
	private int _value = -1;
	private long _since;
	internal void Reset() => _value = -1;
	internal bool Stable(int count, long now)
	{
		if (count != _value)
		{
			_value = count;
			_since = now;
			return false;
		}
		return now - _since >= 500;
	}
}
