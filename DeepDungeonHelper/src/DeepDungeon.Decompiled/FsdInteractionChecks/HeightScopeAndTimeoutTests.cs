#nullable enable
using System.Reflection;
using Dalamud.Game.Text;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;
using DeepDungeon.Fsd.Runtime;
using NewFolder3;
using Xunit;

namespace FsdInteractionChecks;

[Collection("Batch5StatefulControllers")]
public sealed class HeightScopeAndTimeoutTests
{
    private sealed class Live : IDeepDungeonLiveSnapshotSource
    {
        internal DeepDungeonStateSnapshot State = Mob();
        internal uint Territory = 1107;
        internal bool Available = true;
        public bool TryReadLive(out DeepDungeonStateSnapshot snapshot, out uint territoryId, out string reason)
        {
            snapshot = State;
            territoryId = Territory;
            reason = Available ? "" : "not-in-duty";
            return Available;
        }
    }

    private sealed class Events : IDeepDungeonScopeEvents
    {
        public event Action<uint>? TerritoryChanged;
        public event Action? Login;
        public event Action<int,int>? Logout;
        internal void Leave() => TerritoryChanged?.Invoke(156);
        internal void LogOut() => Logout?.Invoke(0,0);
        internal void LogIn() => Login?.Invoke();
    }

    private static DeepDungeonStateSnapshot Mob() => new(true,true,true,3,81,DeepDungeonFloorKind.Mob,false,5);

    [Theory]
    [InlineData(1,191,607)]
    [InlineData(2,61,774)]
    [InlineData(3,81,1107)]
    [InlineData(4,91,1290)]
    public void Height_requires_matching_live_territory_and_is_revoked_immediately(int dungeon,int floor,int territory)
    {
        var state=Mob() with { DungeonId=(uint)dungeon, Floor=(byte)floor };
        var live=new Live{State=state,Territory=(uint)territory};
        var events=new Events();
        using var service=new DeepDungeonScopeService(true,events,live);
        using var axis=new YAxisAdjustController(new Configuration(),null!,null!,null!,()=>service.HeightOffsetAllowed);
        void Refresh()
        {
            service.Update(in state);
            service.RefreshHeightPermission(in state);
            axis.Update(in state);
        }
        Assert.False(axis.MayApplyOffset);
        Refresh();
        Assert.True(axis.MayApplyOffset);
        events.Leave();
        Assert.False(axis.MayApplyOffset);
        live.Territory=156;
        Refresh();
        Assert.False(axis.MayApplyOffset);
        live.Territory=(uint)territory;
        Refresh();
        Assert.True(axis.MayApplyOffset);
        events.LogOut();
        Assert.False(axis.MayApplyOffset);
        Refresh();
        Assert.False(axis.MayApplyOffset);
        events.LogIn();
        Refresh();
        Assert.True(axis.MayApplyOffset);
        live.Available=false;
        Refresh();
        Assert.False(axis.MayApplyOffset);
        live.Available=true;
        live.State=state with {Floor=(byte)(floor+1)};
        Refresh();
        Assert.False(axis.MayApplyOffset);
        live.State=state;
        Refresh();
        Assert.True(axis.MayApplyOffset);
        service.Dispose();
        Assert.False(axis.MayApplyOffset);
    }

    [Fact]
    public void Automatic_manual_keys_and_lease_release_cannot_arm_height_outside_the_dungeon()
    {
        var setting=new Configuration{ MovementYSubtract=-7, PresetHeight=11, AutoYAxisAdjustment=true };
        using var controller=new YAxisAdjustController(setting,null!,null!,null!,()=>false);
        var outside=new DeepDungeonStateSnapshot(true,false,false,0,0,DeepDungeonFloorKind.Unknown,false,8);
        controller.Update(in outside);
        controller.AcquireTemporaryOffsetLease("combat:raise",-3);
        controller.ReleaseTemporaryZeroOffsetLease("combat:raise");
        typeof(YAxisAdjustController).GetMethod("SetOffset",BindingFlags.NonPublic|BindingFlags.Instance)!
            .Invoke(controller,[11f,true]);
        Assert.Equal(-7f,setting.MovementYSubtract);
        Assert.Equal(0f,controller.ActualYOffset);
        Assert.False(controller.MayApplyOffset);
        Assert.False(YAxisOverlayPolicy.ShouldDraw(-7,false,true));
        Assert.Null(typeof(YAxisAdjustController).GetField("_hook",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(controller));
    }

    [Fact]
    public void Transition_result_and_unavailable_snapshots_fail_closed()
    {
        var live = new Live();
        using var service = new DeepDungeonScopeService(false,liveSource:live);
        foreach (var state in new[]{ Mob(), Mob() with {IsTransitioning=true}, Mob() with {IsValid=false},
            Mob() with { IsInDuty=false }, Mob() with { IsInDeepDungeonTerritory=false },
            Mob() with { Floor=0 }, Mob() with { FloorKind=DeepDungeonFloorKind.Unknown },
            Mob() with { Floor=90,FloorKind=DeepDungeonFloorKind.Boss },
            Mob() with { Floor=100, FloorKind=DeepDungeonFloorKind.Result } })
        {
            live.Territory=state.Floor==100 ? 1108u : 1107u;
            live.State=state;
            service.Update(in state);
            service.RefreshHeightPermission(in state);
            Assert.Equal(state==Mob() || state.Floor==90,service.HeightOffsetAllowed);
        }
    }

    private const string Floor81="正统优雷卡 地下81～90层";
    private const string Timeout="限制时间已到，“正统优雷卡 地下81～90层”任务结束。";
    private const string Template="限制时间已到，“”任务结束。";
    private static DutyTimeoutObservation Detector() =>
        new(new(1107,905,Floor81,60,Template,Template),1000,(7,25),3,1,81);

    private static FarmingPlan Plan(FarmingMode mode=FarmingMode.DeepProgression) =>
        new(mode,SaveUse.Create,1,1,true,false,true,true,false){DungeonId=3};

    [Fact]
    public void Recorded_81_timeout_restarts_the_owned_climb_but_an_unclassified_exit_is_preserved()
    {
        var timer=Detector();
        var plan=Plan();
        var failed=new FarmingAttemptResult(81,false,true,false,false);
        var unknown=failed with { DutyFailed=false };
        var old=FarmingSessionPolicy.Decide(plan,in unknown);
        Assert.False(old.DeleteOwnedSave || old.RecoverFailure);
        Assert.NotEmpty(old.Error);
        Assert.True(DutyTimeoutObservation.Eligible(plan,1,true));
        Assert.True(timer.Observe(XivChatType.SystemMessage,true,Timeout,3601633,1107,3,81,1,(7,25)));
        Assert.False(timer.Observe(XivChatType.SystemMessage,true,Timeout,3601634,1107,3,81,1,(7,25)));
        SaveSlotSnapshot[] rows=[new(0,false,51,"51","other"),new(1,false,81,"81","job")];
        Assert.True(timer.MatchesCleanup(3,1,81,(7,25),rows));
        Assert.Null(OwnedSavePolicy.ValidateForDeletion(rows,1,81,rows[1]));
        var decision=FarmingSessionPolicy.Decide(plan,in failed);
        Assert.True(decision.DeleteOwnedSave && decision.RecoverFailure);
        Assert.False(decision.CountCycle);
        Assert.Equal(1,decision.NextFloor);
        var session=new FarmingSession(plan,1);
        session.ConfirmOwnedSaveDeleted();
        session.CompleteAttempt(in failed,in decision,0);
        Assert.Equal(1,session.Failures);
        Assert.Equal(1,session.ConsecutiveFailures);
        Assert.Equal(-1,session.OwnedSlot);
        Assert.Equal(1,session.NextFloor);
        var third=FarmingSessionPolicy.Decide(plan,in failed,2);
        Assert.False(third.DeleteOwnedSave || third.RecoverFailure);
        Assert.NotEmpty(third.Error);
    }

    [Fact]
    public void Timeout_does_not_authorize_another_slot_character_job_or_advanced_save()
    {
        var timer=Detector();
        SaveSlotSnapshot[] rows=[new(0,true,0,"empty"),new(1,false,81,"81","job")];
        Assert.False(timer.MatchesCleanup(3,1,81,(7,25),rows));
        Assert.True(timer.Observe(XivChatType.SystemMessage,true,Timeout,3601633,1107,3,89,1,(7,25)));
        Assert.False(timer.MatchesCleanup(3,0,81,(7,25),rows));
        Assert.False(timer.MatchesCleanup(3,1,81,(8,25),rows));
        Assert.False(timer.MatchesCleanup(3,1,81,(7,31),rows));
        Assert.False(timer.MatchesCleanup(3,1,91,(7,25),rows));
        Assert.False(timer.MatchesCleanup(3,1,81,(7,25),[rows[1]]));
        Assert.False(timer.MatchesCleanup(3,1,81,(7,25),[rows[1],rows[1]]));
        Assert.False(timer.MatchesCleanup(3,1,81,(7,25),[rows[0],rows[1] with { Empty=true }]));
        Assert.False(timer.MatchesCleanup(3,1,81,(7,25),[rows[0],rows[1] with { Progress="" }]));
        Assert.NotNull(OwnedSavePolicy.ValidateForDeletion(rows,1,81,rows[1] with {Identity="other"}));
        rows[1]=rows[1] with { StartFloor=91 };
        Assert.False(timer.MatchesCleanup(3,1,81,(7,25),rows));
    }

    [Fact]
    public void Chat_spoof_early_message_and_wrong_duty_cannot_trigger_deletion()
    {
        var t=Detector();
        Assert.False(t.Observe(XivChatType.Party,true,Timeout,3601633,1107,3,81,1,(7,25)));
        Assert.False(t.Observe(XivChatType.SystemMessage,false,Timeout,3601633,1107,3,81,1,(7,25)));
        Assert.False(t.Observe(XivChatType.SystemMessage,true,Timeout,100000,1107,3,81,1,(7,25)));
        Assert.False(t.Observe(XivChatType.SystemMessage,true,Timeout,3601633,1108,3,91,1,(7,25)));
        Assert.False(t.Observe(XivChatType.SystemMessage,true,Timeout,3601633,1107,3,91,1,(7,25)));
        Assert.False(t.Observe(XivChatType.SystemMessage,true,Timeout,3601633,1107,2,81,1,(7,25)));
        Assert.False(t.Observe(XivChatType.SystemMessage,true,Timeout,3601633,1107,3,81,0,(7,25)));
        Assert.False(t.Observe(XivChatType.SystemMessage,true,Timeout,3601633,1107,3,81,1,(7,30)));
        foreach (var s in new[]{ "",Timeout+"副本", "任务结束。", "投票通过，队伍已解散，任务结束。",
            Timeout.Replace("81～90","91～100"),"限制时间已到，紧急任务结束。",Template })
            Assert.False(t.Observe(XivChatType.SystemMessage,true,s,3601633,1107,3,81,1,(7,25)));
        Assert.False(t.Confirmed);
    }

    [Fact]
    public void Timeout_does_not_create_save_ownership_or_override_player_protections()
    {
        var p=Plan();
        Assert.False(DutyTimeoutObservation.Eligible(p,1,false));
        Assert.False(DutyTimeoutObservation.Eligible(p,-1,true));
        Assert.False(DutyTimeoutObservation.Eligible(p with { SaveUse=SaveUse.SavedClimb },1,true));
        Assert.False(DutyTimeoutObservation.Eligible(p with { SaveUse=SaveUse.Prepared },1,true));
        Assert.False(DutyTimeoutObservation.Eligible(p with { EmergencyTakeover=true },1,true));
        Assert.False(DutyTimeoutObservation.Eligible(p with { HoldOnFailure=true },1,true));
        Assert.False(DutyTimeoutObservation.Eligible(p with { FixedParty=new(true,FixedPartyRole.Leader) },1,true));
        Assert.False(DutyTimeoutObservation.Eligible(Plan(FarmingMode.HoardDiscovery),1,true));
        Assert.False(DutyTimeoutObservation.Eligible(Plan(FarmingMode.Aetherpool),1,true));
        Assert.True(DutyTimeoutObservation.Eligible(Plan(FarmingMode.SpeedLeveling),1,true));
        Assert.True(DutyTimeoutObservation.Eligible(Plan(FarmingMode.Hoard),1,true));
    }

    [Theory]
    [InlineData(1,191,607,"死者宫殿 地下191～200层","限制时间已到，“”任务结束。","限制时间已到，“死者宫殿 地下191～200层”任务结束。")]
    [InlineData(2,61,774,"天之御柱 61～70层","限制时间已到，“”任务结束。","限制时间已到，“天之御柱 61～70层”任务结束。")]
    [InlineData(3,81,1107,Floor81,Template,Timeout)]
    [InlineData(4,91,1290,"朝圣交错路 第91～100朝圣路","限制时间已到，“”任务结束。","限制时间已到，“朝圣交错路 第91～100朝圣路”任务结束。")]
    [InlineData(2,61,774,"天之御柱","時間已到，結束。","時間已到，天之御柱結束。")]
    [InlineData(3,81,1107,"Eureka Orthos","Time limit for  has expired.","Time limit for Eureka Orthos has expired.")]
    public void Detector_uses_the_clients_title_and_template(int dungeon,int floor,int zone,string name,string template,string text)
    {
        var t=new DutyTimeoutObservation(new((uint)zone,111,name,60,"",template),1,(7,25),(uint)dungeon,1,floor);
        Assert.True(t.Observe(XivChatType.SystemMessage,true,text,3601633,(uint)zone,(uint)dungeon,floor,1,(7,25)));
    }
}
