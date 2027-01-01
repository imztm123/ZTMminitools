#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

// Only actual in-duty observations can claim a floor. In particular, ignore
// entryFloor, saved-slot previews and a zero floor in the shutdown snapshot.
internal readonly record struct RunFloorLabel(int Dungeon,int First,int Last,int Entry=0)
{
    internal string Code => Dungeon switch { 1=>"PotD",2=>"HoH",3=>"EO",4=>"PT",_=>"DD" };
    internal string Tag => Last==0 ? Entry>0 ? $"{Code}-Entry{Entry}" : "" : First==Last ? $"{Code}-F{First}" : $"{Code}-F{First}-{Last}";
    internal string Display(bool english)
    {
        if (Last==0 && Entry==0) return english ? "No floor recorded" : "未记录层数";
        string area=english ? Code : Dungeon switch { 1=>"死宫",2=>"天宫",3=>"U宫",4=>"妖宫",_=>"DD" };
        if (Last==0) return english ? $"{area} · Entry plan F{Entry}" : $"{area} · 计划入场 {Entry} 层";
        string floors=First==Last ? $"{First}" : $"{First}–{Last}";
        return english ? $"{area} F{floors}" : $"{area} {floors} 层";
    }

    internal RunFloorLabel Add(int dungeon,int floor)
    {
        if (dungeon is <0 or >4 || floor<=0 || floor>(dungeon==0 || dungeon==1 ? 200 : 100)) return this;
        if (Entry>0 && First==0) return new(dungeon!=0 ? dungeon : Dungeon,floor,floor);
        if (Dungeon!=0 && dungeon!=0 && dungeon!=Dungeon) return this;
        if (dungeon==0) dungeon=Dungeon;
        if (dungeon>1 && floor>100) return this;
        return new(dungeon, First==0 ? floor : Math.Min(First,floor), Math.Max(Last,floor));
    }

    private RunFloorLabel Planned(int dungeon,int entry) =>
        First==0 && dungeon is >=1 and <=4 && entry>=1 && entry<=(dungeon==1?200:100)
            ? new(dungeon,0,0,entry) : this;

    // A travel-only legacy run may end before farming-entry-observed.
    // This is a plan, never evidence that the character entered the duty.
    private RunFloorLabel LegacyEntry(string? scenario)
    {
        if (First!=0 || Entry!=0 || string.IsNullOrWhiteSpace(scenario)) return this;
        var start=scenario.LastIndexOfAny(['(', '（']);
        int space=scenario.IndexOf(' ');
        if (space<=0 || start<=space || start>=scenario.Length-1) return this;
        int dungeon=scenario[..space] switch
        {
            "死宫" or "死宮" or "PotD"=>1, "天宫" or "天宮" or "HoH"=>2, "EO"=>3, "PT"=>4, _=>0
        };
        var range=scenario.AsSpan(start+1).TrimStart();
        if (!range.EndsWith("层)") && !range.EndsWith("層)") &&
            !range.EndsWith("层）") && !range.EndsWith("層）")) return this;
        int n=0;
        while (n<range.Length && char.IsAsciiDigit(range[n])) n++;
        return n is >0 and <=3 && int.TryParse(range[..n],out int value) ? Planned(dungeon,value) : this;
    }

    // Called for only the low-frequency recorder events below.
    internal static bool Marker(string type) => type is "duty-inactivity" or "sprint-state" or
        "farming-entry-observed" or "floor-changed" or "floor-item-strategy" or
        "floor-transition-ended" or "floor-session-created" or "floor-session-destroyed" or
        "duty-completed" or "duty-failed" or "result-room-entered" or "terminal-navigation" or
        "run-recorder-closing" or "floor-object-evidence-refreshed";

    internal RunFloorLabel Track(string type, Dictionary<string,object?> fields)
    {
        static int Number(Dictionary<string,object?> d,string k) =>
            d.TryGetValue(k,out var v) && int.TryParse(v?.ToString(),out var n) ? n : 0;
        if (type=="farming-entry-observed")
            return Planned(Number(fields,"expectedDungeon"),Number(fields,"entryFloor"));
        int area=Number(fields,"dungeon");
        if(area==0) area=Number(fields,"dungeonId");
        int floor=Number(fields,type=="floor-session-destroyed"?"previousFloor":"floor");
        return Add(area,floor);
    }

    // Read bounded prefixes rather than deserializing plans, object tables or
    // player data. A partially written last line never invalidates prior rows.
    private RunFloorLabel Line(ReadOnlySpan<byte> line)
    {
        if (line.Length<20) return this;
        if (line.StartsWith("\uFEFF"u8)) line=line[3..];
        try
        {
            var reader=new Utf8JsonReader(line,false,default);
            bool data=false;
            int area=0,floor=0,first=0,last=0;
            string? type=null, scenario=null;
            while (reader.Read())
            {
                if (reader.TokenType!=JsonTokenType.PropertyName) continue;
                if (reader.CurrentDepth==1)
                {
                    if (reader.ValueTextEquals("eventType"u8))
                    {
                        if (!reader.Read() || reader.TokenType!=JsonTokenType.String) return this;
                        type=reader.GetString();
                        if (type==null || (!Marker(type) && !(First==0 && type=="coord-tick"))) return this;
                    }
                    else if (reader.ValueTextEquals("data"u8)) data=true;
                    continue;
                }
                if (data && type=="run-recorder-closing" && reader.CurrentDepth==3 &&
                    reader.ValueTextEquals("scenario"u8) && reader.Read() && reader.TokenType==JsonTokenType.String)
                {
                    scenario=reader.GetString();
                    continue;
                }
                if (!data || reader.CurrentDepth!=2) continue;
                int field=reader.ValueTextEquals("floor"u8) || reader.ValueTextEquals("Floor"u8) ||
                    type=="farming-entry-observed" && reader.ValueTextEquals("entryFloor"u8) ||
                    type=="floor-session-destroyed" && reader.ValueTextEquals("previousFloor"u8) ? 1 :
                    reader.ValueTextEquals("dungeon"u8) || reader.ValueTextEquals("dungeonId"u8) ||
                    reader.ValueTextEquals("DungeonId"u8) || type=="farming-entry-observed" &&
                    reader.ValueTextEquals("expectedDungeon"u8) ? 2 :
                    reader.ValueTextEquals("firstFloor"u8) ? 3 : reader.ValueTextEquals("lastFloor"u8) ? 4 : 0;
                if(field==0 || !reader.Read() || reader.TokenType!=JsonTokenType.Number ||
                    !reader.TryGetInt32(out var value)) continue;
                if (field==1) floor=value;
                if (field==2) area=value;
                if (field==3) first=value;
                if (field==4) last=value;
                if (type!="run-recorder-closing" && floor>0 && area>0) break;
            }
            if(type==null)return this;
            if (type=="farming-entry-observed")return Planned(area,floor);
            var result=Add(area,floor);
            return type=="run-recorder-closing" ? result.Add(area,first).Add(area,last).LegacyEntry(scenario) : result;
        }
        catch(JsonException) { return this; }
    }

    private static RunFloorLabel Scan(Stream stream)
    {
        byte[] buffer=new byte[65536];
        Span<byte> prefix=stackalloc byte[1024];
        int count=0;
        RunFloorLabel result=default;
        long total=0;
        while(total<512L*1024*1024)
        {
            int n=stream.Read(buffer,0,buffer.Length);
            if(n<=0) break;
            total+=n;
            var rest=buffer.AsSpan(0,n);
            while(!rest.IsEmpty)
            {
                int pos=rest.IndexOf((byte)'\n');
                int copy=Math.Min(pos<0?rest.Length:pos,prefix.Length-count);
                rest[..copy].CopyTo(prefix[count..]);
                count+=copy;
                if(pos<0) break;
                result=result.Line(prefix[..count]);
                count=0;
                rest=rest[(pos+1)..];
            }
        }
        return count>0 ? result.Line(prefix[..count]) : result;
    }

    internal static RunFloorLabel Read(FileInfo file)
    {
        try
        {
            if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) return default;
            using var raw=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            if(file.Extension.Equals(".gz",StringComparison.OrdinalIgnoreCase))
            {
                using var gz=new GZipStream(raw,CompressionMode.Decompress);
                return Scan(gz);
            }
            return Scan(raw);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException) { return default; }
    }
}

// Only one background reader at a time. A dropdown can show times and start
// an export immediately while older compressed logs are being indexed.
internal sealed class RunFloorIndex : IDisposable
{
    private readonly Dictionary<string,(long size,long at,RunFloorLabel label)> _cache=new(StringComparer.OrdinalIgnoreCase);
    private int _running;
    private volatile bool _disposed;

    internal RunFloorLabel? Lookup(FileInfo file)
    {
        lock(_cache)
            return _cache.TryGetValue(file.FullName,out var entry) && entry.size==file.Length &&
                entry.at==file.LastWriteTimeUtc.Ticks ? entry.label : null;
    }

    internal void Load(FileInfo[] logs)
    {
        if (_disposed || logs.Length==0 || Interlocked.Exchange(ref _running,1)!=0) return;
        _=Task.Run(()=>
        {
            try
            {
                foreach(var file in logs)
                {
                    if(_disposed) break;
                    if(Lookup(file).HasValue)continue;
                    var result=RunFloorLabel.Read(file);
                    lock(_cache)
                    {
                        if (_cache.Count>=RunLogArchive.MaxFiles*2) _cache.Clear();
                        _cache[file.FullName]=(file.Length,file.LastWriteTimeUtc.Ticks,result);
                    }
                }
            }
            catch(Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            finally { Volatile.Write(ref _running,0); }
        });
    }

    public void Dispose() => _disposed=true;
}
