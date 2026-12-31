#nullable enable
using System;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OmenTools.Extensions;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

// The saved-game and vendor screens share a native confirmation widget.
// Their authority, text checks and per-transaction state are independent.
internal sealed class TwGripConsent
{
    private readonly TwConsentGate _gate = new();
    private bool _lost;
    internal bool Bound => _gate.Bound;
    internal int Lookups => _gate.Lookups;
    internal void Lost() => _lost |= Bound;
    internal void Defer(long now) => _gate.DeferLookup(now);

    internal static bool Label(GripVendor vendor,string text)
    {
        if (text.Length is 0 or >128 || string.IsNullOrWhiteSpace(vendor.Name)) return false;
        string label=GripVendor.Normalize(text).Replace("內容","内容").Replace("並","并")
            .Replace("兌換","兑换").Replace("確認","确认").TrimEnd('。','.');
        // An exact item/cost prompt is required independently of this caption.
        // Never accept a substring (e.g. a reset or "don't show again" option).
        string item=GripVendor.Normalize(vendor.Name);
        return label is "同意上述内容" or "同意以上内容" or "已确认上述内容" or "已确认以上内容" ||
            label=="同意上述内容并制作"+item || label=="同意上述内容并兑换"+item ||
            label=="确认制作"+item || label=="确认兑换"+item;
    }

    internal TwConsentAction Next(in TwConsentIdentity view,GripVendor vendor,GripBatch batch,
        int reserve,int count,bool owner,bool approved,bool enabled,bool ticked,bool yes,long now)
    {
        if (_lost || !owner || !approved || vendor.AetherpoolCost!=10 ||
            batch.Pending || count<0 || count!=batch.ExpectedCount || batch.Remaining(reserve)<=0 ||
            string.IsNullOrWhiteSpace(view.Body)) return TwConsentAction.Stop;
        if (view.Check==0 && !yes && !Bound) return TwConsentAction.Wait;
        return _gate.Next(view,true,view.Check==0 || Label(vendor,view.Label),enabled,ticked,yes,now);
    }
}

internal sealed partial class GripExchangeController
{
    private TwGripConsent _twConsent=new();
    private string? _twDialogState;
    private ushort _twMenuId;

    private static unsafe bool VisibleText(AtkTextNode* node,out string value)
    {
        if (!TwDeleteDialog.TryText(node,out value) || string.IsNullOrWhiteSpace(value)) return false;
        AtkResNode* part=(AtkResNode*)node;
        for (int depth=0;part!=null;depth++,part=part->ParentNode)
            if (depth>=16 || !TwRowReader.Readable(part,(nuint)sizeof(AtkResNode)) ||
                (part->NodeFlags&NodeFlags.Visible)==0) return false;
        return true;
    }

    private unsafe bool TryReadGripBody(AtkUnitBase* dialog,out string text)
    {
        text="";
        if (!TwRowReader.Readable(dialog,(nuint)sizeof(AddonSelectYesno)) ||
            !dialog->IsAddonAndNodesReady()) return false;
        var node=((AddonSelectYesno*)dialog)->PromptText;
        if (!VisibleText(node,out var header)) return false;
        if (EnglishDialogue || !TwGripForms.HeaderOnly(_vendor,header))
        {
            text=header;
            return true;
        }

        // Some layouts present the coloured cost warning separately. Never
        // infer a cost from the title, an invisible sibling or a different UI.
        var list=&dialog->UldManager;
        if (!TwRowReader.CheckList(list,256)) return false;
        string? warning=null;
        int matches=0;
        for (int i=0;i<list->NodeListCount;i++)
        {
            var part=list->NodeList[i];
            if ((nint)part==(nint)node || !TwRowReader.Readable(part,(nuint)sizeof(AtkResNode)) ||
                part->Type!=NodeType.Text || !VisibleText((AtkTextNode*)part,out var line)) continue;
            if (!TwGripForms.CostLine(line))
            {
                if (line.Contains("※",StringComparison.Ordinal) || line.Contains("聚魔",StringComparison.Ordinal))
                    return false;
                continue;
            }
            warning=line;
            matches++;
        }
        return TwGripForms.Join(_vendor,header,warning,matches,out text);
    }

    private void TraceGrip(string stage,string? reason=null)
    {
        TwTrace.Emit("tw-grip-flow", new { stage,reason,area=_dungeon,phase=_phase.ToString(),
            _vendor.ItemId, _vendor.NpcId,cost=Cost,received=Received,pending=_batch?.Pending,
            elapsedMs=_since==0 ? 0 : Environment.TickCount64-_since });
    }

    private void TraceDialog(string stage,bool visible=false,bool enabled=false,bool ticked=false,
        bool yes=false,bool matched=false,int labelLength=0)
    {
        if (_twDialogState==stage) return;
        _twDialogState=stage;
        TwTrace.Emit("tw-grip-dialog",new { stage,area=_dungeon,_vendor.ItemId,
            valid=_promptValid,checkbox=visible,enabled,ticked,yesEnabled=yes,labelMatch=matched,
            labelLength,promptLength=_prompt?.Length??0,elapsedMs=Environment.TickCount64-_since },
            "grip-dialog-state",stage);
    }

    private static unsafe bool GripLabel(AtkUnitBase* dialog,AtkComponentCheckBox* check,GripVendor vendor,out string label)
    {
        label="";
        if (check->ButtonTextNode!=null)
        {
            if (!TwDeleteDialog.TryText(check->ButtonTextNode,out label)) return false;
            if (label.Length!=0) return TwGripConsent.Label(vendor,label);
        }
        // Some skins place the caption beside the checkbox. Accept a single
        // visible match only, from this window's checked node list.
        int matches=0;
        var list=&dialog->UldManager;
        for (int i=0;i<list->NodeListCount;i++)
        {
            var node=list->NodeList[i];
            if (!TwRowReader.Readable(node,(nuint)sizeof(AtkResNode)) || node->Type!=NodeType.Text ||
                (node->NodeFlags&NodeFlags.Visible)==0 || !TwDeleteDialog.TryText((AtkTextNode*)node,out var value) ||
                !TwGripConsent.Label(vendor,value)) continue;
            label=value;
            matches++;
        }
        return matches==1;
    }

    // Called only in Confirm, after the exact vendor/menu, capacity and
    // reserve checks. Never use a stored pointer on the following frame.
    private unsafe TwConsentAction ReviewGrip(AtkUnitBase* dialog,GripBatch batch,
        int reserve,int count,bool inRange,long now)
    {
        try
        {
            if (Service.Framework?.IsInFrameworkUpdateThread!=true || !inRange || !_promptValid ||
                _interactedNpc==0 || _npc!=_interactedNpc || !IsCurrentVendor())
            {
                TraceDialog("vendor-or-range-changed");
                return TwConsentAction.Stop;
            }
            if (!DeepDungeonUi.TryGetVisibleAddon("SelectYesno",out var live) || live!=dialog ||
                !TwRowReader.Readable(live,(nuint)sizeof(AddonSelectYesno)) ||
                !live->IsAddonAndNodesReady() || live->Id==0 || live->Id!=_promptId ||
                !TwRowReader.CheckList(&live->UldManager,256))
            {
                TraceDialog("window-changed");
                return TwConsentAction.Stop;
            }
            if (_twMenuId==0 || live->ParentId!=0 && live->ParentId!=_twMenuId)
            {
                TraceDialog("menu-parent-mismatch");
                return TwConsentAction.Stop;
            }
            var popup=(AddonSelectYesno*)live;
            var yes=popup->YesButton;
            if (!TryReadGripBody(live,out var body))
            {
                TraceDialog("body-unavailable");
                return _twConsent.Bound ? TwConsentAction.Stop : TwConsentAction.Wait;
            }
            if (!TwRowReader.Readable(yes,(nuint)sizeof(AtkComponentButton)) ||
                !TwDeleteDialog.Control(live,(AtkComponentBase*)yes,out bool yesVisible) || !yesVisible)
            {
                TraceDialog("yes-loading");
                return _twConsent.Bound ? TwConsentAction.Stop : TwConsentAction.Wait;
            }
            if (_prompt!=body)
            {
                TraceDialog("body-changed");
                return TwConsentAction.Stop;
            }
            bool visible=false,enabled=false,ticked=false;
            string label="";
            bool yesEnabled=yes->IsEnabled;
            // The three observed crafting prompts are plain Yes/No dialogs.
            // For an exact match never inspect or modify a dormant agreement
            // control. Wait for both real buttons and the enabled Yes state.
            bool plain=!EnglishDialogue && TwGripForms.Verified(_vendor,body);
            if (plain)
            {
                var no=popup->NoButton;
                if (!TwRowReader.Readable(no,(nuint)sizeof(AtkComponentButton)) || no==yes ||
                    !TwDeleteDialog.Control(live,(AtkComponentBase*)no,out bool shown) || !shown)
                {
                    TraceDialog("plain-no-loading",yes:yesEnabled);
                    return _twConsent.Bound ? TwConsentAction.Stop : TwConsentAction.Wait;
                }
            }
            var check=plain ? null : popup->ConfirmCheckBox;
            if (check!=null)
            {
                if (!TwRowReader.Readable(check,(nuint)sizeof(AtkComponentCheckBox)) ||
                    (nint)check==(nint)yes || (nint)check==(nint)popup->NoButton ||
                    !TwDeleteDialog.Control(live,(AtkComponentBase*)check,out visible))
                {
                    TraceDialog("checkbox-layout");
                    return _twConsent.Bound ? TwConsentAction.Stop : TwConsentAction.Wait;
                }
                if (visible)
                {
                    if (((AtkResNode*)check->OwnerNode)->GetAsAtkComponentCheckBox()!=check)
                    {
                        TraceDialog("wrong-control",true);
                        return TwConsentAction.Stop;
                    }
                    enabled=check->IsEnabled;
                    ticked=check->IsChecked;
                    if (!GripLabel(live,check,_vendor,out label))
                    {
                        TraceDialog("unverified-label",true,enabled,ticked,yesEnabled,false,label.Length);
                        return _twConsent.Bound || label.Length!=0 ? TwConsentAction.Stop : TwConsentAction.Wait;
                    }
                }
            }
            var identity=new TwConsentIdentity((nint)live,live->Id,live->ParentId,(nint)yes,
                visible?(nint)check:0,body,label);
            var step=_twConsent.Next(identity,_vendor,batch,reserve,count,inRange,_promptValid,
                enabled,ticked,yesEnabled,now);
            string stage=step switch
            {
                TwConsentAction.Check=>"check",
                TwConsentAction.Notify=>"notify",
                TwConsentAction.Submit=>plain?"craft-ready":visible?"checked-ready":"plain-ready",
                TwConsentAction.Stop=>"guard-stopped",
                _=>plain ? yesEnabled?"craft-stabilizing":"craft-wait-yes" :
                   !visible && !yesEnabled?"yes-disabled":ticked && !yesEnabled?"waiting-yes":"stabilizing"
            };
            TraceDialog(stage,visible,enabled,ticked,yesEnabled,visible,label.Length);
            if (step==TwConsentAction.Check && visible)
                check->SetChecked(true);
            else if (step==TwConsentAction.Notify && visible)
            {
                bool sent=TwDeleteDialog.NotifyCheckbox(live,check,out var scan);
                if (!sent && scan.Retryable) _twConsent.Defer(now);
                TwTrace.Emit("tw-grip-dialog", new { stage="checkbox-event",sent,
                    lookup=_twConsent.Lookups,scan=scan.Details(),_vendor.ItemId });
            }
            return step;
        }
        catch(Exception error)
        {
            TraceDialog("error-"+error.GetType().Name);
            return TwConsentAction.Stop;
        }
    }
}
