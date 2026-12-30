#nullable enable
using System;
using System.Linq;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Runtime;
using Xunit;
using Kind = DeepDungeon.Fsd.Core.EntryUiKind;

namespace FsdInteractionChecks;

public sealed class EntryCrashRecoveryTests
{
    private static readonly SaveSlotSnapshot Empty = new(0,true,0,"empty");
    private static readonly SaveSlotSnapshot Other = new(1,false,91,"91","other");
    private static readonly EntryUiObservation List = new(Kind.ReadSaves,"DeepDungeonSaveData",1,145,
        "list:145",Slots:[Empty,Other]);
    private static EntryUiObservation Window(Kind kind, ushort id = 144) =>
        new(kind,kind switch
        {
            Kind.EntranceMenu=>"DeepDungeonMenu",
            Kind.PartyChoice or Kind.FloorChoice=>"SelectString",
            Kind.FixedPartyConfirmation or Kind.SoloConfirmation=>"SelectYesno",
            Kind.SoloExplanation=>"Talk",
            Kind.DutyConfirmation=>"ContentsFinderConfirm",
            _=>""
        },2,id,$"{kind}:{id}",0);

    private static EntryAction Decide(EntryResponseGuard guard, EntryUiObservation ui, uint dungeon=1, bool create=true) =>
        EntryUiPolicy.Decide(new EntryFacts(false,false,0,0,ui.Kind,guard.SelectionSent,
            ui.QueuePending,ui.QueueMatches,true),dungeon,1,create).Action;

    private static long Accept(EntryResponseGuard guard, long now, EntryUiObservation ui, EntryAction action, uint area=1)
    {
        Assert.Equal(EntryProgress.Stabilizing,guard.Observe(ui,false,now));
        Assert.Equal(EntryProgress.Stabilizing,guard.Observe(ui,false,now+100));
        int settle = ui.Kind is Kind.PartyChoice or Kind.FloorChoice ? 400 : 200;
        Assert.Equal(EntryProgress.Continue,guard.Observe(ui,false,now+settle));
        Assert.Equal(action,Decide(guard,ui,area));
        Assert.True(EntryResponseGuard.SameWindow(ui,ui with {}));
        guard.Submitted(ui.Kind,now+settle);
        return now+settle;
    }

    // CN 1.0.3.6 and 1.0.4.1. Slot zero stayed empty in addon 145.
    // The other slot held a 91F save in the first incident and was empty in the second.
    [Theory]
    [InlineData(1313,true)]
    [InlineData(1225,false)]
    public void Palace_reentry_does_not_repeat_the_recorded_slot_dispatch(int delay,bool otherSave)
    {
        var list=List with { Slots = [Empty,otherSave ? Other : Empty with {Index=1}] };
        var guard = new EntryResponseGuard();
        Accept(guard,0,Window(Kind.EntranceMenu),EntryAction.OpenSaves);
        long selected=Accept(guard,1250,list,EntryAction.SelectSave);
        // The old 1200 ms cooldown plus offered-action check alone would admit this.
        var legacy=new EntryDispatchGate();
        legacy.Observe("same",0);
        legacy.RecordDispatch(selected,new("SelectSave","dialog"));
        Assert.True(delay>=1200 && legacy.CanDispatch(selected+delay,true));

        Assert.Equal(EntryProgress.AwaitingResponse,guard.Observe(list,false,selected+delay));
        Assert.Equal("already-sent",guard.Reason);
        Assert.True(guard.SelectionSent);
        var party = Window(Kind.PartyChoice);
        long clicked=Accept(guard,selected+delay+125,party,EntryAction.SelectFixedParty);
        Assert.Equal(EntryProgress.AwaitingResponse,guard.Observe(party,false,clicked+1205));
        long confirmed=Accept(guard,clicked+1400,Window(Kind.FixedPartyConfirmation,147),EntryAction.Confirm);
        Assert.Equal(EntryProgress.AwaitingResponse,guard.Observe(list,false,confirmed+100));
        Accept(guard,confirmed+300,Window(Kind.FloorChoice),EntryAction.SelectFloor);
        Assert.Equal(EntryProgress.Continue,guard.Observe(Window(Kind.None),true,confirmed+30000));
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(2u)]
    [InlineData(3u)]
    [InlineData(4u)]
    public void Optional_prompts_are_distinct_even_when_the_same_addon_is_reused(uint area)
    {
        var g=new EntryResponseGuard();
        long t=Accept(g,0,List,EntryAction.SelectSave,area);
        foreach(var (kind,action) in new[]{
            (Kind.PartyChoice,EntryAction.SelectFixedParty),
            (Kind.FixedPartyConfirmation,EntryAction.Confirm),
            (Kind.SoloExplanation,EntryAction.AdvanceExplanation),
            (Kind.SoloConfirmation,EntryAction.Confirm),
            (Kind.FloorChoice,EntryAction.SelectFloor)})
        {
            t=Accept(g,t+100,Window(kind),action,area);
            Assert.Equal(EntryProgress.AwaitingResponse,g.Observe(Window(kind,221),false,t+1230));
            Assert.Equal(EntryProgress.AwaitingResponse,g.Observe(Window(Kind.None),false,t+1330));
            t+=1500;
        }
        var ready=Window(Kind.DutyConfirmation) with { QueuePending=true, QueueMatches=true };
        t=Accept(g,t+50,ready,EntryAction.Commence,area);
        Assert.Equal(EntryProgress.AwaitingResponse,g.Observe(ready,false,t+1200));
        Assert.Equal(EntryProgress.AwaitingResponse,g.Observe(List,false,t+1500));
        Assert.Equal(EntryProgress.Continue,g.Observe(Window(Kind.None),true,t+2000));
        Assert.Equal(EntryAction.Complete,EntryUiPolicy.Decide(
            new EntryFacts(false,true,area,1,Kind.None,g.SelectionSent,false,false,true),area,1,true).Action);
    }

    [Fact]
    public void Disappearances_and_loading_frames_keep_slot_receipt_and_reset_stability()
    {
        var g=new EntryResponseGuard();
        g.Submitted(Kind.ReadSaves,0);
        foreach(var k in new[]{ Kind.Unknown,Kind.None,Kind.EntranceMenu,Kind.Incomplete })
            Assert.Equal(EntryProgress.AwaitingResponse,g.Observe(Window(k),false,100));
        Assert.Equal(EntryProgress.AwaitingResponse,g.Observe(List with {Address=55,AddonId=999,Revision="reopened"},false,1400));
        var party=Window(Kind.PartyChoice);
        Assert.Equal(EntryProgress.Stabilizing,g.Observe(party,false,1500));
        Assert.Equal(EntryProgress.Stabilizing,g.Observe(party,false,1750));
        Assert.Equal(EntryProgress.AwaitingResponse,g.Observe(party with {ConfirmDisabled=true},false,1800));
        Assert.Equal(EntryProgress.Stabilizing,g.Observe(party,false,2000));
        Assert.Equal(EntryProgress.Stabilizing,g.Observe(party,false,2400)); // no third observation yet
        Assert.Equal(EntryProgress.Stabilizing,g.Observe(party,false,2400));
        Assert.Equal(EntryProgress.Stabilizing,g.Observe(party,false,4000)); // rendering gap
        Assert.Equal(EntryProgress.Stabilizing,g.Observe(party,false,4100));
        Assert.Equal(EntryProgress.Continue,g.Observe(party,false,4400));
    }

    [Fact]
    public void Unconfirmed_selection_times_out_without_rearming_or_creating_a_save_claim()
    {
        var g = new EntryResponseGuard();
        var session=new FarmingSession(new(FarmingMode.DeepProgression, SaveUse.Create,1,1,true,false,true,true,false){DungeonId=1});
        g.Submitted(Kind.ReadSaves,100);
        for (int i=1;i<200;i++)
        {
            var frame=i%2==0 ? List with {Revision="changed"+i} : Window(Kind.None);
            Assert.Equal(EntryProgress.AwaitingResponse,g.Observe(frame,false,100+100*i));
        }
        Assert.Equal(EntryProgress.Timeout,g.Observe(List,false,20100));
        Assert.Equal(EntryProgress.Timeout,g.Observe(Window(Kind.PartyChoice),false,21100));
        Assert.Equal(-1,session.OwnedSlot);
        Assert.NotNull(OwnedSavePolicy.ValidateForDeletion([Empty,Other],session.OwnedSlot,1,null));
    }

    [Fact]
    public void Queue_wait_is_not_a_menu_timeout_and_never_rearms_the_list()
    {
        var g = new EntryResponseGuard();
        g.Submitted(Kind.ReadSaves,1);
        var q=Window(Kind.None) with { QueuePending=true,QueueMatches=true };
        for(int t=10;t<=90010;t+=5000)
        {
            Assert.Equal(EntryProgress.Continue,g.Observe(q,false,t));
            Assert.Equal(EntryAction.Wait,Decide(g,q,3,false));
        }
        Assert.Equal(EntryProgress.AwaitingResponse,g.Observe(List,false,90500));
        var ready=Window(Kind.DutyConfirmation) with { QueuePending=true,QueueMatches=true };
        Assert.Equal(EntryProgress.AwaitingResponse,g.Observe(ready with { QueueMatches=false },false,91000));
        Accept(g,91200,ready,EntryAction.Commence,3);
    }

    [Fact]
    public void Final_read_rejects_reused_windows_changed_selection_and_other_slots()
    {
        var menu=Window(Kind.FloorChoice);
        foreach (var changed in new[] {menu with {Kind=Kind.PartyChoice},menu with {Addon="Talk"},
            menu with {Address=3},menu with {AddonId=222},menu with {Choice=1},menu with {Revision="replacement"},
            menu with {ConfirmDisabled=true},menu with {QueuePending=true},menu with {QueueMatches=true}})
            Assert.False(EntryResponseGuard.SameWindow(menu,changed));
        Assert.False(EntryResponseGuard.SameWindow(List,List with {Slots=[Other,Empty]}));
        Assert.False(EntryResponseGuard.SameWindow(List,List with {Slots=[Empty,Other with {Identity="new"}]}));
        Assert.False(EntryResponseGuard.SameWindow(List,List with {Slots=[Empty with {Enterable=false},Other]}));
        Assert.Equal(EntryAction.Wait,Decide(new(),Window(Kind.PartyChoice)));
        Assert.Equal(EntryAction.Wait,Decide(new(),Window(Kind.DutyConfirmation) with { QueueMatches=true }));
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(2u)]
    [InlineData(3u)]
    [InlineData(4u)]
    public void Verified_failure_can_delete_owned_save_then_restart_with_fresh_dispatch_state(uint area)
    {
        var plan=new FarmingPlan(FarmingMode.DeepProgression,SaveUse.Create,1,2,false,false,true,true,false){DungeonId=area};
        var session=new FarmingSession(plan);
        Assert.True(session.BindCreatedSave(0));
        var lost=new FarmingAttemptResult(21,false,true,false,false);
        var retry=FarmingSessionPolicy.Decide(plan,lost);
        Assert.True(retry.DeleteOwnedSave && retry.RecoverFailure);
        Assert.False(retry.CountCycle);
        var own = new SaveSlotSnapshot(0,false,21,"21","self");
        Assert.Null(OwnedSavePolicy.ValidateForDeletion([own,Other],0,21,own));
        Assert.NotNull(OwnedSavePolicy.ValidateForDeletion([own,Other],1,21,own));
        Assert.NotNull(OwnedSavePolicy.ValidateForDeletion([own with {Identity="someone else"},Other],0,21,own));
        session.ConfirmOwnedSaveDeleted();
        session.CompleteAttempt(lost,retry,0);
        Assert.Equal(1,session.NextFloor);
        Assert.Equal(-1,session.OwnedSlot);
        Assert.Equal(1,session.Failures);
        var reentry=new EntryResponseGuard();
        Accept(reentry,0,List,EntryAction.SelectSave,area);
        Assert.Equal(EntryProgress.AwaitingResponse,reentry.Observe(List,false,1500));
        Assert.False(FarmingSessionPolicy.Decide(plan,lost,2).DeleteOwnedSave);
        Assert.False(FarmingSessionPolicy.Decide(plan with {EmergencyTakeover=true},lost).DeleteOwnedSave);
        Assert.False(FarmingSessionPolicy.Decide(plan,lost with {DutyFailed=false}).DeleteOwnedSave);
    }

    [Fact]
    public void Regroup_does_not_age_out_or_erase_an_accepted_slot()
    {
        var g = new EntryResponseGuard();
        g.Submitted(Kind.ReadSaves,0);
        g.PauseForParty();
        Assert.True(g.SelectionSent);
        Assert.Equal(EntryProgress.AwaitingResponse,g.Observe(List,false,65000));
        Assert.Equal(0,g.WaitingMs(65000));
        Accept(g,65100,Window(Kind.PartyChoice),EntryAction.SelectFixedParty);
        Assert.Equal(EntryProgress.AwaitingResponse,g.Observe(List,false,66300));
    }

    [Fact]
    public void Waiting_for_matching_party_after_commence_is_not_a_second_confirmation()
    {
        var g = new EntryResponseGuard();
        g.Submitted(Kind.ReadSaves,0);
        var pop=Window(Kind.DutyConfirmation) with {QueuePending=true,QueueMatches=true};
        Accept(g,500,pop,EntryAction.Commence);
        var q=Window(Kind.None) with {QueuePending=true,QueueMatches=true};
        for (int i=1;i<=45;i++)
        {
            Assert.Equal(EntryProgress.Continue,g.Observe(q,false,i*1000));
            Assert.Equal(EntryAction.Wait,Decide(g,q,2,false));
        }
        Assert.Equal(EntryProgress.AwaitingResponse,g.Observe(pop,false,46000));
        Assert.Equal(EntryProgress.Continue,g.Observe(Window(Kind.None),true,47000));
    }

    [Fact]
    public void Existing_saves_skip_party_choices_and_require_real_submission_before_owning_a_queue()
    {
        var g=new EntryResponseGuard();
        var queued=Window(Kind.DutyConfirmation) with { QueuePending=true,QueueMatches=true };
        Assert.Equal(EntryAction.Wait,Decide(g,queued,3,false));
        var old=List with {Slots=[Empty,Other]};
        Assert.Equal(EntryAction.SelectSave,Decide(g,old,3,false));
        Assert.False(g.SelectionSent);
        g.Submitted(Kind.ReadSaves,1000);
        Assert.Equal(EntryProgress.AwaitingResponse,g.Observe(old,false,3400));
        Assert.Equal(EntryAction.Conflict,Decide(g,Window(Kind.PartyChoice),3,false));
        Assert.Equal(EntryAction.Commence,Decide(g,queued,3,false));
    }

    [Fact]
    public void Same_window_id_but_changing_choice_is_not_stable()
    {
        var g=new EntryResponseGuard();
        g.Submitted(Kind.ReadSaves,1);
        var menu=Window(Kind.PartyChoice);
        for (int i=1;i<25;i++)
            Assert.Equal(EntryProgress.Stabilizing,g.Observe(menu with {Choice=i%2},false,i*100));
        g.Interrupt();
        Accept(g,2600,menu,EntryAction.SelectFixedParty);
    }

    [Fact]
    public void Recording_is_visible_on_disk_before_the_native_action_returns()
    {
        var dir=System.IO.Directory.CreateTempSubdirectory("ddh-entry-");
        try
        {
            using var recorder = new DeepDungeon.Fsd.Dalamud.Runtime.DeepDungeonRunRecorder("entry-check","test",dir.FullName);
            recorder.Record("entry-action-begin",new {attempt=1,action="SelectFixedParty",floor=1,sourceSlot=0});
            using var input=new System.IO.FileStream(recorder.FilePath,System.IO.FileMode.Open,
                System.IO.FileAccess.Read,System.IO.FileShare.ReadWrite);
            using var reader=new System.IO.StreamReader(input);
            string text=reader.ReadToEnd();
            Assert.Contains("entry-action-begin",text);
            Assert.Contains("SelectFixedParty",text);
            Assert.DoesNotContain("\"sent\":true",text);
        }
        finally { dir.Delete(true); }
    }
}
