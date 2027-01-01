#nullable enable
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Runtime;
using Xunit;

namespace FsdInteractionChecks;

[Collection("Language")]
public sealed class SummitAndDisplayTests
{
    private const uint Codex=46187;
    private const ulong Altar=1073763496;
    private static readonly DateTime T=new(2026,12,31,22,3,41,888,DateTimeKind.Utc);

    [Fact]
    public void The_actual_0605_record_without_a_bag_delta_cannot_authorize_exit()
    {
        Assert.True(ResultAltarPolicy.TryGet(4,100,out var profile));
        Assert.Equal(Codex,profile.RewardItem);
        Assert.Equal(2014754u,profile.BaseId);
        var receipt=new TerminalRewardReceipt();
        var bags=new AltarBagEvidence();
        receipt.Prepare(Codex,Altar,3,T.AddSeconds(-1));
        Assert.True(receipt.Prepare(Codex,Altar,3,T));
        bags.SampleBefore(Codex,Altar,3,3,T.AddSeconds(-1));
        bags.SampleBefore(Codex,Altar,3,3,T);
        Assert.True(ResultAltarPolicy.CanConfirm(profile,Altar,Altar,false,0,1,0,0,false));
        foreach(int ms in new[]{63,250,500,90179})
        {
            Assert.False(receipt.Increased(Codex,Altar,3,false));
            Assert.False(bags.Corroborated(Codex,Altar,3,3,3,T.AddMilliseconds(ms),true,false));
        }
        Assert.True(TerminalRewardReceipt.BlockExit(false,true,4,100,true,true,false));
        Assert.Equal(0,receipt.Delta);
    }

    [Fact]
    public void Matching_baselines_and_two_consistent_physical_readings_resolve_a_stale_total()
    {
        var b=new AltarBagEvidence();
        b.SampleBefore(Codex,Altar,3,3,T.AddSeconds(-1));
        b.SampleBefore(Codex,Altar,3,3,T);
        Assert.False(b.Corroborated(Codex,Altar,3,3,4,T.AddMilliseconds(63),true,false));
        Assert.False(b.Corroborated(Codex,Altar,3,3,4,T.AddMilliseconds(312),true,false));
        Assert.True(b.Corroborated(Codex,Altar,3,3,4,T.AddMilliseconds(313),true,false));
        Assert.Equal(4,b.Last);
    }

    [Theory]
    [InlineData(3,4,3,true,false,false)]
    [InlineData(3,4,3,false,false,true)]
    [InlineData(3,4,3,true,true,true)]
    [InlineData(3,5,3,true,false,true)]
    [InlineData(2,4,3,true,false,true)]
    [InlineData(null,4,3,true,false,true)]
    [InlineData(3,null,3,true,false,true)]
    [InlineData(3,4,null,true,false,true)]
    [InlineData(3,4,2,true,false,true)]
    public void Missing_or_conflicting_evidence_does_not_bypass_checks(int? initial,int? seen,int? total,bool completed,bool failed,bool same)
    {
        var b=new AltarBagEvidence();
        b.SampleBefore(Codex,Altar,3,initial,T.AddSeconds(-1));
        b.SampleBefore(Codex,Altar,3,initial,T);
        for(int i=0;i<=4;i++)
            Assert.False(b.Corroborated(Codex,same?Altar:Altar+1,3,total,seen,T.AddMilliseconds(150*i),completed,failed));
    }

    [Fact]
    public void A_temporary_stack_split_or_disappearing_container_resets_the_confirmation_window()
    {
        var b=new AltarBagEvidence();
        b.SampleBefore(Codex,Altar,3,3,T.AddSeconds(-1));
        b.SampleBefore(Codex,Altar,3,3,T);
        bool Sample(int? n,int ms)=>b.Corroborated(Codex,Altar,3,3,n,T.AddMilliseconds(ms),true,false);
        Assert.False(Sample(4,60));
        Assert.False(Sample(3,290));
        Assert.False(Sample(4,420));
        Assert.False(Sample(null,600));
        Assert.False(Sample(4,800));
        Assert.False(Sample(4,3300));
        Assert.True(Sample(4,3700));
        Assert.False(b.Corroborated(23177,Altar,3,3,4,T.AddSeconds(4),true,false));
    }

    [Fact]
    public void Rendering_is_opt_in_resumes_on_focus_and_does_not_change_player_settings()
    {
        Assert.False(new FsdSettings().PauseBackgroundRendering);
        Assert.False(JsonSerializer.Deserialize<FsdSettings>("{}")!.PauseBackgroundRendering);
        Assert.True(JsonSerializer.Deserialize<FsdSettings>("{\"PauseBackgroundRendering\":true}")!.PauseBackgroundRendering);
        Assert.False(JsonSerializer.Deserialize<FsdSettings>("{\"PauseBackgroundRendering\":false}")!.PauseBackgroundRendering);
        Assert.Equal("wildfire",GuideTheme.PaperId);
        for(int m=0;m<32;m++)
            Assert.Equal(m==15,BackgroundRendering.Eligible((m&1)!=0,(m&2)!=0,(m&4)!=0,(m&8)!=0,(m&16)!=0));
        long due=0;
        Assert.True(BackgroundRendering.Draw(500,500,ref due));
        Assert.False(BackgroundRendering.Draw(501,501,ref due));
        Assert.False(BackgroundRendering.Draw(5499,5499,ref due));
        Assert.True(BackgroundRendering.Draw(5500,5500,ref due));
        Assert.True(BackgroundRendering.Draw(5501,0,ref due));
        Assert.Equal(0,due);
        Assert.True(BackgroundRendering.Draw(5600,5600,ref due));
        Assert.True(BackgroundRendering.Draw(6110,5600,ref due));
        Assert.True(BackgroundRendering.Draw(6120,7000,ref due));
    }

    [Theory]
    [InlineData(1,191,200,"PotD-F191-200")]
    [InlineData(2,1,10,"HoH-F1-10")]
    [InlineData(3,99,99,"EO-F99")]
    [InlineData(4,91,100,"PT-F91-100")]
    public void Historical_plain_and_compressed_logs_use_observed_floors(int dungeon,int first,int last,string expected)
    {
        var root=Directory.CreateTempSubdirectory("ddh-ranges-");
        try
        {
            string name="20261231-213258-DeepDungeonIdle-ddrun.jsonl";
            string path=Path.Combine(root.FullName,name);
            string Row(string type,object data)=>JsonSerializer.Serialize(new {eventType=type,data})+"\n";
            string content=Row("entry-response",new {floor=1,dungeon})+
                Row("sprint-state",new {dungeon=0,floor=0})+
                Row("duty-inactivity",new {stage="entry",dungeon,floor=first})+
                Row("coord-encounter-plan",new {payload=new string('x',135000)})+
                Row("floor-transition-ended",new {floor=last})+
                Row("run-recorder-closing",new {floor=0,details=new {floor=140}})+"{\"eventType\":";
            File.WriteAllText(path,content);
            Assert.Equal(expected,RunFloorLabel.Read(new(path)).Tag);
            using(var z=new GZipStream(File.Create(path+".gz"),CompressionMode.Compress))
            using(var writer=new StreamWriter(z))writer.Write(content);
            Assert.Equal(expected,RunFloorLabel.Read(new(path+".gz")).Tag);
            var zip=DeepDungeonRunLogExporter.Export(root.FullName,Path.Combine(root.FullName,"export"),"DDH",DateTime.UtcNow,name);
            Assert.Contains(expected,Path.GetFileName(zip));
            using var archive=ZipFile.OpenRead(zip);
            Assert.NotNull(archive.GetEntry(name));
        }
        finally {root.Delete(true);}
    }

    [Fact]
    public void Recorder_persists_floor_range_even_when_the_closing_frame_has_already_unloaded()
    {
        var dir=Directory.CreateTempSubdirectory("ddh-range-");
        try
        {
            using var r=new DeepDungeonRunRecorder("DeepDungeonIdle-ddrun","test",dir.FullName);
            r.Record("duty-inactivity",new {stage="entry",dungeon=4,floor=91});
            r.Record("result-room-entered",new {floor=100,dungeonId=4});
            r.Record("run-recorder-closing",new {floor=0});
            Assert.Equal("PT-F91-100",RunFloorLabel.Read(new(r.FilePath)).Tag);
            using var stream=new FileStream(r.FilePath,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
            using var lines=new StreamReader(stream);
            using var json=JsonDocument.Parse(lines.ReadToEnd().TrimEnd().Split('\n').Last());
            var summary=json.RootElement.GetProperty("data");
            Assert.Equal(91,summary.GetProperty("firstFloor").GetInt32());
            Assert.Equal(100,summary.GetProperty("lastFloor").GetInt32());
            Assert.Equal(4,summary.GetProperty("dungeonId").GetInt32());
        }
        finally {dir.Delete(true);}
    }

    [Fact]
    public void A_planned_entry_is_labelled_separately_and_never_counts_as_a_visited_floor()
    {
        var dir=Directory.CreateTempSubdirectory("ddh-plan-");
        try
        {
            var path=Path.Combine(dir.FullName,"run.jsonl");
            File.WriteAllText(path,JsonSerializer.Serialize(new {eventType="run-recorder-closing",
                data=new {floor=0,details=new {scenario="PT 死灵术士 (1 层)"}}}));
            Assert.Equal("PT-Entry1",RunFloorLabel.Read(new(path)).Tag);
            File.WriteAllText(path,JsonSerializer.Serialize(new {eventType="farming-entry-observed",
                data=new {expectedDungeon=2,entryFloor=21}})+Environment.NewLine);
            var plan=RunFloorLabel.Read(new(path));
            Assert.Equal("HoH-Entry21",plan.Tag);
            Assert.Equal(0,plan.First);
            File.AppendAllText(path,JsonSerializer.Serialize(new {eventType="floor-changed",
                data=new {dungeon=2,floor=31}})+Environment.NewLine);
            Assert.Equal("HoH-F31",RunFloorLabel.Read(new(path)).Tag);
        }
        finally {dir.Delete(true);}
    }

}
