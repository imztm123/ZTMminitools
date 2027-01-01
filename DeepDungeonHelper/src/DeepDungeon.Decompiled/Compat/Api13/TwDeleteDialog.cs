#nullable enable
using System;
using DeepDungeon.Fsd.Dalamud.GameState;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OmenTools.Extensions;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

public sealed partial class GenericDeleteSaveFlow
{
    private TwConsentGate _consent = new();
    private TwResetText? _resetText;
    private string? _consentStage;

    partial void ResetDeleteConsent()
    {
        _consent=new();
        _resetText=null;
        _consentStage=null;
    }

    partial void CheckConsentContinuity(bool visible,ref bool lost)
    {
        lost = _consent.Bound && !visible;
        if(lost) ReportConsent("disappeared");
    }

    private void ReportConsent(string stage,bool? visible=null,bool? labelMatch=null,bool? ticked=null,
        bool? enabled=null,bool? yes=null,bool? promptMatch=null,int? bodyLength=null)
    {
        _lastWait=stage;
        if (_consentStage==stage)return;
        _consentStage=stage;
        TwTrace.Emit("tw-save-cleanup",new {
            step="consent",stage,dungeon=_dungeon.DutyDungeonId,slot=_slotIndex,
            elapsedMs=Environment.TickCount64-_deleteClickAt,
            checkbox=visible, labelMatch, ticked, enabled, yesEnabled=yes, promptMatch, bodyLength
        });
    }

    // This hook is called only after validating the original list, its two
    // snapshots, current owner, job, dungeon and any additional timeout guard.
    unsafe partial void ReviewDeleteConsent(nint dialog,ref bool ready,ref string? refusal)
    {
        ready=false;
        try
        {
            if (Service.Framework?.IsInFrameworkUpdateThread!=true || _ctx==null ||
                _ctx.Token.IsCancellationRequested || !_deleteSlotClickSent || _deleteSubmittedAt.HasValue ||
                Proof==null || Proof.Consumed || _requestedRows==null ||
                !Proof.CanSelect(_dungeon.DutyDungeonId,_slotIndex,_requestedRows))
            {
                ReportConsent(refusal="consent-owner");
                return;
            }
            if (!DeepDungeonUi.TryGetVisibleAddon("SelectYesno",out var live) ||
                (nint)live!=dialog || !TwRowReader.Readable(live,(nuint)sizeof(AddonSelectYesno)) ||
                !live->IsAddonAndNodesReady() || live->Id==0 ||
                DeepDungeonUi.IsAddonVisible("ContentsFinderConfirm") ||
                !TwRowReader.CheckList(&live->UldManager,256))
            {
                ReportConsent(refusal="consent-window");
                return;
            }
            if (!TwDeleteDialog.ParentMatches(live->ParentId,_deleteWindowId))
            {
                ReportConsent(refusal="consent-parent");
                return;
            }
            _resetText??=TwResetText.Load(_dungeon.DutyDungeonId);
            if(_resetText==null)
            {
                ReportConsent(refusal="consent-sheet");
                return;
            }

            var popup=(AddonSelectYesno*)live;
            var yes=popup->YesButton;
            var check=popup->ConfirmCheckBox;
            if (!TwDeleteDialog.TryText(popup->PromptText,out var body) || body.Length==0 ||
                (popup->PromptText->NodeFlags&NodeFlags.Visible)==0 ||
                !TwRowReader.Readable(yes,(nuint)sizeof(AtkComponentButton)) ||
                !TwDeleteDialog.Control(live,(AtkComponentBase*)yes,out bool yesVisible) || !yesVisible)
            {
                if(_consent.Bound)refusal="consent-layout";
                ReportConsent("consent-layout");
                return;
            }
            bool promptMatch=_resetText.MatchesPrompt(body);
            bool yesEnabled=yes->IsEnabled;
            if (!promptMatch)
            {
                ReportConsent(refusal="consent-prompt-mismatch",yes:yesEnabled,promptMatch:false,bodyLength:body.Length);
                return;
            }
            bool visible=false,enabled=false,ticked=false;
            string label="";
            if (check!=null)
            {
                if (!TwRowReader.Readable(check,(nuint)sizeof(AtkComponentCheckBox)) ||
                    (nint)check==(nint)yes || (nint)check==(nint)popup->NoButton ||
                    !TwDeleteDialog.Control(live,(AtkComponentBase*)check,out visible))
                {
                    ReportConsent(refusal="consent-box-layout");
                    return;
                }
                if (visible)
                {
                    if (((AtkResNode*)check->OwnerNode)->GetAsAtkComponentCheckBox()!=check)
                    {
                        ReportConsent(refusal="consent-box-type");
                        return;
                    }
                    enabled=check->IsEnabled;
                    ticked=check->IsChecked;
                    if (!TwDeleteDialog.TryLabel(live,check,_resetText,out label))
                    {
                        if(_consent.Bound || label.Length!=0) refusal="consent-label-mismatch";
                        ReportConsent("consent-label-mismatch",true,false,ticked,enabled,yesEnabled,true,body.Length);
                        return;
                    }
                }
            }
            if(!visible && !yesEnabled && !_consent.Bound)
            {
                // While loading, a hidden checkbox is not proof of a standard prompt.
                ReportConsent("waiting-controls",false,yes:false,promptMatch:true,bodyLength:body.Length);
                return;
            }
            var identity=new TwConsentIdentity(dialog,live->Id,live->ParentId,(nint)yes,
                visible?(nint)check:0,body,label);
            bool labelMatch=visible && _resetText.MatchesLabel(label);
            var action=_consent.Next(identity,promptMatch,labelMatch,enabled,ticked,yesEnabled,Environment.TickCount64);
            string stage=action switch
            {
                TwConsentAction.Check => "check-request",
                TwConsentAction.Notify => "check-notify",
                TwConsentAction.Submit => visible ? "checked-ready" : "plain-ready",
                TwConsentAction.Stop => _consent.StopReason,
                _ => ticked && !yesEnabled ? "waiting-yes" : "waiting-stability"
            };
            ReportConsent(stage,visible,labelMatch,ticked,enabled,yesEnabled,true,body.Length);
            switch(action)
            {
                case TwConsentAction.Stop:
                    refusal=stage;
                    return;
                case TwConsentAction.Check:
                    // Observe the pre-check layout for comparison. Never retain its event for reuse.
                    TwDeleteDialog.FindClick(live, (AtkResNode*)check->OwnerNode, out var initial);
                    TwTrace.Emit("tw-save-cleanup", new {
                        step = "consent-route", dungeon = _dungeon.DutyDungeonId, slot = _slotIndex,
                        lookup = 0, sent = false, scan = initial.Details()
                    });
                    check->SetChecked(true);
                    return;
                case TwConsentAction.Notify:
                    // A lookup may be repeated while the control is loading. Once dispatched,
                    // never send another click, even if the game leaves Yes disabled.
                    bool sent = TwDeleteDialog.NotifyCheckbox(live, check, out var scan);
                    if (!sent && scan.Retryable) _consent.DeferLookup(Environment.TickCount64);
                    TwTrace.Emit("tw-save-cleanup", new {
                        step = "consent-route", dungeon = _dungeon.DutyDungeonId, slot = _slotIndex,
                        lookup = _consent.Lookups, sent, scan = scan.Details()
                    });
                    ReportConsent(sent ? "check-event-sent" : "check-event-unavailable",
                        visible,labelMatch,ticked,enabled,yesEnabled,true,body.Length);
                    return;
                case TwConsentAction.Submit:
                    ready=yesEnabled && (!visible || ticked);
                    return;
            }
        }
        catch(Exception ex)
        {
            ReportConsent(refusal="consent-error-"+ex.GetType().Name);
        }
    }
}

internal static unsafe partial class TwDeleteDialog
{
    // Agent-created dialogs can be top-level. A nonzero parent must be the
    // same save-list window whose selection the controller just verified.
    internal static bool ParentMatches(ushort parent,ushort source) =>
        source!=0 && (parent==0 || parent==source);

    internal static bool TryText(AtkTextNode* node,out string text)
    {
        text="";
        return TwRowReader.Readable(node,(nuint)sizeof(AtkTextNode)) && node->Type==NodeType.Text &&
            TwRowReader.TryText(&node->NodeText,out text);
    }

    internal static bool Control(AtkUnitBase* addon,AtkComponentBase* control,out bool visible)
    {
        visible=false;
        var owner=control->OwnerNode;
        if (!TwRowReader.Readable(owner,(nuint)sizeof(AtkComponentNode)) ||
            !TwRowReader.ComponentCandidate(owner->Type) || owner->Component!=control) return false;
        var manager=&addon->UldManager;
        if (!TwRowReader.CheckList(manager,256))return false;
        for (int i=0;i<manager->NodeListCount;i++)
        {
            if (manager->NodeList[i]!=(AtkResNode*)owner)continue;
            visible=(owner->NodeFlags&NodeFlags.Visible)!=0;
            var parent=owner->ParentNode;
            for (int hops=0;visible && parent!=null;hops++)
            {
                if(hops>=16 || !TwRowReader.Readable(parent,(nuint)sizeof(AtkResNode)))return false;
                visible=(parent->NodeFlags&NodeFlags.Visible)!=0;
                parent=parent->ParentNode;
            }
            return true;
        }
        return false;
    }

    internal static bool TryLabel(AtkUnitBase* addon,AtkComponentCheckBox* check,TwResetText words,out string label) =>
        TryLabel(addon,check,words.MatchesLabel,out label);

    internal static bool TryLabel(AtkUnitBase* addon,AtkComponentCheckBox* check,Func<string,bool> matches,out string label)
    {
        label="";
        if (check->ButtonTextNode!=null)
        {
            if (!TryText(check->ButtonTextNode,out label))return false;
            if (label.Length!=0)return matches(label);
        }
        // Some layouts place the caption beside the check rather than inside it.
        var manager=&addon->UldManager;
        int found=0;
        for (int i=0;i<manager->NodeListCount;i++)
        {
            var node=manager->NodeList[i];
            if (!TwRowReader.Readable(node,(nuint)sizeof(AtkResNode)) || node->Type!=NodeType.Text ||
                (node->NodeFlags&NodeFlags.Visible)==0 || !TryText((AtkTextNode*)node,out var value) ||
                !matches(value)) continue;
            label=value;
            found++;
        }
        return found==1;
    }

    internal static bool NotifyCheckbox(AtkUnitBase* dialog, AtkComponentCheckBox* check, out TwCheckScan scan)
    {
        if (!CopyClick(dialog, check, out var click, out scan)) return false;
        var popup = (AddonSelectYesno*)dialog;
        if (!TwRowReader.Readable(popup, (nuint)sizeof(AddonSelectYesno)) ||
            !TwRowReader.Readable(dialog->VirtualTable, (nuint)sizeof(AtkUnitBase.AtkUnitBaseVirtualTable)) ||
            dialog->VirtualTable->IsFullyLoaded == null || dialog->VirtualTable->ReceiveEvent == null ||
            !dialog->IsAddonAndNodesReady() || popup->ConfirmCheckBox != check ||
            (nint)check == (nint)popup->NoButton || (nint)check == (nint)popup->YesButton ||
            !check->IsChecked || !check->IsEnabled || !TwRowReader.Readable(popup->YesButton, (nuint)sizeof(AtkComponentButton)) ||
            !Control(dialog, (AtkComponentBase*)popup->YesButton, out bool visible) || !visible ||
            popup->YesButton->IsEnabled)
        {
            scan.Failure = "state-changed";
            return false;
        }
        if (Conflicts(dialog, popup->YesButton, click) || Conflicts(dialog, popup->NoButton, click))
        {
            scan.Failure = "button-conflict";
            return false;
        }
        AtkEventData data = default;
        dialog->ReceiveEvent(click.State.EventType, (int)click.Param, &click, &data);
        return true;
    }
}
