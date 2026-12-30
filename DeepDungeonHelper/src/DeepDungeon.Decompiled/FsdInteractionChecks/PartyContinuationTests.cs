#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class PartyContinuationTests
{
    private static readonly MemberFrame Clear = new(default);
    private static readonly MemberFrame Busy = new(default, "quest");
    private static readonly MemberFrame Menu = new(new(MemberLayer.Menu, 21, true, true, true), "quest", true);
    private static readonly MemberFrame List = new(new(MemberLayer.List, 31, true, true, true), "quest", true);
    private static readonly MemberFrame Talk = new(new(MemberLayer.Talk, 41, true, true, true), "quest", true);
    private static readonly SaveSlotSnapshot Empty = new(0, true, 0, "empty");
    private static readonly SaveSlotSnapshot Other = new(1, true, 0, "empty");
    private static SaveSlotSnapshot Saved(int floor) => new(0, false, floor, floor + "F", "BRD");
    private static readonly DateTime Epoch = DateTime.UnixEpoch;

    private static FarmingPlan Team(uint area = 4, int count = 4)
    {
        var members = Enumerable.Range(1, count).Select(x => (ulong)x).ToArray();
        Assert.True(TeamRoster.TryAssign(members, 2, 1, FixedPartyRole.Member, out var roster, out _));
        return new FarmingPlan(FarmingMode.DeepProgression, SaveUse.Create, 1, 1, false, false, true, true, true)
        {
            DungeonId=area, FixedParty=new(true, FixedPartyRole.Member), MemberIndex=roster.Index,
            MemberCount=roster.Count, TeamRoster=roster.Key
        };
    }

    private static MemberSaveCheck Open(MemberSource source, long now = 0)
    {
        var check = new MemberSaveCheck(source, now);
        Assert.Equal(MemberAction.Interact, check.Next(now, Clear));
        check.Interacted(91, now);
        Assert.Equal(MemberAction.OpenList, check.Next(now+300, Menu));
        check.Requested(Menu.Window.Id, now+300);
        Assert.Equal(MemberAction.Read, check.Next(now+500, List));
        return check;
    }

    private static IReadOnlyList<SaveSlotSnapshot> Drain(MemberSaveCheck check, SaveSlotSnapshot[] rows,
        long t, Action? pending = null)
    {
        Assert.True(check.Capture(rows, t+500));
        Assert.False(check.Take(out _));
        Assert.Equal(MemberAction.Close, check.Next(t+600, List));
        Assert.Equal(MemberAction.Wait, check.Next(t+700, List));
        Assert.Equal(MemberAction.Wait, check.Next(t+800, Clear));
        Assert.Equal(MemberAction.Close, check.Next(t+900, Menu)); // returned a frame later
        Assert.Equal(MemberAction.Wait, check.Next(t+1100, Busy));
        Assert.Equal(MemberAction.Wait, check.Next(t+1300, Clear));
        Assert.Equal(MemberAction.Wait, check.Next(t+1700, Clear));
        Assert.Equal(MemberAction.Wait, check.Next(t+1900, Busy));
        Assert.False(check.Take(out _));
        pending?.Invoke();
        Assert.Equal(MemberAction.Wait, check.Next(t+2000, Clear));
        Assert.Equal(MemberAction.Wait, check.Next(t+2400, Clear));
        Assert.Equal(MemberAction.Done, check.Next(t+2800, Clear));
        Assert.True(check.Take(out var result));
        Assert.False(check.Take(out _));
        return result;
    }

    public static IEnumerable<object[]> Matrix()
    {
        for (uint d=1; d<=4; d++)
            for (int n=2; n<=4; n++)
                foreach (var auto in new[]{true, false}) yield return [d, n, auto];
    }

    [Theory, MemberData(nameof(Matrix))]
    public void TwoSegmentsKeepOneSlotAndRequireAllFreshReplies(uint area, int count, bool auto)
    {
        var plan = Team(area, count);
        var session = new FarmingSession(plan);
        var route = new EntranceRoute(area, 100+area, 5, 1, new(424,89,-772), 0);
        var pre = Open(new(MemberRead.Prepare, area, 1, 1, -1));
        var empty = Drain(pre, [Empty, Other], 0).Where(s=>s.Empty).Select(s=>s.Index).ToHashSet();
        Assert.Equal(2, empty.Count);
        var first = new FarmingAttemptResult(1,true,false,false,false);
        var decision = FarmingSessionPolicy.Decide(plan, first);
        Assert.False(decision.DeleteOwnedSave || decision.CountCycle);
        Assert.Equal(11,decision.NextFloor);
        var bind = Open(new(MemberRead.Bind,area,1,11,-1),10000);
        var rows = Drain(bind, [Saved(11),Other],10000, () =>
        {
            Assert.Equal(-1,session.OwnedSlot);
            Assert.Equal(1,session.NextFloor);
        });
        Assert.True(MemberSaveCheck.TryBind(session,rows,empty,1,11,false,out _));
        Assert.False(MemberSaveCheck.TryBind(session,rows,empty,1,11,false,out _));
        session.CompleteAttempt(first,decision,0);
        Assert.Equal(0,session.OwnedSlot);
        var receipt = new MemberReturn(2,23,area,1,11,0,bind.Npc,bind.Menu,bind.List,12800);
        Assert.True(MemberSaveCheck.CanRecover(receipt,session,12900));

        // Fresh context: a further menu appears before travel can set HandedOff.
        var resume = new MemberSaveCheck(new(MemberRead.Handoff,area,1,11,0),12900,receipt);
        var travel = new EntranceRouteState();
        EntranceStep Step(long now, bool busy) => travel.Next(now,route,route.Zone,auto,false,busy,false,false,
            route.Origin + Vector3.UnitX,route.Origin,false,false);
        Assert.Equal(EntranceStep.Wait, Step(12900,true));
        Assert.Equal(MemberAction.Close,resume.Next(12900, Menu));
        Assert.Equal(MemberAction.Wait,resume.Next(13000, Busy));
        Assert.Equal(MemberAction.Wait,resume.Next(13100, Clear));
        Assert.Equal(MemberAction.Wait,resume.Next(13500, Clear));
        Assert.Equal(MemberAction.Done,resume.Next(13900, Clear));
        Assert.Equal(EntranceStep.Verify, Step(13900,false));
        Assert.Equal(EntranceStep.Ready, Step(14300,false));
        var verify = Open(new(MemberRead.Prepare,area,11,11,0),14400);
        var observed = Drain(verify,[Saved(11),Other],14400);
        Assert.True(session.PrepareSource().Observe(observed,out var selected,out _));
        Assert.Equal(0, selected.Index);
        Assert.Equal(11,selected.StartFloor);
        Assert.False(session.PrepareSource().Observe([Empty,Saved(11) with {Index=1}],out _,out _));

        // First ping was missed. The next ping must belong to the new floor.
        string prefix=TeamLobby.Prefix(plan,11);
        const string nonce="4242424242";
        var now=Epoch.AddSeconds(24);
        Assert.Null(TeamLobbyChat.ReadPayload(TeamLobby.Prefix(plan,1)+"P:"+nonce+"]",prefix));
        var payload=TeamLobbyChat.ReadPayload(prefix+"P:"+nonce+"]",prefix);
        Assert.Equal("P:"+nonce,payload);
        Assert.True(TeamLobby.ChallengeCurrent(now.AddSeconds(-3),now));
        var replies = new Dictionary<ulong,DateTime>();
        Assert.False(TeamLobby.RegisterReply(replies,"R:1212121212",2,1,nonce,now));
        for(ulong member=2;member<=(ulong)count;member++)
        {
            Assert.True(TeamLobby.ReadyCount(replies,now)<plan.MemberCount);
            Assert.True(TeamLobby.RegisterReply(replies,"R:"+payload![2..],member,1,nonce,now));
        }
        Assert.Equal(count-1,TeamLobby.ReadyCount(replies,now));
        Assert.Equal(0,TeamLobby.ReadyCount(replies,now.AddSeconds(18)));
        Assert.False(TeamLobby.ChallengeCurrent(now,now.AddSeconds(12)));
        Assert.False(TeamLobby.ChallengeCurrent(now,now.AddSeconds(-1)));
        var second = first with {EntryFloor=11};
        var again=FarmingSessionPolicy.Decide(plan,second);
        Assert.False(again.DeleteOwnedSave || again.CountCycle);
        session.CompleteAttempt(second,again,0);
        Assert.Equal(21,session.NextFloor);
        Assert.False(MemberSaveCheck.CanRecover(receipt,session,19000));
        var last=Open(new(MemberRead.Prepare,area,21,21,0),24000);
        Assert.True(session.PrepareSource().Observe(Drain(last,[Saved(21),Other],24000),out selected,out _));
        Assert.Equal(0,selected.Index);
        Assert.Equal(21,selected.StartFloor);
    }

    [Fact]
    public void RestExitConfirmationSuppressesOnlyTheObservedMemberDoubleDispatch()
    {
        var receipt = new EntryDispatchReceipt("ConfirmRestExit","transfer","816:False");
        bool Held(FarmingPlan plan, long elapsed, ExitAction action = ExitAction.ApproachRestExit, string area = "816:False") =>
            DungeonExitController.AwaitMemberTransfer(plan, action, receipt, area, elapsed);
        Assert.True(Held(Team(),1159));
        Assert.False(Held(Team(),2500));
        Assert.False(Held(Team(),1159,ExitAction.Complete));
        Assert.False(Held(Team(),1159,area:"other"));
        Assert.False(Held(Team() with {FixedParty=new(true,FixedPartyRole.Leader)},1159));
        Assert.False(Held(Team() with {Mode=FarmingMode.Hoard},1159));
        Assert.False(Held(Team() with {Mode=FarmingMode.SpeedLeveling},1159));
    }

    [Fact]
    public void DeleteIsTheOnlyPathThatRetainsAnOpenList()
    {
        var check=Open(new(MemberRead.Delete,4,1,1,-1));
        Assert.True(check.Capture([Saved(11),Other],500));
        Assert.False(check.Closing);
        Assert.True(check.Take(out var rows));
        var session=new FarmingSession(Team() with { Mode=FarmingMode.Hoard });
        Assert.True(MemberSaveCheck.TryBind(session,rows,[0,1],1,1,true,out _));
        Assert.Equal(0,session.OwnedSlot);
        Assert.False(check.Take(out _));
        Assert.Equal(0,check.Attempts);
        Assert.Null(CreatedSaveProof.Get(session)); // Checking a member save grants no delete receipt.
    }

    [Fact]
    public void PauseUsesValueSnapshotAfterCleanupAndKeepsOriginalPin()
    {
        var session=new FarmingSession(Team(),0);
        var pause=Open(new(MemberRead.Pause,4,1,11,0));
        SaveSlotSnapshot[] native=[Saved(11),Other];
        var rows=Drain(pause,native,0,()=>native[0]=Saved(21));
        Assert.True(session.PrepareSource(11).Observe(rows,out var slot,out _));
        Assert.Equal(11,slot.StartFloor);
        Assert.False(session.PrepareSource(11).Observe([Saved(11) with {Identity="other"},Other],out _,out _));
    }

    [Fact]
    public void WrongOrAmbiguousSaveNeverBinds()
    {
        foreach (var rows in new SaveSlotSnapshot[][] {
            [Empty,Other], [Saved(1),Other], [Saved(21),Other], [Saved(11),Saved(11) with {Index=1}],
            [Saved(11)], [Saved(11),Empty], [Saved(11) with {Enterable=false}, Other], [Saved(11) with {Progress=""},Other] })
        {
            var session=new FarmingSession(Team());
            Assert.False(MemberSaveCheck.TryBind(session,rows,[0,1],1,11,false,out _));
            Assert.Equal(-1,session.OwnedSlot);
        }
        Assert.False(MemberSaveCheck.TryBind(new FarmingSession(Team()),[Saved(11),Other],[1],1,11,false,out _));
    }

    [Theory]
    [InlineData("quest")]
    [InlineData("event")]
    [InlineData("occupied")]
    [InlineData("transition")]
    [InlineData("trade")]
    [InlineData("queue")]
    [InlineData("confirmation")]
    [InlineData("cutscene")]
    [InlineData("combat")]
    [InlineData("other-dialog")]
    public void InteractionWithoutOwnedWindowCannotReleaseRead(string reason)
    {
        var check=Open(new(MemberRead.Bind,4,1,11,-1));
        Assert.True(check.Capture([Saved(11),Other],500));
        for(int t=600;t<15000;t+=100)
            Assert.Equal(MemberAction.Wait,check.Next(t,new(default,reason)));
        Assert.False(check.Take(out _));
        Assert.Equal(MemberAction.Wait,check.Next(15000, Clear));
        Assert.Equal(MemberAction.Wait,check.Next(16900, Clear)); // gap in frame sampling
        Assert.Equal(MemberAction.Wait,check.Next(17300, Clear));
        Assert.Equal(MemberAction.Done,check.Next(17700, Clear));
    }

    [Fact]
    public void UntrustedDialogsAndStaleListAreNeverClicked()
    {
        var check=new MemberSaveCheck(new(MemberRead.Prepare,4,1,1,-1),0);
        foreach(var w in new[]{List,Menu,Talk}) Assert.Equal(MemberAction.Wait,check.Next(0,w));
        Assert.Equal(MemberAction.Interact,check.Next(100,Clear));
        check.Interacted(91,100);
        Assert.Equal(MemberAction.Wait,check.Next(400,List));
        Assert.Equal(MemberAction.Wait,check.Next(500,Talk with {NpcVerified=false}));
        Assert.Equal(MemberAction.Advance,check.Next(600,Talk));
        var closing=Open(new(MemberRead.Bind,4,1,11,-1));
        Assert.True(closing.Capture([Saved(11),Other],500));
        foreach (var frame in new[] { Menu with {NpcVerified=false}, Talk with {NpcVerified=false},
            List with {Window=List.Window with {Id=99}}, List with {Window=List.Window with {Ready=false}},
            Menu with {Window=Menu.Window with {TextMatches=false}}, Menu with {Window=Menu.Window with {AreaMatches=false}},
            List with {Window=List.Window with {AreaMatches=false}}, List with {Window=List.Window with {TextMatches=false}},
            Talk with {Block="confirmation"}, List with {Block="queue"}, Menu with {Block="trade"},
            Menu with {Block="cutscene"}, Talk with {Window=Talk.Window with {TextMatches=false}} })
            Assert.Equal(MemberAction.Wait,closing.Next(1200,frame));
        Assert.Equal(0,closing.Attempts);
        Assert.Equal(MemberAction.Close,closing.Next(1400,Talk));
    }

    [Fact]
    public void RefusedCloseRetriesAreThrottledAndTimeOutWithoutBinding()
    {
        var check=Open(new(MemberRead.Bind,4,1,11,-1));
        Assert.True(check.Capture([Saved(11),Other],500));
        int closes=0;
        for(int t=600; t<30500;t+=100)
        {
            var action=check.Next(t,List);
            Assert.True(action is MemberAction.Wait or MemberAction.Close);
            if (action==MemberAction.Close) closes++;
        }
        Assert.InRange(closes,2,12);
        Assert.Equal(MemberAction.Stop,check.Next(30500,List));
        Assert.False(check.Take(out _));
    }

    [Fact]
    public void CancellationAndSourceChangesCannotCommitOrLeakIntoAnotherRound()
    {
        foreach (var frame in new[]{Clear with {Cancelled=true},Clear with {SourceChanged=true}})
        {
            var check=Open(new(MemberRead.Bind,4,1,11,-1));
            Assert.True(check.Capture([Saved(11),Other],500));
            Assert.Equal(MemberAction.Stop,check.Next(600,frame));
            Assert.Equal(MemberAction.Stop,check.Next(1500,Clear));
            Assert.False(check.Take(out _));
        }
        var plan=Team();
        Assert.True(TeamRoster.TryAssign([1,2,3,4],2,1,FixedPartyRole.Member,out var actual,out _));
        Assert.True(MemberSaveCheck.SameTeam(plan,actual));
        Assert.False(MemberSaveCheck.SameTeam(plan with {TeamRoster="changed"},actual));
        Assert.False(MemberSaveCheck.SameTeam(plan with {MemberIndex=1},actual));
        Assert.False(MemberSaveCheck.SameTeam(plan with {Mode=FarmingMode.SpeedLeveling},actual));
        var session=new FarmingSession(plan,0);
        session.CompleteAttempt(new FarmingSessionDecision(false,11,false,false,""),0);
        var token=new MemberReturn(2,23,4,1,11,0,91,21,31,0);
        Assert.False(MemberSaveCheck.CanRecover(token with {Area=1},session,1000));
        Assert.False(MemberSaveCheck.CanRecover(token with {Slot=1},session,1000));
        Assert.False(MemberSaveCheck.CanRecover(token,session,16000));
        Assert.False(MemberSaveCheck.CanRecover(token with {Menu=0},session,100));
    }
}
