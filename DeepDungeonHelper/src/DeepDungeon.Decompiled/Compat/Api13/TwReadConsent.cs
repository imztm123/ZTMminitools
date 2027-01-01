#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using OmenTools.Extensions;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

// The wipe-count warning restricts deeper floors. It never authorizes a reset,
// a different slot or a new run. Only the verified prepared-save flow may accept it.
internal sealed class TwReadConsent(string question,string caption)
{
    private static string Clean(string value) => ExitWindowText.Clean(value);
    private readonly string _body=Clean(question),_label=Clean(caption);
    internal bool Body(string value) => _body.Length!=0 && _body==Clean(value);
    internal bool Label(string value) => _label.Length!=0 && _label==Clean(value);

    internal static TwReadConsent Load()
    {
        var sheet=Service.DataManager.GetExcelSheet<Addon>();
        string Read(uint row) => sheet.GetRowOrDefault(row)?.Text.ExtractText() ?? "";
        return new(Read(10483),Read(10484));
    }

    internal static bool Allowed(FarmingPlan? plan,uint dungeon,bool verifyOnly,
        EntryUiKind last,SaveSlotSnapshot? bound,IReadOnlyList<SaveSlotSnapshot>? sent)
    {
        if (verifyOnly || plan is not { ReusesSave:true, SaveUse:SaveUse.Prepared } ||
            dungeon!=plan.DungeonId || last!=EntryUiKind.ReadSaves ||
            bound is not { Empty:false, Enterable:true, Index:0 or 1, StartFloor:>0 } slot ||
            string.IsNullOrEmpty(slot.RowFingerprint) || sent?.Count!=2) return false;
        return sent[slot.Index]==slot && sent[1-slot.Index].Index==1-slot.Index;
    }
}

internal sealed partial class DungeonEntryController
{
    private TwConsentGate _readConsent=new();
    private TwReadConsent? _readWords;
    private EntryUiObservation? _readSource;
    private string _readStage="";

    private bool ReadStage(string stage,bool ticked=false,bool enabled=false,bool yes=false)
    {
        if (_readStage!=stage)
        {
            _readStage=stage;
            TwTrace.Emit("tw-entry-consent",new { stage,dungeon=_dungeon.DutyDungeonId,slot=SourceSlot,
                floor=SourceFloor,ticked,enabled,yes });
        }
        SetStatus("正在核對有團滅紀錄的存檔與入場確認。");
        return true;
    }

    private bool RefuseRead(string reason)
    {
        ReadStage(reason);
        Fail("存檔來源或入場確認已變更，未繼續操作。原存檔已保留。",true);
        return true;
    }

    private unsafe bool ReviewReadConsent(EntryUiObservation ui,long now)
    {
        if (_context is not { } ctx || _readSource is not { } source || _prepared==null ||
            _entryAcknowledged || !_saveSelectionSent || ctx.Duty.IsInDuty ||
            !TwReadConsent.Allowed(ctx.FarmingPlan,_dungeon.DutyDungeonId,_verifyOnly,
                _response.LastSent,_bound,source.Slots)) return false;
        if (ui.QueuePending || _response.WaitingMs(now)>=EntryResponseGuard.ResponseTimeoutMs)
            return false; // Keep the ordinary queue and timeout guards authoritative.
        if (ui.Addon!="SelectYesno")
            return _readConsent.Bound && RefuseRead("lost-dialog");
        if (ctx.StatusIsError || ctx.Token.IsCancellationRequested || ctx.Duty.StateReadFailed ||
            ctx.Duty.IsTransitioning || DutyState.IsClientTransitioning ||
            Service.Framework?.IsInFrameworkUpdateThread!=true || CreatedSaveProof.Current()!=_operator ||
            DeepDungeonUi.IsAddonVisible("ContentsFinderConfirm"))
            return RefuseRead("owner-or-state");
        try
        {
            _readWords??=TwReadConsent.Load();
            if (!DeepDungeonUi.TryGetVisibleAddon("SelectYesno",out var live) ||
                !TwRowReader.Readable(live,(nuint)sizeof(AddonSelectYesno)) ||
                (nint)live!=ui.Address || live->Id==0 || live->Id!=ui.AddonId ||
                !live->IsAddonAndNodesReady() || !TwRowReader.CheckList(&live->UldManager,256))
                return ReadStage("window-loading");
            var dialog=(AddonSelectYesno*)live;
            if (!TwDeleteDialog.TryText(dialog->PromptText,out string body) ||
                (dialog->PromptText->NodeFlags&NodeFlags.Visible)==0 || !_readWords.Body(body))
                return _readConsent.Bound && RefuseRead("body-changed");
            if (!TwDeleteDialog.ParentMatches(live->ParentId,source.AddonId))
                return RefuseRead("parent-changed");

            // The game may hide the parent after selecting a row. If it is
            // still visible, require the very same read list and both rows.
            if (DeepDungeonUi.TryGetVisibleAddon("DeepDungeonSaveData",out var list))
            {
                if ((nint)list!=source.Address || list->Id!=source.AddonId) return RefuseRead("list-changed");
                if (!TwSlotReader.Read(_dungeon.DutyDungeonId,false,out var rows,out _,SourceSlot))
                    return ReadStage("waiting-list");
                if (!rows.SequenceEqual(source.Slots!)) return RefuseRead("slot-changed");
            }
            var yes=dialog->YesButton;
            var box=dialog->ConfirmCheckBox;
            if (!TwRowReader.Readable(yes,(nuint)sizeof(AtkComponentButton)) ||
                !TwRowReader.Readable(box,(nuint)sizeof(AtkComponentCheckBox)) ||
                (nint)box==(nint)yes || (nint)box==(nint)dialog->NoButton ||
                !TwDeleteDialog.Control(live,(AtkComponentBase*)yes,out var showYes) || !showYes ||
                !TwDeleteDialog.Control(live,(AtkComponentBase*)box,out var showBox) || !showBox ||
                ((AtkResNode*)box->OwnerNode)->GetAsAtkComponentCheckBox()!=box ||
                !TwDeleteDialog.TryLabel(live,box,_readWords.Label,out string caption))
                return _readConsent.Bound ? RefuseRead("controls-changed") : ReadStage("waiting-controls");

            var identity=new TwConsentIdentity((nint)live,live->Id,live->ParentId,(nint)yes,(nint)box,body,caption);
            var action=_readConsent.Next(identity,true,true,box->IsEnabled,box->IsChecked,yes->IsEnabled,now);
            ReadStage(action.ToString(),box->IsChecked,box->IsEnabled,yes->IsEnabled);
            if (action==TwConsentAction.Wait) return true;
            if (action==TwConsentAction.Stop) return RefuseRead(_readConsent.StopReason);
            if (!DeepDungeonUi.TryGetVisibleAddon("SelectYesno",out var current) || live!=current ||
                current->Id!=identity.Id || dialog->YesButton!=yes || dialog->ConfirmCheckBox!=box ||
                CreatedSaveProof.Current()!=_operator || ctx.Token.IsCancellationRequested ||
                ctx.Duty.IsInDuty || DutyState.IsClientTransitioning || !ctx.Entrance.ConfirmGroup(ctx))
                return RefuseRead("changed-before-action");
            _dispatching=true;
            try
            {
                if (action==TwConsentAction.Check)
                {
                    if (!box->IsEnabled || box->IsChecked) return RefuseRead("check-changed");
                    box->SetChecked(true);
                    return true;
                }
                if (action==TwConsentAction.Notify)
                {
                    bool sent=TwDeleteDialog.NotifyCheckbox(live,box,out var scan);
                    if (!sent && scan.Retryable) _readConsent.DeferLookup(now);
                    TwTrace.Emit("tw-entry-consent",new {stage="notify",sent,scan=scan.Details()});
                    return true;
                }
                if (action!=TwConsentAction.Submit || !box->IsChecked || !yes->IsEnabled ||
                    !DeepDungeonUi.Fire(live,0)) return RefuseRead("yes-uncertain");
                _entryAcknowledged=true;
                _response.Submitted(EntryUiKind.PreparedConsent,now);
                _dispatch.RecordDispatch(now);
                _lastNativeRequestAt=now;
                return ReadStage("submitted",true,true,true);
            }
            finally { _dispatching=false; }
        }
        catch(Exception error) { return RefuseRead("error-"+error.GetType().Name); }
    }
}
