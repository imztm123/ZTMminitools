#if DDH_TW
#nullable enable
using System.IO.Compression;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Dalamud.Plugin;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Actions;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

[Collection("Batch5StatefulControllers")]
public sealed class TwDiagnosticTests : IDisposable
{
    private readonly string _dir=Path.Combine(Path.GetTempPath(),"ddh-diag-"+Guid.NewGuid().ToString("N"));
    private string LogFolder=>Path.Combine(_dir,"DeepDungeonRuns");
    private const BindingFlags Local=BindingFlags.Instance|BindingFlags.NonPublic;
    private readonly PropertyInfo _plugin=typeof(Service).GetProperty("PluginInterface",BindingFlags.Static|BindingFlags.NonPublic)!;
    private readonly object? _restore;
    public TwDiagnosticTests()
    {
        _restore=_plugin.GetValue(null);
        var proxy=DispatchProxy.Create<IDalamudPluginInterface,PluginDirectory>();
        ((PluginDirectory)proxy).Path=_dir;
        _plugin.SetValue(null,proxy);
        TwTrace.Initialize(_dir,"1.0.3.6");
    }
    public class PluginDirectory:DispatchProxy
    {
        public string Path="";
        protected override object? Invoke(MethodInfo? method,object?[]? args)=>
            method?.Name=="GetPluginConfigDirectory"?Path:throw new InvalidOperationException(method?.Name);
    }
    public void Dispose()
    {
        TwTrace.Shutdown();
        _plugin.SetValue(null,_restore);
        lock(RunLogArchive.Sync)
        {
            if(Directory.Exists(_dir))Directory.Delete(_dir,true);
        }
    }

    private async Task<string> Export(string? name=null)
    {
        var engine=RuntimeHelpers.GetUninitializedObject(typeof(FsdEngine));
        typeof(FsdEngine).GetField("_hostIdentity",Local)!.SetValue(engine,"DeepDungeonHelper");
        typeof(FsdEngine).GetMethod("BeginRunExport",Local)!.Invoke(engine,[name]);
        var task=(Task<string>)typeof(FsdEngine).GetField("_runExport",Local)!.GetValue(engine)!;
        return await task;
    }
    private static string Text(ZipArchiveEntry entry)
    {
        using var r=new StreamReader(entry.Open());
        return r.ReadToEnd();
    }
    private static JsonElement[] Rows(string s)=>s.Split('\n',StringSplitOptions.RemoveEmptyEntries)
        .Select(line=>JsonSerializer.Deserialize<JsonElement>(line)).ToArray();

    private sealed class Live(DeepDungeonStateSnapshot current) : IDeepDungeonLiveSnapshotSource
    {
        public bool TryReadLive(out DeepDungeonStateSnapshot snapshot,out uint territoryId,out string reason)
        {
            snapshot=current;territoryId=774;reason="";return true;
        }
    }

    private sealed class SpeedProbe : IMovementSpeedHook
    {
        public bool IsAvailable=>true;
        public Func<bool>? Permission;
        public float Bonus;
        public bool TryInitialize(out string failure){failure="";return true;}
        public void SetObjectToken(MovementObjectToken? token){}
        public void SetSpeedIncrease(float increase)=>Bonus=increase;
        public void SetPermission(Func<bool>? permission)=>Permission=permission;
        public void Dispose()=>Permission=null;
    }

    private sealed class SpeedScope(uint zone) : IDeepDungeonLiveSnapshotSource
    {
        public DeepDungeonStateSnapshot State;
        public bool TryReadLive(out DeepDungeonStateSnapshot snapshot,out uint territoryId,out string reason)
        {
            snapshot=State;territoryId=zone;reason="";return true;
        }
    }

    [Theory]
    [InlineData(1u,593u,60,false)]
    [InlineData(1u,593u,60,true)]
    [InlineData(2u,774u,70,false)]
    [InlineData(2u,774u,70,true)]
    public void Tw_boss_room_pauses_bonus_before_spin_and_preserves_slider(uint area,uint zone,int floor,bool separate)
    {
        var settings=new FsdSettings{SeparateMovement=separate};
        settings.SelectMovementScope(area,false);
        var preferences=settings.ActiveMovement();
        preferences.MovementSpeedEnabled=true;
        preferences.MovementSpeedIncrease=1.55f;
        preferences.AutoSprint=true;
        var hook=new SpeedProbe();
        var live=new SpeedScope(zone);
        using var service=new DeepDungeonScopeService(bindEvents:false,liveSource:live);
        using var controller=new MovementSpeedController(settings,service,()=>hook);
        void Update(DeepDungeonStateSnapshot state)
        {
            live.State=state;
            service.Update(state);
            controller.Update(state,TwRoomMovement.PauseBonus(state,true));
        }
        var boss=new DeepDungeonStateSnapshot(true,true,true,area,(byte)floor,DeepDungeonFloorKind.Boss,false,1);
        var normal=boss with {Floor=(byte)(floor-1),FloorKind=DeepDungeonFloorKind.Mob};
        Update(normal);
        Assert.Equal(1.55f,hook.Bonus);
        Assert.True(hook.Permission!());
        Update(boss);
        Assert.Null(hook.Permission);
        Assert.Equal(0f,hook.Bonus);
        Assert.True(preferences.AutoSprint && preferences.MovementSpeedEnabled);
        preferences.MovementSpeedIncrease=2.1f;
        Update(boss);
        Assert.Equal(0f,hook.Bonus);
        Update(normal);
        Assert.Equal(2.1f,hook.Bonus);
        Assert.True(hook.Permission!());
        Assert.False(TwRoomMovement.PauseBonus(boss,false));
        Assert.False(TwRoomMovement.PauseBonus(boss with {IsTransitioning=true},true));
        Assert.False(TwRoomMovement.PauseBonus(boss with {DungeonId=3},true));
        Assert.False(TwRoomMovement.PauseBonus(boss with {Floor=100, DungeonId=2},true));
    }

    [Fact]
    public void Loaded_hook_alone_is_not_evidence_of_forced_movement()
    {
        Assert.Equal("no-calls",TwRoomMovement.PermissionResult(0,0,0));
        Assert.Equal("no-matching-call",TwRoomMovement.PermissionResult(150,0,0));
        Assert.Equal("protected",TwRoomMovement.PermissionResult(150,107,0));
        Assert.Equal("returned-allow",TwRoomMovement.PermissionResult(150,107,14));
    }

    private sealed class SyntheticForce(bool success) : IForceMovementHook
    {
        public bool IsAvailable {get;private set;}
        public Func<bool>? Permission;
        public bool TryInitialize(out string failure)
        {
            failure=success?"":"InvalidOperationException: SECRET_PLAYER";
            return IsAvailable=success;
        }
        public void SetPermission(Func<bool>? permission)=>Permission=permission;
        public void Dispose(){IsAvailable=false;Permission=null;}
    }

    [Fact]
    public async Task Real_force_controller_reports_unavailable_then_interaction_protections_then_recovery()
    {
        var state=new DeepDungeonStateSnapshot(true,true,true,2,61,DeepDungeonFloorKind.Mob,false,1);
        var settings=new FsdSettings{SeparateMovement=true,ForceMovementEnabled=false};
        var active=settings.MovementFor(2);
        active.ForceMovementEnabled=true;
        settings.SelectMovementScope(2,false);
        var safe=new ForceMovementSafetySnapshot(true,false,false,false,false,false,false,false);
        var safety=safe;
        using var scope=new DeepDungeonScopeService(bindEvents:false,liveSource:new Live(state));
        scope.Update(state);
        var hook=new SyntheticForce(true);
        int tries=0;
        using var owner=new ForceMovementController(settings,scope,safetyProvider:()=>safety,
            hookFactory:()=>++tries==1?new SyntheticForce(false):hook);
        owner.Update(state);
        Assert.True(owner.IsUnavailable && active.ForceMovementEnabled);
        for(int i=0;i<300;i++)owner.Update(state);
        Assert.Equal(1,tries);
        active.ForceMovementEnabled=false;
        owner.Update(state);
        active.ForceMovementEnabled=true;
        foreach(var blocked in new[]{safe with{Casting=true},safe with{AnimationLocked=true},safe with{FsdInteractionProtected=true},
            safe with{RecoveryDispatchedThisFrame=true},safe with{MechanicMovementBlocked=true}})
        {
            safety=blocked;
            owner.Update(state);
            Assert.True(owner.IsReady);
            Assert.False(owner.IsSafetyAllowed);
            Assert.False(hook.Permission!());
            Assert.Equal(owner.LastGuard,owner.LastPermission);
        }
        safety=safe;owner.Update(state);Assert.True(hook.Permission!());
        Assert.Equal("permitted",owner.LastPermission);
        TwTrace.ObserveDuty(2,61,true,false,false,3);
        using var zip=ZipFile.OpenRead(await Export());
        var data=Text(zip.GetEntry("TW/session-ddrun.jsonl")!);
        foreach(string v in new[]{"first-failure","unavailable","casting","animation-locked","fsd-interaction-protected",
            "mechanic-movement-blocked","recovery-dispatched","scope-allowed","tw-duty-transition","InvalidOperationException"})
            Assert.Contains(v,data);
        Assert.DoesNotContain("SECRET_PLAYER",data);
        Assert.False(settings.ForceMovementEnabled);
    }

    [Fact]
    public void Force_diagnostics_count_only_enabled_calls_and_actual_applications()
    {
        using var hook=new ForceMovementHook();
        var tick=typeof(ForceMovementHook).GetMethod("ObservePermission",Local)!;
        tick.Invoke(hook,[false,96u]);
        Assert.Equal((0L,0L,0L),hook.Observed);
        hook.SetPermission(()=>true);
        tick.Invoke(hook,[false,0u]);
        tick.Invoke(hook,[false,96u]);
        tick.Invoke(hook,[true,96u]);
        Assert.Equal((3L,2L,1L),hook.Observed);
    }

    [Fact]
    public async Task Start_blocked_before_a_run_exports_bounded_events_and_does_not_mix_directories()
    {
        TwTrace.Emit("tw-save-read",new {reason="progress-unreadable"},"save","missing");
        for(int i=0;i<900;i++)TwTrace.Emit("tw-save-read",new{reason="progress-unreadable"},"save","missing");
        TwNativeLog.Observe(new(7222,0,0,1){Sequence=1,HasString=true,StringBytes=Encoding.UTF8.GetBytes("PRIVATE_NAME webhook-key")});
        foreach(uint id in new uint[]{9208,9209,7256,7272,7273,9217,11251,10287})
            TwNativeLog.Observe(new(id,313371337,0,2){Sequence=id});
        Assert.Null(TwTrace.Recent(Path.Combine(_dir,"other")));
        using var zip=ZipFile.OpenRead(await Export());
        var file=Assert.Single(zip.Entries);
        Assert.Equal("TW/session-ddrun.jsonl",file.FullName);
        var s=Text(file);
        Assert.DoesNotContain("PRIVATE_NAME",s);
        Assert.DoesNotContain("webhook-key",s);
        Assert.DoesNotContain("313371337",s);
        var rows=Rows(s);
        var data=rows[0].GetProperty("data");
        Assert.Equal("TW",data.GetProperty("region").GetString());
        Assert.Equal(13,data.GetProperty("api").GetInt32());
        Assert.Equal(9,Version.Parse(data.GetProperty("runtime").GetString()!).Major);
        Assert.True(data.GetProperty("build").GetString()!.Length>2);
        Assert.Equal(9,rows.Count(r=>r.GetProperty("eventType").GetString()=="tw-native-log"));
        Assert.Single(rows,r=>r.GetProperty("eventType").GetString()=="tw-save-read");
        Assert.Equal(900,rows.Last().GetProperty("data").GetProperty("suppressed").GetInt32());
    }

    [Fact]
    public async Task Hot_reload_and_rapid_restarts_keep_separate_runs_and_historical_export()
    {
        TwTrace.Emit("tw-startup",new {phase="before-reload"});
        TwTrace.Shutdown();
        TwTrace.Initialize(_dir,"1.0.3.6");
        using (var zip=ZipFile.OpenRead(await Export()))
        {
            Assert.Contains(zip.Entries,e=>!e.FullName.Contains('/') && Text(e).Contains("before-reload"));
        }
        string latest="";
        for(int pass=1;pass<=3;pass++)
        {
            using var recorder=new DeepDungeonRunRecorder("DeepDungeonIdle-ddrun","1.0.3.6",LogFolder);
            TwTrace.Emit("tw-duty-transition",new{step="start",pass});
            TwTrace.Attach(recorder);
            recorder.Record("controller-initialized",new {hostVersion="1.0.3.6"});
            if(pass==1)TwNativeLog.Observe(new(7222,4,0,1){Sequence=1});
            TwTrace.Emit("tw-save-read",new{reason="stable",pass},"save","read");
            TwTrace.Drain(recorder);
            TwTrace.Emit("tw-chest-result",new{stage="inventory-decreased",pass});
            TwTrace.Drain(recorder,true);
            latest=recorder.FilePath;
            using var live=new FileStream(latest,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            using var reader=new StreamReader(live);
            var s=reader.ReadToEnd();
            Assert.Contains("tw-startup",s);
            Assert.Contains("twBuild",s);
            Assert.Equal(pass==1,s.Contains("tw-native-log"));
            if (pass==2)
            {
                using var mid=ZipFile.OpenRead(await Export());
                Assert.Contains(mid.Entries,e=>e.Name==Path.GetFileName(latest)&&Text(e).Contains("tw-save-read"));
            }
            Assert.Contains("tw-save-read",s);
            Assert.Contains("tw-chest-result",s);
            Assert.Contains("tw-summary",s);
            Assert.DoesNotContain("before-reload",s);
        }
        var logs=RunLogArchive.List(LogFolder);
        Assert.Equal(4,logs.Length);
        using(var zipped=ZipFile.OpenRead(await Export())) {
            Assert.Equal(2,zipped.Entries.Count(e=>!e.FullName.Contains('/')));
            Assert.Contains("tw-summary",Text(zipped.GetEntry("TW/session-ddrun.jsonl")!));
        }
        var first=logs.Last();
        File.SetLastWriteTimeUtc(first.FullName,DateTime.UtcNow.AddDays(-1));
        RunLogArchive.Maintain(LogFolder,latest,DateTime.UtcNow);
        string name=RunLogArchive.RawName(first.Name);
        Assert.True(File.Exists(Path.Combine(LogFolder,name+".gz")));
        using var historical=ZipFile.OpenRead(await Export(name));
        Assert.Equal(name,Assert.Single(historical.Entries).FullName);
        Assert.Contains("tw-startup",Text(historical.Entries[0]));
    }

    [Fact]
    public async Task Export_retains_vendor_and_orbit_samples_without_replaying_or_duplicating_them()
    {
        TwTrace.Emit("tw-grip-flow",new {stage="transition"});
        TwTrace.Emit("tw-grip",new {stage="menu"},"grip-menu","1");
        TwTrace.Emit("tw-grip",new {stage="confirm"},"grip-verify","1");
        TwTrace.Emit("tw-grip-dialog",new {stage="checked-ready"});
        TwTrace.Emit("tw-orbit",new {reason="cast-start", action=11919});
        for (int i=0;i<500;i++)TwTrace.Emit("tw-force-state",new {i});
        TwTrace.Emit("tw-grip-flow",new {stage="receipt"});
        using var zip=ZipFile.OpenRead(await Export());
        var rows=Rows(Text(zip.GetEntry("TW/session-ddrun.jsonl")!));
        var events=rows.Select(x=>x.GetProperty("eventType").GetString()).ToArray();
        Assert.Equal(2,events.Count(k=>k=="tw-grip-flow"));
        Assert.Single(events,k=>k=="tw-orbit");
        Assert.Single(events,k=>k=="tw-grip-dialog");
        Assert.Equal(2,events.Count(k=>k=="tw-grip"));
    }

    [Fact]
    public async Task Export_keeps_previous_cleanup_even_after_the_movement_buffer_rolls_over()
    {
        TwTrace.Emit("tw-save-cleanup",new {step="submitted",slot=1});
        TwTrace.Emit("tw-save-cleanup",new {step="empty",slot=1});
        for (int i=0;i<500;i++)TwTrace.Emit("tw-room-movement",new {i});
        TwTrace.Emit("tw-save-cleanup",new {step="no-free-slot"});
        using var zip=ZipFile.OpenRead(await Export());
        var rows=Rows(Text(zip.GetEntry("TW/session-ddrun.jsonl")!));
        var steps=rows.Where(x=>x.GetProperty("eventType").GetString()=="tw-save-cleanup")
            .Select(x=>x.GetProperty("data").GetProperty("step").GetString()).ToArray();
        Assert.Equal(new[]{"submitted","empty","no-free-slot"},steps);
    }

    [Theory]
    [InlineData(1,770u)]
    [InlineData(14,771u)]
    [InlineData(35,782u)]
    [InlineData(61,774u)]
    [InlineData(91,785u)]
    public void HoH_shared_and_per_area_movement_reports_real_profile_and_item_protection(byte floor,uint territory)
    {
        var state=new DeepDungeonStateSnapshot(true,true,true,2,floor,DeepDungeonFloorKind.Mob,false,1);
        var config=new FsdSettings();
        config.SelectMovementScope(2,false);
        var journal=new TwAssistJournal();
        journal.Observe(config,state,null,false,false,"off",null,1);
        var live=new SpeedScope(territory){ State=state };
        using var scope=new DeepDungeonScopeService(bindEvents:false,liveSource:live);
        scope.Update(state);
        using var sprintScope=scope.AcquireConsumer("test-sprint",allowResultTravel:true);
        Assert.True(sprintScope.TryEvaluate(state,out _,out var why),why);
        config.SeparateMovement=true;
        var hoh=config.MovementFor(2);
        hoh.AutoSprint=hoh.ForceMovementEnabled=true;
        Assert.False(config.AutoSprint || config.ForceMovementEnabled);
        Assert.True(config.ActiveMovement().AutoSprint && config.UseForceMovement());
        var item=new FloorItemUseSession().Begin(new(FloorItemUseKind.Pomander,1),FloorItemUsePurpose.Automatic,
            1,DateTime.UtcNow,"test",false,0,0,0);
        var hook=new SyntheticForce(true);
        bool pending=true;
        using var owner=new ForceMovementController(config,scope,
            safetyProvider:()=>new(true,false,false,false,false,false,false,false),
            hookFactory:()=>hook,fsdInteractionProvider:()=>pending);
        owner.Update(state);
        Assert.True(owner.IsReady);
        Assert.False(hook.Permission!());
        Assert.Equal("fsd-interaction-protected",owner.LastPermission);
        for(int n=0;n<100;n++) journal.Observe(config,state,item,true,true,"priority",owner,n+2);
        pending=false;
        owner.Update(state);
        Assert.True(hook.Permission!());
        journal.Observe(config,state,null,false,false,"safety-delay",owner,105);
        journal.Observe(config,state,null,false,false,"attempt",owner,1105);
        var rows=Rows(Encoding.UTF8.GetString(TwTrace.Recent(LogFolder)!));
        var items=rows.Where(x=>x.GetProperty("eventType").GetString()=="tw-assist-item")
            .Select(x=>x.GetProperty("data")).ToArray();
        Assert.Equal(3,items.Length);
        Assert.True(items[0].GetProperty("interaction").GetBoolean());
        Assert.False(items[1].GetProperty("interaction").GetBoolean());
        Assert.Equal("follow-up",items[2].GetProperty("stage").GetString());
        var profiles=rows.Where(x=>x.GetProperty("eventType").GetString()=="tw-assist-profile")
            .Select(x=>x.GetProperty("data")).ToArray();
        Assert.Equal(2,profiles.Length);
        Assert.False(profiles[0].GetProperty("sprint").GetBoolean());
        Assert.True(profiles[1].GetProperty("sprint").GetBoolean());
        Assert.True(profiles[1].GetProperty("effectiveForce").GetBoolean());
        config.SelectMovementScope(1,false);
        Assert.False(config.ActiveMovement().AutoSprint || config.UseForceMovement());
    }

    [Fact]
    public void Queue_is_bounded_and_redacts_untrusted_failure_messages()
    {
        for(int i=0;i<800;i++)TwTrace.Emit("tw-save-read",new{n=i});
        var rows=Rows(Encoding.UTF8.GetString(TwTrace.Recent(LogFolder)!));
        Assert.True(rows.Length<=196);
        Assert.Equal(704,rows.Last().GetProperty("data").GetProperty("dropped").GetInt32());
        Assert.Equal("InvalidOperationException",TwMovement.Reason("InvalidOperationException: C:/Users/secret"));
        Assert.Equal("other",TwMovement.Reason("private name: user data"));
    }

    [Fact]
    public async Task Incoming_evidence_is_scoped_and_exported_with_or_without_orbit()
    {
        const uint source=1073801895;
        var history=DeepDungeon.Fsd.Dalamud.Movement.TwOrbit.History;
        history.Clear();
        try
        {
            using (var recorder=new DeepDungeonRunRecorder("DeepDungeon-ddrun","1.0.5.4",LogFolder))
            {
                TwTrace.Attach(recorder);
                TwTrace.ObserveDuty(1,190,true,false,false,3);
                history.Add(new(100,source,1.52f,0,0,1,1.52f,false,false,true));
                history.Add(new(200,source,1.53f,.42f,.42f,1,1.52f,false,false,true));
                TwTrace.Incoming(source,21,1,7,100,2400,205);
                TwTrace.ObserveDuty(2,58,true,false,false,3);
                TwTrace.Incoming(22,23,1,8,101,850,1000);
                TwTrace.ObserveDuty(2,58,true,true,false,3);
                TwTrace.Incoming(22,23,1,8,102,777,1050);
                TwTrace.ObserveDuty(3,59,true,false,false,3);
                TwTrace.Incoming(22,23,1,8,103,999,1100);
                TwTrace.Drain(recorder,true);
                TwTrace.ObserveDuty(1,190,true,false,false,3);
                TwTrace.Incoming(22,23,1,8,104,999,1200);
            }
            for(int i=0;i<210;i++) TwTrace.Emit("tw-force-state",new {i});
            using var zip=ZipFile.OpenRead(await Export());
            var events=Rows(Text(zip.GetEntry("TW/session-ddrun.jsonl")!))
                .Where(x=>x.GetProperty("eventType").GetString()=="tw-incoming")
                .Select(x=>x.GetProperty("data")).ToArray();
            Assert.Equal(2,events.Length);
            Assert.Equal(2400,events[0].GetProperty("amount").GetInt32());
            Assert.Equal(190,events[0].GetProperty("floor").GetInt32());
            Assert.Equal(1.52f,events[0].GetProperty("recent").GetProperty("Low").GetSingle());
            Assert.Equal(58,events[1].GetProperty("floor").GetInt32());
            Assert.Equal(JsonValueKind.Null,events[1].GetProperty("recent").ValueKind);
        }
        finally { history.Clear(); }
    }

    [Fact]
    public async Task Sprint_diagnostics_distinguish_confirmation_timeout_and_a_later_independent_status()
    {
        var settings=new FsdSettings{AutoSprint=false,SeparateMovement=true};
        settings.MovementFor(2).AutoSprint=true;
        settings.SelectMovementScope(2,false);
        using var scope=new DeepDungeonScopeService(bindEvents:false);
        using var controller=new AutoSprintController(settings,null,scope);
        var t=typeof(AutoSprintController);
        var ledger=(AutoSprintDispatchLedger)t.GetField("_dispatch",Local)!.GetValue(controller)!;
        void Trace(string state)=>t.GetMethod("TraceSprint",Local)!.Invoke(controller,[state,new HashSet<uint>{4709}]);
        void Outcome(string state)=>t.GetMethod("TraceSprintResult",Local)!.Invoke(controller,[state,false,null]);
        Trace("orbit-suspended");
        Outcome("attempt");
        ledger.CompleteAttempt(0,true); Outcome("submitted");
        ledger.ObserveSprintStatus(.8,true);
        Outcome("status-confirmed");
        ledger.RefreshConfirmation(.8,true,out _);
        ledger.ObserveSprintStatus(1,false);
        for(int i=0;i<3;i++){
            double n=10+i*10;
            Outcome("attempt");ledger.CompleteAttempt(n,true);Outcome("submitted");
            ledger.RefreshConfirmation(n+3.1,false,out bool expired);
            Assert.True(expired);
            ledger.RecordStatusTimeout(n+3.1);Outcome("status-timeout");
        }
        Assert.True(controller.AutoUnavailable);
        Trace(ledger.AutoStoppedReason);
        ledger.ObserveSprintStatus(50,true);
        Outcome("independent-gain");
        Assert.Equal(1,ledger.ConfirmedSubmissionCount);
        Assert.Equal(1,ledger.IndependentBuffGainCount);
        using var zip=ZipFile.OpenRead(await Export());
        string log=Text(zip.GetEntry("TW/session-ddrun.jsonl")!);
        foreach(string expect in new[]{"orbit-suspended","status-confirmed","status-timeout-streak","independent-gain","\"configured\":true","\"shared\":false"})
            Assert.Contains(expect,log);
        Assert.False(settings.AutoSprint);
    }

    [Fact]
    public async Task Entrance_fallback_event_is_exported_without_player_identity()
    {
        TwTrace.Emit("tw-entrance-travel-fallback",new {
            build=TwTrace.BuildTag,stage="fallback",reason="quick-unavailable",area=3,targetZone=156,
            distance=123.4f,displacement=0f,npcLoaded=false,provider="Navex",attempts=0,arrived=false
        },"entrance-quick-fallback","quick-unavailable",sticky:true);
        using var zip=ZipFile.OpenRead(await Export());
        string log=Text(zip.GetEntry("TW/session-ddrun.jsonl")!);
        Assert.Contains("tw-entrance-travel-fallback",log);
        Assert.Contains("quick-unavailable",log);
        Assert.DoesNotContain("ContentId",log);
        Assert.NotEmpty(TwTrace.BuildTag);
    }
}
#endif
