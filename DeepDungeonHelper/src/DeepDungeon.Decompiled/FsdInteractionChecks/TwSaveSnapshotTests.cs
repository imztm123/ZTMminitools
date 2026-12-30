#if DDH_TW
using System.Numerics;
using System.Text;
using System.Text.Json;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Component.GUI;
using FFXIVClientStructs.FFXIV.Client.System.String;
using Xunit;

namespace FsdInteractionChecks;

public sealed unsafe class TwSaveSnapshotTests
{
    private static readonly TwSaveLabels Labels=new("無存檔","失敗","完成");
    private static TwRowLabel Node(string text,uint id=8)=>new(id,(ushort)NodeType.Text,1,text);
    private static SaveSlotSnapshot Row(int i,string s,bool enabled=true,uint area=2,string tag="") {
        var values=tag.Length>0 ? new[]{Node(s),Node(tag,33)} : new[]{Node(s)};
        Assert.True(TwRowPolicy.Select(area,i,!enabled,Labels,values,out var row,out var why),why);
        return row;
    }
    [Theory]
    [InlineData(1005)]
    [InlineData(10000)]
    public void List_requires_native_type_and_owner_even_on_live_tw_node(int kind)
    {
        AtkComponentList list=default;
        AtkComponentNode wrapper=default;
        wrapper.Type=(NodeType)kind;wrapper.NodeId=42;wrapper.Component=(AtkComponentBase*)&list;
        wrapper.Component->OwnerNode=&wrapper;
        AtkResNode text=default;text.Type=NodeType.Text;
        AtkResNode** nodes=stackalloc AtkResNode*[2];
        nodes[0]=&text;nodes[1]=(AtkResNode*)&wrapper;
        AtkUldManager manager=default;manager.NodeList=nodes;manager.NodeListCount=2;
        static AtkComponentList* Resolve(AtkResNode* node)
        {
            Assert.NotEqual(NodeType.Text,node->Type);
            return (AtkComponentList*)((AtkComponentNode*)node)->Component;
        }
        Assert.Null(TwSlotReader.FindList(&manager,Resolve,out var actual,out int n,out ushort code,out uint id));
        Assert.True(actual==&list);Assert.Equal(1,n);Assert.Equal(kind,(int)code);Assert.Equal(42u,id);
        Assert.Equal("list-not-found",TwSlotReader.FindList(&manager,static _=>null,out _,out _,out _,out _));
        wrapper.Component->OwnerNode=null;
        Assert.Equal("list-owner",TwSlotReader.FindList(&manager,Resolve,out _,out _,out _,out _));
        wrapper.Type=(NodeType)999;
        Assert.Equal("list-not-found",TwSlotReader.FindList(&manager,Resolve,out _,out _,out _,out _));
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(2u)]
    public void Live_tw_labels_distinguish_complete_and_empty_slots(uint area)
    {
        var labels=new TwSaveLabels("從頭開始",null,null);
        Assert.True(TwRowPolicy.Select(area,0,false,labels,[Node("存檔1"),Node("100層"),Node("70級"),Node("機工士"),Node("團滅次數：0")],out var completed,out _));
        Assert.False(completed.Empty || completed.Enterable);
        Assert.True(TwRowPolicy.Select(area,1,false,labels,[Node("存檔2"),Node("從頭開始")],out var blank,out _));
        Assert.True(blank.Empty && blank.Enterable);
        Assert.True(TwRowPolicy.Select(area,0,false,labels,[Node("存檔1"),Node("從頭開始")],out var first,out _));
        Assert.True(first.Empty && first.Enterable);
        Assert.False(TwRowPolicy.Select(area,0,false,labels,[Node("存檔2"),Node("從頭開始")],out _,out _));
        Assert.False(TwRowPolicy.Select(area,0,false,labels,[Node("存檔1")],out _,out _));
        Assert.False(TwRowPolicy.Select(area,1,false,labels,[Node("存檔2"),Node("從頭開始"),Node("1層")],out _,out _));
    }

    [Theory]
    [InlineData("+99")]
    [InlineData("+99/+99")]
    [InlineData("積分 1234")]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("11")]
    [InlineData("第0層")]
    [InlineData("第101層")]
    [InlineData("第11層 99")]
    [InlineData("11層～20層")]
    [InlineData("第1 1層")]
    [InlineData("失敗")]
    [InlineData("載入中…")]
    [InlineData("")]
    public void Never_infer_progress_from_counts_or_partial_labels(string s)
    {
        Assert.False(TwRowPolicy.Select(2,0,false,Labels,[Node(s)],out _,out _));
    }

    [Theory]
    [InlineData("第11層")]
    [InlineData("第１１層")]
    [InlineData(" 第 11 層 ")]
    [InlineData("第11层")]
    [InlineData("11層")]
    [InlineData("Floor 11")]
    [InlineData("B11F")]
    public void Progress_needs_explicit_floor_semantics(string s)
    {
        Assert.True(TwRowPolicy.Select(2,0,false,new("無存檔",null,null),[Node(s),Node("+99",7),Node("積分 1234"),Node(s)],out var row,out _));
        Assert.Equal(11,row.StartFloor);
        Assert.True(row.Enterable && !row.Empty);
        Assert.False(string.IsNullOrEmpty(row.RowFingerprint));
        Assert.False(TwRowPolicy.Select(2,1,false,Labels,[Node(s),Node("第21層")],out _,out _));
        Assert.False(TwRowPolicy.Select(2,0,false,Labels,[Node(s),Node("無存檔")],out _,out _));
    }

    [Fact]
    public void Empty_label_is_local_and_required_even_for_occupied_rows()
    {
        Assert.False(TwRowPolicy.Select(2,0,false,new("",null,null),[Node("第11層")],out _,out _));
        Assert.False(TwRowPolicy.Select(2,0,false,new("0",null,null),[Node("0")],out _,out _));
        Assert.False(TwRowPolicy.Select(2,0,false,Labels,[Node("無存檔"),Node("+99")],out _,out _));
        Assert.True(Row(0,"無存檔").Empty);
        Assert.False(Row(0,"無存檔",false).Enterable);
        Assert.Equal(191,Row(1,"第191層",area:1).StartFloor);
        Assert.False(Row(1,"第100層").Enterable);
        Assert.False(Row(0,"第11層",false).Enterable);
        foreach(string status in new[]{"完成","失敗"}) {
            var item=Row(0,"第11層",tag:status);
            Assert.False(item.Enterable || item.Empty);
        }
        Assert.True(TwRowPolicy.Select(2,1,false,new("無存檔",null,null),[Node("第11層"),Node("已鎖定")],out var locked,out _));
        Assert.False(locked.Empty || locked.Enterable);
        var full=new[]{Row(0,"第11層"),Row(1,"第11層")};
        Assert.DoesNotContain(full,s=>s.Empty&&s.Enterable);
        Assert.False(SavedClimbPolicy.Match(full,11,null,100,out _,out _));
        Assert.True(SavedClimbPolicy.Match(full,11,1,100,out var index,out _));
        Assert.Equal(1,index);
    }

    [Fact]
    public void Failure_cannot_be_entered_but_its_own_confirmed_deletion_list_can_select_it()
    {
        var blank = new[]{Row(0,"無存檔"),Row(1,"第51層")};
        var proof = CreatedSaveProof.AfterSelection(2,0,1,7,23,blank,true)!;
        Assert.True(proof.ConfirmDuty(2,1,(7,23),true));
        bool Allowed(bool delete, bool disabled, params string[] tags)
        {
            var nodes = new[]{Node("第1層")}.Concat(tags.Select(t=>Node(t,33))).ToArray();
            Assert.True(TwRowPolicy.Select(2,0,disabled,Labels,nodes,out var slot,out _,deleteList:delete));
            return proof.CanSelect(2,0,[slot,blank[1]],(7,23));
        }
        Assert.False(Allowed(false,false,"失敗"));
        Assert.True(Allowed(true,false,"失敗"));
        Assert.False(Allowed(true,true,"失敗"));
        Assert.False(Allowed(true,false,"完成"));
        Assert.False(Allowed(true,false,"失敗","已鎖定"));
        Assert.False(Allowed(true,false,"失敗","完成"));
        Assert.False(Allowed(true,false,"失敗","無法進入"));
        Assert.False(Allowed(true,false,"已失敗")); // fallback text alone is not authoritative
    }

    [Fact]
    public void Plain_text_requires_valid_bounded_utf8_and_structured_payloads()
    {
        Assert.True(TwRowReader.Plain("第11層"u8,out var floor)); Assert.Equal("第11層",floor);
        Assert.False(TwRowReader.Plain([0xFF,0xC0],out _));
        Assert.False(TwRowReader.Plain([2,0x13,0xFF],out _));
        Assert.False(TwRowReader.Plain([0x30,0,0x30],out _));
        Assert.False(TwRowReader.Plain(new byte[1025],out _));
    }

    private static void Put(Utf8String* text,byte* bytes,string s)
    {
        int n=Encoding.UTF8.GetBytes(s,new Span<byte>(bytes,96));
        bytes[n]=0;
        text->StringPtr=bytes;
        text->BufSize=96;
        text->BufUsed=n+1;
        text->StringLength=n;
    }

    [Theory]
    [InlineData(1005)]
    [InlineData(10000)]
    public void Actual_api13_structs_nested_component_counter_and_non_seven_text(int kind)
    {
        AtkComponentListItemRenderer row=default;
        AtkComponentNode wrapper=default;
        AtkComponentBase component=default;
        AtkCounterNode counter=default;
        AtkTextNode text=default;
        row.ListItemIndex=0;
        wrapper.Type=(NodeType)kind;
        wrapper.NodeFlags=NodeFlags.Visible;
        wrapper.NodeId=7;
        wrapper.Component=&component;
        component.OwnerNode=&wrapper;
        AtkResNode** outer=stackalloc AtkResNode*[1];
        outer[0]=(AtkResNode*)&wrapper;
        row.UldManager.NodeList=outer;row.UldManager.NodeListCount=1;
        AtkResNode** nested=stackalloc AtkResNode*[2];
        nested[0]=(AtkResNode*)&counter;
        nested[1]=(AtkResNode*)&text;
        component.UldManager.NodeList=nested;component.UldManager.NodeListCount=2;
        counter.NodeId=17;counter.Type=NodeType.Counter;counter.NodeFlags=NodeFlags.Visible;
        text.NodeId=35;text.Type=NodeType.Text;text.NodeFlags=NodeFlags.Visible;
        byte* first=stackalloc byte[96];byte* second=stackalloc byte[96];
        Put(&counter.NodeText,first,"+99");
        Put(&text.NodeText,second,"第11層");
        HashSet<nint> prior=new();
        var scan=new TwRowReader(prior);
        Assert.True(scan.Capture(&row,0),scan.Error);
        Assert.Equal(2,scan.Texts.Count);
        Assert.True(TwRowPolicy.Select(2,0,false,Labels,scan.Texts,out var slot,out _));
        Assert.Equal(11,slot.StartFloor);
        Assert.False(new TwRowReader(prior).Capture(&row,0));
        Assert.False(new TwRowReader(new()).Capture(&row,1));
        Put(&counter.NodeText,first,"第21層");
        Put(&text.NodeText,second,"playersecret");
        scan=new TwRowReader(new());
        Assert.True(scan.Capture(&row,0));
        Assert.True(TwRowPolicy.Select(2,0,false,Labels,scan.Texts,out var other,out _));
        Assert.Equal(21,other.StartFloor);
        Assert.DoesNotContain("playersecret",JsonSerializer.Serialize(scan.Diagnostic(Labels)));
        Assert.DoesNotContain("playersecret",other.Identity);
        AtkResNode hidden=default;
        hidden.Type=NodeType.Res;
        text.ParentNode=&hidden;
        Put(&text.NodeText,second,"無存檔");
        scan=new TwRowReader(new());
        Assert.True(scan.Capture(&row,0));
        Assert.Single(scan.Texts);
        Assert.True(TwRowPolicy.Select(2,0,false,Labels,scan.Texts,out var visible,out _));
        Assert.False(visible.Empty);
        text.ParentNode=null;
        text.NodeText.BufUsed=4096;
        Assert.False(new TwRowReader(new()).Capture(&row,0));
        nested[1]=(AtkResNode*)&wrapper;
        Assert.False(new TwRowReader(new()).Capture(&row,0));
        row.UldManager.NodeListCount=97;
        Assert.False(new TwRowReader(new()).Capture(&row,0));
    }

    [Fact]
    public void Cyclic_and_deep_children_return_unknown_without_following_root_siblings()
    {
        AtkComponentListItemRenderer row=default;
        AtkResNode* children=stackalloc AtkResNode[12];
        AtkResNode** roots=stackalloc AtkResNode*[1];
        row.UldManager.NodeListCount=1; row.UldManager.NodeList=roots;
        roots[0]=children;
        for(int i=0;i<12;i++)children[i]=new AtkResNode{Type=NodeType.Res,NodeFlags=NodeFlags.Visible};
        children[0].NextSiblingNode=(AtkResNode*)1;
        Assert.True(new TwRowReader(new()).Capture(&row,0));
        children[0].ChildNode=&children[1];children[1].ParentNode=children;
        children[1].PrevSiblingNode=&children[1];
        Assert.False(new TwRowReader(new()).Capture(&row,0));
        children[1].PrevSiblingNode=null;
        for(int i=1;i<11;i++){children[i].ChildNode=&children[i+1];children[i+1].ParentNode=&children[i];}
        Assert.False(new TwRowReader(new()).Capture(&row,0));
        roots[0]=(AtkResNode*)1;
        Assert.False(new TwRowReader(new()).Capture(&row,0));
    }

    [Fact]
    public void Stability_includes_context_identity_and_both_rows()
    {
        Assert.False(DeepDungeonUi.ClickSaveSlotForEntry(0));
        Assert.False(DeepDungeonUi.ClickSaveSlotForDelete(0));
        var gate=new TwStableRows();
        var rows=new[]{Row(0,"第11層"),Row(1,"無存檔")};
        bool Read(long ms,ulong actor=1,bool delete=false)=>gate.Observe(1,2,3,2,delete,actor,rows,ms);
        Assert.False(Read(0)); Assert.False(Read(0)); Assert.True(Read(200));
        rows[0]=Row(0,"第11層",tag:"其他");
        Assert.False(Read(208));Assert.True(Read(400));
        Assert.False(Read(410,2));Assert.False(Read(710,2,true));
        Assert.True(Read(920,2,true));Assert.False(Read(8000,2,true));
        gate.Reset();Assert.False(Read(8100,2,true));
        Assert.True(SaveReadWait.HoldList(false,true,true,false,false));
        Assert.True(SaveReadWait.HoldList(false,true,true,true,false));
        Assert.False(SaveReadWait.HoldList(false,true,true,true,true));
        Assert.False(SaveReadWait.HoldList(true,true,true,false,false));
        var wait=new SaveReadWait();
        Assert.False(wait.Expired(20));Assert.False(wait.Expired(20019));Assert.True(wait.Expired(20020));
        wait.Clear();Assert.False(wait.Expired(90000));
    }

    [Fact]
    public void New_save_entry_exit_cleanup_and_second_cycle_require_a_fresh_receipt()
    {
        var plan=new FarmingPlan(FarmingMode.Hoard,SaveUse.Create,1,2,false,true,true,true,true){DungeonId=2};
        var session=new FarmingSession(plan);
        var blank=new[]{Row(0,"無存檔"),Row(1,"第51層",tag:"別的存檔")};
        var after=new[]{Row(0,"第11層",tag:"新建"),blank[1]};
        for(int run=0;run<2;run++){
            Assert.Null(CreatedSaveProof.Get(session));
            Assert.Null(CreatedSaveProof.AfterSelection(2,0,1,7,23,blank,false));
            Assert.Null(CreatedSaveProof.AfterSelection(2,1,1,7,23,blank,true));
            var proof=CreatedSaveProof.AfterSelection(2,0,1,7,23,blank,true)!;
            Assert.False(proof.CanSelect(2,0,after,(7,23)));
            Assert.False(proof.ConfirmDuty(2,1,(7,23),false));
            Assert.False(proof.ConfirmDuty(1,1,(7,23),true));
            Assert.True(proof.ConfirmDuty(2,1,(7,23),true));
            Assert.True(session.BindCreatedSave(0));
            CreatedSaveProof.Remember(session,proof);
            Assert.Same(proof,CreatedSaveProof.Get(session));
            var result=new FarmingAttemptResult(1,true,false,true,false);
            var decision=FarmingSessionPolicy.Decide(plan,result);
            Assert.True(decision.CountCycle && decision.DeleteOwnedSave);
            Assert.False(proof.CanSelect(2,0,after,(8,23)));
            Assert.False(proof.CanSelect(2,0,after,(7,31)));
            Assert.False(proof.CanSelect(2,1,after,(7,23)));
            Assert.False(proof.CanSelect(2,0,[after[0],Row(1,"第51層",tag:"不同")],(7,23)));
            Assert.False(proof.CanSelect(2,0,[Row(0,"第21層"),blank[1]],(7,23)));
            Assert.True(proof.CanSelect(2,0,after,(7,23)));
            Assert.Null(OwnedSavePolicy.ValidateForDeletion(after,0,1,session.Source.Pinned));
            Assert.True(proof.Matches(2,0,blank,(7,23)));
            proof.Consume();session.ConfirmOwnedSaveDeleted();session.CompleteAttempt(result,decision,0);
            Assert.False(proof.CanSelect(2,0,after,(7,23)));
            Assert.Equal(1,session.NextFloor);
        }
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(2u)]
    [InlineData(3u)]
    [InlineData(4u)]
    public void Entry_dispatch_and_exit_policies_allow_two_complete_hunt_cycles_only_on_matching_evidence(uint area)
    {
        var session=new FarmingSession(new FarmingPlan(FarmingMode.Hoard,SaveUse.Create,1,2,false,true,true,true,true){DungeonId=area});
        var loops=new MultiLoopDriver(2,false);
        var initial=new[]{Row(0,"第11層",area:area),Row(1,"無存檔",area:area)};
        for(int run=0;run<2;run++)
        {
            Assert.Equal(FarmingEntryAction.Enter,session.DecideEntry(new(true,false,0,0),area).Action);
            var read=new TwStableRows();
            var dispatch=new EntryDispatchGate();
            var facts=new EntryFacts(false,false,0,0,EntryUiKind.EntranceMenu,false,false,false,true);
            EntryAction Step(EntryFacts f)=>EntryUiPolicy.Decide(f,area,1,true).Action;
            Assert.Equal(EntryAction.OpenSaves,Step(facts));
            Assert.Equal(EntryAction.Wait,Step(facts with{Ui=EntryUiKind.Incomplete}));
            Assert.False(read.Observe(1,1,1,area,false,72,initial,100));
            Assert.True(read.Observe(1,1,1,area,false,72,initial,300));
            dispatch.Observe("same-list",300);
            Assert.False(dispatch.CanDispatch(400));
            Assert.True(dispatch.CanDispatch(460));
            Assert.Equal(EntryAction.SelectSave,Step(facts with{ Ui=EntryUiKind.ReadSaves }));
            var empty=Assert.Single(initial,r=>r.Empty && r.Enterable);
            var proof=CreatedSaveProof.AfterSelection(area,empty.Index,1,72,31,initial,true)!;
            dispatch.RecordDispatch(460,new("SelectSave","dialog"));
            Assert.False(dispatch.CanDispatch(461,true));
            Assert.Equal(EntryAction.Wait,Step(facts with{Ui=EntryUiKind.DutyConfirmation,QueueMatches=true}));
            var selected=facts with{ SourceSelected=true };
            Assert.Equal(EntryAction.SelectFixedParty,Step(selected with{Ui=EntryUiKind.PartyChoice}));
            Assert.Equal(EntryAction.Confirm,Step(selected with{Ui=EntryUiKind.SoloConfirmation}));
            Assert.Equal(EntryAction.SelectFloor,Step(selected with{Ui=EntryUiKind.FloorChoice}));
            var queued=selected with{Ui=EntryUiKind.DutyConfirmation, QueuePending=true};
            Assert.Equal(EntryAction.Wait,Step(queued));
            Assert.Equal(EntryAction.Commence,Step(queued with{ QueueMatches=true }));
            var entered=selected with{Ui=EntryUiKind.None,InDuty=true,DungeonId=area,Floor=1};
            Assert.Equal(EntryAction.Wait,Step(entered with{Transitioning=true}));
            Assert.Equal(EntryAction.Conflict,Step(entered with{Floor=11}));
            Assert.Equal(EntryAction.Conflict,Step(entered with{DungeonId=0}));
            Assert.Equal(EntryAction.Complete,Step(entered));
            Assert.True(proof.ConfirmDuty(area,1,(72,31),true));
            Assert.True(session.BindCreatedSave(empty.Index));
            CreatedSaveProof.Remember(session,proof);
            var exit=new ExitFacts(false,true,false,false,true,ExitUiKind.None);
            Assert.Equal(ExitAction.Wait,ExitUiPolicy.Decide(exit,true));
            exit=exit with{InCombat=false};
            Assert.Equal(ExitAction.RequestDutyExit,ExitUiPolicy.Decide(exit,true));
            Assert.Equal(ExitAction.ConfirmDutyExit,ExitUiPolicy.Decide(exit with {Ui=ExitUiKind.DutyConfirmation},true));
            Assert.Equal(ExitAction.LeaveResult,ExitUiPolicy.Decide(exit with {Ui=ExitUiKind.Result},true));
            Assert.Equal(ExitAction.Wait,ExitUiPolicy.Decide(exit with {InDuty=false,Transitioning=true},true));
            Assert.Equal(ExitAction.Complete,ExitUiPolicy.Decide(exit with {InDuty=false,AtEntrance=true},true));
            var result=new FarmingAttemptResult(1,true,false,true,false);
            var decision=FarmingSessionPolicy.Decide(session.Plan,result);
            Assert.True(decision.DeleteOwnedSave && decision.CountCycle);
            var current=new[]{initial[0],Row(1,"第11層",area:area)};
            Assert.False(proof.CanSelect(area,0,current,(72,31)));
            Assert.True(proof.CanSelect(area,1,current,(72,31)));
            Assert.True(proof.Matches(area,1,initial,(72,31)));
            Assert.True(DungeonCatalog.TryGetByDungeonId(area,out var dungeon));
            Assert.True(CreatedSaveProof.CanPollCleanup(session,null));
            var cleanup=new GenericDeleteSaveFlow(dungeon,1){Proof=proof};
            Assert.True(CreatedSaveProof.CanPollCleanup(session,cleanup));
            Assert.False(cleanup.AcceptEmpty(current,(72,31),500));
            Assert.False(cleanup.AcceptEmpty(initial,(72,21),501));
            Assert.False(cleanup.AcceptEmpty(initial,(75,31),502));
            Assert.False(cleanup.AcceptEmpty([Row(0,"第21層",area:area),initial[1]],(72,31),503));
            Assert.False(proof.Consumed);
            Assert.True(cleanup.AcceptEmpty(initial,(72,31),510));
            Assert.True(proof.Consumed);
            Assert.Null(CreatedSaveProof.Get(session));
            Assert.False(CreatedSaveProof.CanPollCleanup(session,null));
            Assert.False(CreatedSaveProof.CanPollCleanup(session,new GenericDeleteSaveFlow(dungeon,1){Proof=proof}));
            Assert.False(cleanup.AcceptEmpty(initial,(72,31),515));
            // The addon closes over several frames; polling may only finish this flow.
            foreach(var elapsed in new long[]{1,200,400,900})
            {
                Assert.True(CreatedSaveProof.CanPollCleanup(session,cleanup));
                Assert.False(proof.CanSelect(area,1,current,(72,31)));
                var step=GenericDeleteSaveFlow.Closing(elapsed,false,elapsed<200,true,elapsed<900);
                Assert.Equal(elapsed<200 ? GenericDeleteSaveFlow.ClosingStep.CloseList :
                    elapsed<900 ? GenericDeleteSaveFlow.ClosingStep.CloseMenu :
                    GenericDeleteSaveFlow.ClosingStep.Done,step);
            }
            session.ConfirmOwnedSaveDeleted();session.CompleteAttempt(result,decision,0);
            Assert.False(CreatedSaveProof.CanPollCleanup(session,cleanup));
            Assert.Equal(run==1,loops.ShouldStopAfterCurrentRun());
            loops.IncrementLoop();
        }
        Assert.Equal(2,loops.CompletedLoops);
    }

    [Fact]
    public void Verified_cleanup_waits_for_modals_and_rejects_other_windows_or_timeout()
    {
        Assert.Equal(GenericDeleteSaveFlow.ClosingStep.Wait,GenericDeleteSaveFlow.Closing(800,true,true,true,true));
        Assert.Equal(GenericDeleteSaveFlow.ClosingStep.Wait,GenericDeleteSaveFlow.Closing(399,false,false,false,false));
        Assert.Equal(GenericDeleteSaveFlow.ClosingStep.Stop,GenericDeleteSaveFlow.Closing(600,false,true,false,true));
        Assert.Equal(GenericDeleteSaveFlow.ClosingStep.Stop,GenericDeleteSaveFlow.Closing(10000,true,false,false,false));
    }

    [Fact]
    public void HoH_full_list_with_1_and_11_does_not_authorize_cleanup_on_a_new_start()
    {
        var session=new FarmingSession(new FarmingPlan(FarmingMode.Hoard,SaveUse.Create,1,2,false,true,true,true,true){DungeonId=2});
        var occupied=new[]{Row(0,"1層",tag:"戰士"),Row(1,"11層",tag:"戰士")};
        foreach(var i in new[]{0,1})
        {
            Assert.Null(CreatedSaveProof.AfterSelection(2,i,1,72,21,occupied,true));
            Assert.True(session.BindCreatedSave(i));
            Assert.False(CreatedSaveProof.CanPollCleanup(session,null));
        }
        Assert.False(string.IsNullOrWhiteSpace(DungeonEntryController.NoFreeSlotReason(session.Plan,1,occupied)));
    }

    [Fact]
    public void Progression_reentry_and_checkpoint_cannot_adopt_a_different_save()
    {
        var first=new[]{Row(0,"無存檔"),Row(1,"無存檔")};
        var proof=CreatedSaveProof.AfterSelection(2,0,1,19,31,first,true)!;
        Assert.True(proof.ConfirmDuty(2,1,(19,31),true));
        var plan=new FarmingPlan(FarmingMode.DeepProgression,SaveUse.Create,1,1,false,false,true,true,true){DungeonId=2};
        var s=new FarmingSession(plan);
        var state=new FarmingAttemptResult(1,true,false,false,false);
        Assert.True(s.BindCreatedSave(0));
        CreatedSaveProof.Remember(s,proof);
        s.CompleteAttempt(state,FarmingSessionPolicy.Decide(plan,state),0);
        Assert.Equal(11,s.NextFloor);
        var next=new[]{Row(0,"第11層",tag:"機工士"),first[1]};
        Assert.True(s.PrepareSource().Observe(next,out var pinned,out _));
        var checkpoint=new object();
        Assert.True(proof.Continue(11,next,(19,31),false));
        CreatedSaveProof.Pause(s,checkpoint);
        var handoff=new FarmingSession(plan);
        handoff.RestoreCheckpoint(pinned,0,19,()=>null,_=>{});
        Assert.False(CreatedSaveProof.Restore(handoff,new object()));
        Assert.True(CreatedSaveProof.Restore(handoff,checkpoint));
        var resumedProof=CreatedSaveProof.Get(handoff)!;
        Assert.False(resumedProof.Continue(11,next,(19,25),true));
        Assert.True(resumedProof.Continue(11,next,(19,31),true));
        Assert.True(resumedProof.ConfirmDuty(2,11,(19,31),true));
        Assert.True(resumedProof.CanSelect(2,0,[Row(0,"第21層",tag:"機工士"),first[1]],(19,31)));
        var modified=new FarmingSession(plan);
        modified.RestoreCheckpoint(pinned with{RowFingerprint="different"},0,19,()=>null,_=>{});
        Assert.False(CreatedSaveProof.Restore(modified,checkpoint));
        Assert.True(proof.Continue(11,next,(19,31),true));
        Assert.False(proof.CanSelect(2,0,next,(19,31)));
        Assert.True(proof.ConfirmDuty(2,11,(19,31),true));
        Assert.False(proof.CanSelect(2,0,[Row(0,"第21層",tag:"其他職業"),first[1]],(19,31)));
        var resumed=new FarmingSession(plan);
        resumed.RestoreCheckpoint(pinned,0,19,()=>null,_=>{});
        Assert.False(resumed.PrepareSource().Observe([pinned with{RowFingerprint="changed"},first[1]],out _,out _));
        Assert.True(resumed.PrepareSource().Observe(next,out _,out _));
        Assert.Null(CreatedSaveProof.Get(resumed));
    }
}
#endif
