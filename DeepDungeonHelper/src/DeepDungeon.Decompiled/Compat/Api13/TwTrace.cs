#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using DeepDungeon.Fsd.Dalamud.Runtime;

namespace DeepDungeon.Fsd.Dalamud;

// Only sanitized facts are admitted here. Never enqueue live UI, game objects or exception messages.
// Native callbacks can be on a different thread. The run recorder is written only by its owner.
internal static class TwTrace
{
    internal static bool Enabled=>true;
    internal static string BuildTag
    {
        get
        {
            try
            {
                var asm=typeof(TwTrace).Assembly;
                return asm.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(x=>x.Key=="TwBuild")?.Value
                    ?? asm.ManifestModule.ModuleVersionId.ToString("N");
            }
            catch { return "unstamped"; }
        }
    }
    private static readonly object Sync = new();
    private static Journal? _current;
    private sealed record Sample(DateTime timestampUtc,string eventType,object data);
    private sealed class Gate
    {
        internal string State="";
        internal long Last;
        internal int Suppressed;
        internal int Changes;
        internal long Window;
    }
    private sealed class Journal
    {
        internal readonly string Folder;
        internal readonly string Version;
        internal readonly Sample Startup;
        internal readonly Queue<Sample> Pending=new();
        internal readonly Queue<Sample> Recent=new();
        // Keep the previous cleanup across a new run and movement bursts. Only
        // merge into the exported session, never replay it as a new run event.
        internal readonly Queue<Sample> Cleanup=new();
        // Separate, bounded export tails. Movement bursts on the next floors
        // must not erase a vendor transaction or the last orbit diagnostics.
        internal readonly Queue<Sample> Exchange=new();
        internal readonly Queue<Sample> Orbit=new();
        internal readonly Queue<Sample> Hits=new();
        internal readonly Dictionary<string,Gate> Gates=new();
        internal readonly Dictionary<string,Sample> Sticky=new();
        internal Sample? LatestDuty;
        internal DeepDungeonRunRecorder? Recorder;
        internal int Session, Lost, Collapsed;
        internal (uint Area, int Floor, bool Duty, bool Loading, bool Invalid, int Mode)? LastDuty;
        internal Journal(string folder,string version)
        {
            Folder=Path.GetFullPath(folder);
            Version=version;
            var asm=typeof(TwTrace).Assembly;
            var tags=asm.GetCustomAttributes<AssemblyMetadataAttribute>().ToDictionary(x=>x.Key,x=>x.Value);
            Startup=new(DateTime.UtcNow,"tw-startup",new
            {
                region="TW", api=13, target="net9.0-windows7.0", runtime=Environment.Version.ToString(),
                hostVersion=version, build=tags.GetValueOrDefault("TwBuild") ?? asm.ManifestModule.ModuleVersionId.ToString("N"),
                source=tags.GetValueOrDefault("TwSource") ?? "unstamped", mechanic=tags.GetValueOrDefault("TwMechanic") ?? "unstamped",
                host=typeof(global::Dalamud.Plugin.IDalamudPlugin).Assembly.GetName().Version?.ToString(),
                structs=typeof(FFXIVClientStructs.FFXIV.Component.GUI.AtkResNode).Assembly.GetName().Version?.ToString()
            });
        }

        internal void Enqueue(Sample sample, bool exchangeDetail=false)
        {
            if (Pending.Count==96) { Pending.Dequeue(); Lost++; }
            Pending.Enqueue(sample);
            if (Recent.Count==192) Recent.Dequeue();
            Recent.Enqueue(sample);
            if (exchangeDetail || sample.eventType is "tw-grip-flow" or "tw-grip-dialog")
            {
                if (Exchange.Count == 80) Exchange.Dequeue();
                Exchange.Enqueue(sample);
            }
            if (sample.eventType == "tw-orbit")
            {
                if (Orbit.Count == 48) Orbit.Dequeue();
                Orbit.Enqueue(sample);
            }
            if (sample.eventType == "tw-incoming")
            {
                if (Hits.Count == 64) Hits.Dequeue();
                Hits.Enqueue(sample);
            }
            if (sample.eventType == "tw-save-cleanup")
            {
                if (Cleanup.Count == 24) Cleanup.Dequeue();
                Cleanup.Enqueue(sample);
            }
        }
        internal Sample Summary()=>new(DateTime.UtcNow,"tw-summary",new
        {
            session=Session, dropped=Lost, suppressed=Collapsed,
            repeated=Gates.Where(p=>p.Value.Suppressed>0).Select(p=>new { key=p.Key, count=p.Value.Suppressed }).ToArray()
        });
        internal void Flush(bool summary)
        {
            if (Recorder==null) return;
            while (Pending.TryDequeue(out var s)) Recorder.Record(s.eventType,s.data);
            if (summary) Recorder.Record("tw-summary",Summary().data);
        }
        internal IEnumerable<Sample> Header(Queue<Sample> included)
        {
            yield return Startup;
            foreach (var entry in Sticky.Values) if(!included.Contains(entry)) yield return entry;
            if (LatestDuty!=null && !included.Contains(LatestDuty)) yield return LatestDuty;
        }
    }

    internal static void Initialize(string config,string version)
    {
        try { lock (Sync) _current=new Journal(Path.Combine(config,"DeepDungeonRuns"),version); }
        catch (Exception ex) { Report(ex); }
    }
    private static void Report(Exception ex)
    {
        try { Service.Log?.Debug("[DDH][TW] diagnostics unavailable: "+ex.GetType().Name); } catch { }
    }
    internal static void Emit(string type,object data,string? key=null,string? state=null,bool sticky=false)
    {
        try
        {
            lock(Sync)
            {
                var j=_current;
                if (j==null) return;
                long now=Environment.TickCount64;
                if(key!=null)
                {
                    if(!j.Gates.TryGetValue(key,out var g))
                    {
                        if(j.Gates.Count>=96) { j.Lost++;return; }
                        j.Gates.Add(key,g=new Gate {Window=now});
                    }
                    if (now-g.Window>=10000) { g.Changes=0;g.Window=now; }
                    if (g.Last!=0 && (g.State==state && now-g.Last<30000 || g.Changes>=12))
                    { g.Suppressed++; j.Collapsed++;return; }
                    g.Changes++;
                    g.State=state??"";
                    g.Last=now;
                }
                var sample=new Sample(DateTime.UtcNow,type,data);
                if (sticky && key!=null && (j.Sticky.Count<32 || j.Sticky.ContainsKey(key)))
                {
                    j.Sticky[key]=sample;
                }
                j.Enqueue(sample, key is "grip-menu" or "grip-verify");
            }
        }
        catch(Exception ex) { Report(ex); }
    }
    internal static void Incoming(uint source,uint nameId,byte type,uint action,uint sequence,int amount,long now)
    {
        // The normal action-effect reader already identified the hostile source
        // and the local target. Never log display names, chat, or raw packets.
        try
        {
            lock (Sync)
            {
                if (_current is not {Recorder:not null} j || j.LastDuty is not { } scope ||
                    !scope.Duty || scope.Loading || scope.Invalid || scope.Area is not (1 or 2) ||
                    scope.Floor<=0 || source==0 || amount<=0) return;
                var history=Movement.TwOrbit.History;
                var recent=history.Read(source,now,300);
                var second=history.Read(source,now,1000);
                j.Enqueue(new Sample(DateTime.UtcNow,"tw-incoming",new {
                    area=scope.Area, floor=scope.Floor, tick=now, source,nameId,type,action,sequence,amount,recent,second
                }));
            }
        }
        catch(Exception ex) { Report(ex); }
    }

    internal static void ObserveDuty(uint area,int floor,bool duty,bool loading,bool invalid,int mode)
    {
        try
        {
            lock(Sync)
            {
                var j=_current;
                if(j==null || j.LastDuty==(area,floor,duty,loading,invalid,mode)) return;
                j.LastDuty=(area,floor,duty,loading,invalid,mode);
                var sample=new Sample(DateTime.UtcNow,"tw-duty-transition",new { area,floor,duty,loading,invalid,mode });
                j.LatestDuty=sample;
                j.Enqueue(sample);
            }
        }
        catch(Exception ex) { Report(ex); }
    }
    internal static void Annotate(Dictionary<string,object?>? fields)
    {
        lock(Sync)
        {
            if(fields!=null && _current!=null)fields["twBuild"]=_current.Startup.data;
        }
    }
    internal static void Attach(DeepDungeonRunRecorder recorder)
    {
        try
        {
            lock(Sync)
            {
                if(_current is not { } j) return;
                j.Recorder=recorder; j.Session++;
                j.Gates.Clear();
                // Never report an earlier run's sample as a fresh native notification.
                // The recent ZIP retains its original timestamp.
                foreach(string key in j.Sticky.Keys.Where(s=>s.StartsWith("native-id-",StringComparison.Ordinal)).ToArray())
                    j.Sticky.Remove(key);
                foreach(var s in j.Header(j.Pending)) recorder.Record(s.eventType,s.data);
                j.Enqueue(new Sample(DateTime.UtcNow,"tw-duty-transition",new {step="attach",session=j.Session}));
                j.Flush(false);
            }
        }
        catch(Exception ex) { Report(ex); }
    }
    internal static void Drain(DeepDungeonRunRecorder? recorder,bool closing=false)
    {
        if (recorder==null) return;
        try
        {
            lock(Sync)
            {
                if (_current is not { } j || j.Recorder!=recorder) return;
                try
                {
                    if(closing)j.Enqueue(new Sample(DateTime.UtcNow,"tw-duty-transition",new {step="close",session=j.Session}));
                    j.Flush(closing);
                }
                finally { if (closing) j.Recorder=null; }
            }
        }
        catch(Exception ex) { Report(ex); }
    }
    internal static byte[]? Recent(string folder)
    {
        try
        {
            Sample[] samples;
            lock(Sync)
            {
                if(_current is not { } j || !string.Equals(j.Folder,Path.GetFullPath(folder),StringComparison.OrdinalIgnoreCase))return null;
                samples=j.Header(j.Recent).Concat(j.Cleanup.Where(s=>!j.Recent.Contains(s)))
                    .Concat(j.Exchange.Where(s=>!j.Recent.Contains(s)))
                    .Concat(j.Hits.Where(s=>!j.Recent.Contains(s)))
                    .Concat(j.Orbit.Where(s=>!j.Recent.Contains(s)))
                    .Concat(j.Recent).Append(j.Summary()).OrderBy(s=>s.timestampUtc).ToArray();
            }
            using var stream=new MemoryStream();
            foreach(var s in samples){JsonSerializer.Serialize(stream,s);stream.WriteByte(10);}
            return stream.ToArray();
        }
        catch(Exception ex) { Report(ex);return null; }
    }
    internal static void Shutdown()
    {
        try
        {
            Journal? j;
            lock(Sync) { j=_current; _current=null; }
            if(j==null || j.Session!=0) return;
            // A failed preflight may never create a run. Keep it through a hot reload.
            using var recorder=new DeepDungeonRunRecorder("DeepDungeonIdle-ddrun",j.Version,j.Folder);
            foreach(var s in j.Header(j.Recent).Concat(j.Recent).Append(j.Summary())) recorder.Record(s.eventType,s.data);
        }
        catch(Exception ex){Report(ex);}
    }
}
