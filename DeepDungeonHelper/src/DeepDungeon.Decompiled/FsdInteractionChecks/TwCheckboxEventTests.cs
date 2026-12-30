#if DDH_TW
#nullable enable
using System;
using System.Runtime.InteropServices;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Xunit;
using Step = DeepDungeon.Fsd.Dalamud.Runtime.Entry.TwConsentAction;

namespace FsdInteractionChecks;

public sealed unsafe class TwCheckboxEventTests
{
    [ThreadStatic] private static int _calls;
    [ThreadStatic] private static int _received;
    [ThreadStatic] private static bool _isolated;

    // Test-only, stack-backed addon. The real game and its input system are never loaded.
    [UnmanagedCallersOnly]
    private static byte Loaded(AtkUnitBase* _) => 1;

    [UnmanagedCallersOnly]
    private static void Receive(AtkUnitBase* dialog, AtkEventType type, int parameter, AtkEvent* evt, AtkEventData* data)
    {
        _calls++;
        _received = parameter;
        _isolated = type == AtkEventType.ButtonClick && evt != null && data != null &&
            evt->State.EventType == type && evt->Param == parameter && evt->NextEvent == null &&
            evt->Listener == (AtkEventListener*)dialog;
        if (evt != null) evt->Param = 99;
    }

    private static void Bind(AtkUnitBase* dialog, AtkComponentNode* node, AtkComponentCheckBox* check,
        AtkResNode** nodes, AtkEvent* click)
    {
        nodes[0] = (AtkResNode*)node;
        dialog->UldManager.NodeList = nodes;
        dialog->UldManager.NodeListCount = 1;
        node->Type = (NodeType)1005;
        node->NodeFlags = NodeFlags.Visible | NodeFlags.Enabled;
        node->Component = (AtkComponentBase*)check;
        check->OwnerNode = node;
        node->AtkEventManager.Event = click;
        click->Listener = (AtkEventListener*)dialog;
        click->State.EventType = AtkEventType.ButtonClick;
        // Reproduce a null node parameter with the correct component as target.
        click->Node = null;
        click->Target = (AtkEventTarget*)node;
        click->Param = 3;
    }

    [Theory]
    [InlineData(1u, 0)]
    [InlineData(1u, 1)]
    [InlineData(2u, 0)]
    [InlineData(2u, 1)]
    [InlineData(3u, 0)]
    [InlineData(3u, 1)]
    [InlineData(4u, 0)]
    [InlineData(4u, 1)]
    public void RegisteredClickGoesOnlyToItsDialogAndNeverSendsYes(uint dungeon, int slot)
    {
        _calls = _received = 0;
        _isolated = false;
        AddonSelectYesno popup = default;
        var addon = (AtkUnitBase*)&popup;
        AtkUnitBase.AtkUnitBaseVirtualTable table = default;
        table.IsFullyLoaded = (delegate* unmanaged<AtkUnitBase*,bool>)(void*)(delegate* unmanaged<AtkUnitBase*,byte>)&Loaded;
        table.ReceiveEvent = &Receive;
        addon->VirtualTable = &table;
        addon->IsVisible = true;
        addon->Id = 17;
        AtkComponentCheckBox check = default;
        AtkComponentButton yes = default;
        AtkComponentNode owner = default, yesNode = default;
        AtkEvent click = default, hover = default, next = default;
        var nodes = stackalloc AtkResNode*[2];
        Bind(addon, &owner, &check, nodes, &click);
        addon->UldManager.NodeListCount = 2;
        nodes[1] = (AtkResNode*)&yesNode;
        yesNode.Type = (NodeType)1006;
        yesNode.NodeFlags = NodeFlags.Visible;
        yesNode.Component = (AtkComponentBase*)&yes;
        yes.OwnerNode = &yesNode;
        popup.ConfirmCheckBox = &check;
        popup.YesButton = &yes;
        hover.State.EventType = AtkEventType.MouseOver;
        hover.NextEvent = &click;
        owner.AtkEventManager.Event = &hover;
        next.State.EventType = AtkEventType.ButtonRelease;
        click.NextEvent = &next;
        if (slot == 0) click.Param = 13; // Must use the registration, not a hard-coded callback.

        var initial = new[]{ new SaveSlotSnapshot(0,true,0,"empty"){RowFingerprint="a"},
            new SaveSlotSnapshot(1,true,0,"empty"){RowFingerprint="b"} };
        var proof=CreatedSaveProof.AfterSelection(dungeon,slot,1,42,31,initial,true)!;
        Assert.True(proof.ConfirmDuty(dungeon,1,(42,31),true));
        var live=(SaveSlotSnapshot[])initial.Clone();
        live[slot]=new(slot,false,11,"11F","MCH"){RowFingerprint="new"};
        Assert.True(GenericDeleteSaveFlow.SameRequestedSave(proof,dungeon,slot,live,live,(42,31)));
        var gate = new TwConsentGate();
        var identity = new TwConsentIdentity((nint)addon,17,0,(nint)(&yes),(nint)(&check),"prompt","consent");
        // 222928599.zip, lines 18774-18779. Event layout is a synthetic test case.
        Assert.Equal(Step.Wait,gate.Next(identity,true,true,true,false,false,1172));
        Assert.Equal(Step.Check,gate.Next(identity,true,true,true,false,false,1375));
        Assert.False(TwDeleteDialog.NotifyCheckbox(addon,&check,out _));
        Assert.Equal(0,_calls);
        // Model the client marking the checkbox. No native SetChecked in the offline host.
        check.AtkComponentButton.Flags |= 1u << 18;
        Assert.True(check.IsChecked);
        Assert.Equal(Step.Wait,gate.Next(identity,true,true,true,true,false,1484));
        Assert.Equal(Step.Notify,gate.Next(identity,true,true,true,true,false,1687));
        Assert.True(TwDeleteDialog.NotifyCheckbox(addon,&check,out var scan),scan.Failure);
        Assert.True(_isolated);
        Assert.Equal(1,_calls);
        Assert.Equal((int)click.Param,_received);
        Assert.Equal(slot==0?13:3,_received);
        Assert.Equal("none",scan.Node);
        Assert.Equal("owner",scan.Target);
        Assert.Equal(3, scan.Events);
        Assert.False(yes.IsEnabled);
        Assert.Equal(Step.Wait,gate.Next(identity,true,true,true,true,false,1797));
        Assert.Equal(Step.Wait,gate.Next(identity,true,true,true,true,false,3000));
        // Only a fresh read after a native enable can release the existing submit gate.
        Assert.Equal(Step.Submit,gate.Next(identity,true,true,true,true,true,3100));
        Assert.Equal(Step.Stop,gate.Next(identity,true,true,true,true,true,3200));
        Assert.Equal(1,_calls);
        AtkEvent conflict = click;
        conflict.Node = (AtkResNode*)&yesNode;
        conflict.Target = null;
        conflict.NextEvent = null;
        yesNode.AtkEventManager.Event = &conflict;
        Assert.False(TwDeleteDialog.NotifyCheckbox(addon, &check, out var unsafeRoute));
        Assert.Equal("button-conflict", unsafeRoute.Failure);
        Assert.Equal(1, _calls);
        yesNode.AtkEventManager.Event = null;
        popup.NoButton = &yes;
        yesNode.AtkEventManager.Event = &conflict;
        Assert.True(TwDeleteDialog.Conflicts(addon, popup.NoButton, click));
        Assert.False(GenericDeleteSaveFlow.SameRequestedSave(proof,dungeon,1-slot,live,live,(42,31)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RootAndLinkedCollisionAreScopedToThisCheckbox(bool collision)
    {
        AtkUnitBase addon=default;
        AtkComponentCheckBox check=default, unrelated=default;
        AtkComponentNode owner=default;
        AtkCollisionNode child=default;
        AtkEvent click=default;
        var nodes=stackalloc AtkResNode*[1];
        Bind(&addon,&owner,&check,nodes,&click);
        owner.AtkEventManager.Event=null;
        var nested=stackalloc AtkResNode*[1];
        nested[0]=(AtkResNode*)&child;
        check.UldManager.NodeList=nested;
        check.UldManager.NodeListCount=1;
        child.Type=collision?NodeType.Collision:NodeType.Res;
        child.LinkedComponent=(AtkComponentBase*)&check;
        check.UldManager.RootNode=nested[0];
        child.AtkEventManager.Event=&click;
        click.Target=(AtkEventTarget*)&child;
        Assert.True(TwDeleteDialog.CopyClick(&addon,&check,out _,out var scan),scan.Failure);
        Assert.Equal(collision?"collision":"root",scan.Source);
        Assert.Equal("component",scan.Target);
        if(collision) child.LinkedComponent=(AtkComponentBase*)&unrelated;
        else check.UldManager.RootNode=null;
        Assert.False(TwDeleteDialog.CopyClick(&addon,&check,out _,out _));
    }

    [Fact]
    public void ForeignGlobalAmbiguousAndCorruptRegistrationsAreNotDispatched()
    {
        AtkUnitBase addon=default, foreign=default;
        AtkComponentCheckBox check=default;
        AtkComponentNode owner=default, other=default;
        AtkEvent click=default, duplicate=default;
        var nodes=stackalloc AtkResNode*[1];
        Bind(&addon,&owner,&check,nodes,&click);
        click.Listener=(AtkEventListener*)&foreign;
        Assert.False(TwDeleteDialog.CopyClick(&addon,&check,out _,out var bad));
        Assert.Equal(1,bad.Foreign);
        click.Listener=(AtkEventListener*)&addon;
        click.State.StateFlags=AtkEventStateFlags.IsGlobalEvent;
        Assert.False(TwDeleteDialog.CopyClick(&addon,&check,out _,out bad));
        Assert.Equal(1,bad.Global);
        click.State.StateFlags=0;
        click.Node=(AtkResNode*)&other;
        Assert.False(TwDeleteDialog.CopyClick(&addon,&check,out _,out bad));
        Assert.Equal("unverified-endpoint",bad.Failure);
        click.Node=null;
        click.Target=null;
        Assert.False(TwDeleteDialog.CopyClick(&addon,&check,out _,out _));
        click.Node=(AtkResNode*)&owner;
        click.Target=(AtkEventTarget*)&other;
        Assert.False(TwDeleteDialog.CopyClick(&addon,&check,out _,out _));
        click.Target=null;
        Assert.True(TwDeleteDialog.CopyClick(&addon,&check,out _,out _));
        click.Param=uint.MaxValue;
        Assert.False(TwDeleteDialog.CopyClick(&addon,&check,out _,out _));
        click.Param=3;
        duplicate=click;
        click.NextEvent=&duplicate;
        Assert.False(TwDeleteDialog.CopyClick(&addon,&check,out _,out bad));
        Assert.Equal("ambiguous-click",bad.Failure);
        click.NextEvent=&click;
        Assert.False(TwDeleteDialog.CopyClick(&addon,&check,out _,out bad));
        Assert.Equal("invalid-chain",bad.Failure);
        click.NextEvent=(AtkEvent*)1;
        Assert.False(TwDeleteDialog.CopyClick(&addon,&check,out _,out bad));
        Assert.Equal("invalid-chain",bad.Failure);
        click.NextEvent=null;
        owner.AtkEventManager.Event=null;
        Assert.False(TwDeleteDialog.CopyClick(&addon,&check,out _,out bad));
        Assert.True(bad.Retryable);
        owner.AtkEventManager.Event=&click;
        owner.NodeFlags=0;
        Assert.False(TwDeleteDialog.CopyClick(&addon,&check,out _,out _));
    }

    [Fact]
    public void ConfirmationOrCancellationEventsCannotBeUsedForConsent()
    {
        AtkUnitBase dialog=default, other=default;
        AtkComponentNode owner=default, target=default;
        AtkComponentButton button=default;
        button.OwnerNode=&owner;
        AtkEvent click=default, confirm=default;
        click.Node=(AtkResNode*)&target;
        click.Param=3;
        confirm.Param=3;
        confirm.State.EventType=AtkEventType.ButtonClick;
        confirm.Listener=(AtkEventListener*)&dialog;
        owner.AtkEventManager.Event=&confirm;
        Assert.True(TwDeleteDialog.Conflicts(&dialog,&button,click));
        confirm.Param=0;
        Assert.False(TwDeleteDialog.Conflicts(&dialog,&button,click));
        confirm.Param=3;
        confirm.Listener=(AtkEventListener*)&other;
        Assert.False(TwDeleteDialog.Conflicts(&dialog,&button,click));
        click.Target=(AtkEventTarget*)&owner;
        Assert.True(TwDeleteDialog.Conflicts(&dialog,&button,click));
        click.Target=null;
        confirm.NextEvent=&confirm;
        Assert.True(TwDeleteDialog.Conflicts(&dialog,&button,click));
    }

    [Fact]
    public void LateRegistrationMayBeReadAgainButNeverResendsClicks()
    {
        var gate=new TwConsentGate();
        var view=new TwConsentIdentity(1,17,0,2,3,"p","l");
        Step Poll(long t, bool check=true, bool yes=false) => gate.Next(view,true,true,true,check,yes,t);
        Assert.Equal(Step.Wait,Poll(1172,false));
        Assert.Equal(Step.Check,Poll(1375,false));
        Assert.Equal(Step.Notify,Poll(1687));
        gate.DeferLookup(1687);
        Assert.Equal(Step.Wait,Poll(1797));
        Assert.Equal(Step.Notify,Poll(2087));
        Assert.Equal(Step.Wait,Poll(3200));
        Assert.Equal(2,gate.Lookups);
        Assert.Equal(Step.Submit,Poll(3300,yes:true));
        Assert.Equal(Step.Stop,Poll(3400,yes:true));
    }

    [Fact]
    public void TraceWithNoNativeYesStillTimesOutWithoutDeletion()
    {
        var gate=new TwConsentGate();
        var view=new TwConsentIdentity(1,17,0,2,3,"p","l");
        Assert.Equal(Step.Wait,gate.Next(view,true,true,true,false,false,1172));
        Assert.Equal(Step.Check,gate.Next(view,true,true,true,false,false,1375));
        for(int now=1484;now<7172;now+=100)
        {
            var step=gate.Next(view,true,true,true,true,false,now);
            Assert.True(step is Step.Wait or Step.Notify);
            if (step==Step.Notify)gate.DeferLookup(now);
        }
        Assert.Equal(3,gate.Lookups);
        Assert.Equal(Step.Stop,gate.Next(view,true,true,true,true,false,7172));
        Assert.Equal("consent-yes-disabled",gate.StopReason);
    }
}
#endif
