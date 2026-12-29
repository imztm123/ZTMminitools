#nullable enable
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using Xunit;

namespace FsdInteractionChecks;

[Collection("Language")]
public sealed class RunHistoryTests : IDisposable
{
    private readonly string _root=Directory.CreateTempSubdirectory("ddh-history-").FullName;
    private readonly DateTime _now=DateTime.UtcNow;
    private string FileAt(int minutes)
    {
        var time=_now.AddMinutes(-minutes);
        return Path.Combine(_root,time.ToString("yyyyMMdd-HHmmss")+"-DeepDungeonIdle-ddrun.jsonl");
    }
    private string Create(int minutes,string content="{}\n")
    {
        var path=FileAt(minutes);
        File.WriteAllText(path,content);
        File.SetLastWriteTimeUtc(path,_now.AddMinutes(-minutes));
        return path;
    }

    [Fact]
    public void A_week_of_history_survives_fast_restarts_with_only_owned_files_managed()
    {
        var active=Create(9*1440);
        string unrelated=Path.Combine(_root,"my-notes.jsonl");
        File.WriteAllText(unrelated,"private");
        File.SetLastWriteTimeUtc(unrelated,_now.AddDays(-30));
        var other=Directory.CreateDirectory(Path.Combine(_root,"手动运行日志-自存"));
        var recent=Enumerable.Range(1,12).Select(i=>Create(i*20)).ToArray();
        var six=Create(6*1440);
        var eight=Create(8*1440);
        RunLogArchive.Maintain(_root,active,_now);
        Assert.True(File.Exists(active));
        Assert.True(File.Exists(recent[0]));
        Assert.True(File.Exists(recent[1]));
        Assert.True(File.Exists(six+".gz"));
        Assert.False(File.Exists(eight));
        Assert.True(File.Exists(unrelated));
        Assert.True(Directory.Exists(other.FullName));
        Assert.Equal(14,RunLogArchive.List(_root).Length);
        Assert.All(recent.Skip(2),path=>Assert.True(File.Exists(path+".gz")));
    }

    [Theory]
    [InlineData(4,100000,4)]
    [InlineData(100,1,2)]
    public void Retention_respects_count_and_byte_budgets_without_deleting_live_or_newest_runs(int count,long bytes,int retained)
    {
        string live=Create(0);
        for(int i=1;i<=8;++i) Create(i*15);
        RunLogArchive.Maintain(_root,live,_now,count,bytes);
        Assert.Equal(retained+1,RunLogArchive.List(_root).Length);
        Assert.True(File.Exists(live));
        Assert.True(File.Exists(FileAt(15)));
        Assert.True(File.Exists(FileAt(30)));
    }

    [Fact]
    public void History_restores_archived_bytes_and_only_the_matching_summary()
    {
        var active=Create(0);
        Create(15);
        Create(30);
        string data=string.Concat(Enumerable.Repeat("{\"eventType\":\"确认\"}\r\n",4000));
        var old=Create(4*1440,data);
        File.WriteAllText(RunLogArchive.SummaryPath(old),"F98 · 远程威胁");
        var dest=DeepDungeonRunRecorder.GetIncidentDirectory(_root);
        RunLogArchive.Maintain(_root,active,_now);
        Assert.False(File.Exists(old));
        Assert.True(new FileInfo(old+".gz").Length < Encoding.UTF8.GetByteCount(data));
        using var zip=ZipFile.OpenRead(DeepDungeonRunLogExporter.Export(_root,dest,"Test.Host",_now,Path.GetFileName(old)));
        Assert.Equal(2,zip.Entries.Count);
        Assert.Equal(data,Read(zip.GetEntry(Path.GetFileName(old))!));
        Assert.Equal("F98 · 远程威胁",Read(zip.Entries.Single(x=>x.FullName.StartsWith("Items/"))));
        Assert.Throws<FileNotFoundException>(()=>DeepDungeonRunLogExporter.Export(_root,dest,"Test",_now,"../not-a-run.jsonl"));
    }

    [Fact]
    public void Quick_export_skips_empty_sessions_and_an_incomplete_tail_and_keeps_older_records()
    {
        Create(0,"");
        var partial=Create(10,"{\"ok\":true}\n{\"partial\"");
        var second=Create(2*1440);
        Create(4*1440);
        var dir=DeepDungeonRunRecorder.GetIncidentDirectory(_root);
        Directory.CreateDirectory(dir);
        var userCopy=Path.Combine(dir,"saved.zip");
        File.WriteAllText(userCopy,"manual");
        using var zip=ZipFile.OpenRead(DeepDungeonRunLogExporter.ExportRecent(_root,dir,"Test",_now));
        Assert.Equal(2,zip.Entries.Count);
        Assert.Equal("{\"ok\":true}\n",Read(zip.GetEntry(Path.GetFileName(partial))!));
        Assert.NotNull(zip.GetEntry(Path.GetFileName(second)));
        Assert.Equal("manual",File.ReadAllText(userCopy));
    }

    [Theory]
    [InlineData(UiLanguage.Simplified)]
    [InlineData(UiLanguage.Traditional)]
    [InlineData(UiLanguage.English)]
    public void Decision_and_receipt_are_distinct_in_live_export(UiLanguage lang)
    {
        var saved=DdhLanguage.Current;
        var settings=new FsdSettings();
        try
        {
            DdhLanguage.Select(settings,lang);
            var plan=new FarmingPlan(FarmingMode.DeepProgression,SaveUse.Create,1,1,false,false,true,true,false){DungeonId=4};
            var policy=new SmartItemPolicy(4,97,plan.Mode,new(4,1,0),
                new RangedThreat(true,true,false,false,true){ExtraNearby=1},230,40,false);
            var d=new ItemDecision(4,97,102,1,0,ItemReason.Sent,0,2,230,policy.BudgetSeconds,1000,"smart crowded jump",null,0);
            var why=FsdEngine.ItemDecisionLine(d,policy,plan,true,null,3000);
            var receipt=FsdEngine.ItemConfirmationLine(4,97,102,1,0);
            Assert.Contains("F97",why);
            Assert.Contains("25",why);
            Assert.Contains("1 → 0",receipt);
            Assert.Contains(lang==UiLanguage.English?"Mazeroot":"敏慧",why);
            using var log=new DeepDungeonRunRecorder("DeepDungeon-ddrun","test",_root);
            log.Record("item-decision",new { explanation=why });
            log.Record("floor-item-use-confirmed",new { explanation=receipt });
            var file=DeepDungeonRunLogExporter.ExportRecent(_root,DeepDungeonRunRecorder.GetIncidentDirectory(_root),"Test",DateTime.UtcNow);
            using var zip=ZipFile.OpenRead(file);
            var entry=zip.Entries.Single(e=>e.FullName.StartsWith("Items/"));
            string txt=Read(entry);
            Assert.Contains(why,txt);
            Assert.Contains(receipt,txt);
            Assert.Equal(2,txt.Split('\n',StringSplitOptions.RemoveEmptyEntries).Length);
            Assert.Contains("item-decision",Read(zip.Entries.Single(e=>e.Name.EndsWith(".jsonl"))));
            if (Environment.GetEnvironmentVariable("DDH_ITEMS_PREVIEW") is {Length:>0} dir && lang==UiLanguage.Simplified)
                File.WriteAllText(Path.Combine(dir,"sample.txt"),txt);
        }
        finally { DdhLanguage.Select(settings,saved); }
    }

    private static string Read(ZipArchiveEntry entry)
    {
        using var reader=new StreamReader(entry.Open());
        return reader.ReadToEnd();
    }
    public void Dispose() => Directory.Delete(_root,true);
}
