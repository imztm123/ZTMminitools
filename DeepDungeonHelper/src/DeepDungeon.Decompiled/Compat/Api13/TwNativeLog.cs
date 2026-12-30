#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using DeepDungeon.Fsd.Dalamud.GameState;
using Lumina.Excel.Sheets;
using OmenTools.Extensions;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

// Log IDs have distinct parameter meanings. Never retain a chat payload, actor name,
// address or item string in an exported event.
internal static class TwNativeLog
{
    internal static bool Watched(uint id) => id is 7222 or 9208 or 9209 or 7256 or 7272 or 7273 or 7274 or 9217 or 10287 or 11251;
    internal static object Describe(NativeDeepDungeonLogMessage message)
    {
        bool numeric=!message.HasString && message.ParameterCount>0;
        uint? first=numeric && (message.Id is 7222 or 9208 or 10287) && message.Value1<=65535 ? message.Value1 : null;
        uint? second=numeric && message.ParameterCount>=2 && message.Id is 9209 or 11251 && message.Value2<=16 ? message.Value2 : null;
        return new
        {
            id=message.Id,sequence=message.Sequence,parameters=message.ParameterCount,
            hasString=message.HasString,length=message.StringBytes.Length,
            source=message.HasString?"ShowLogMessageString":message.ParameterCount switch
            {
                0=>"ShowLogMessage",1=>"ShowLogMessageUInt",2=>"ShowLogMessageUIntUInt",
                3=>"ShowLogMessageUIntUIntUInt",_=>"unknown"
            },
            value1=first,value2=second,thirdPresent=message.ParameterCount>=3
        };
    }

    private static long _windowEnd;
    internal static void BeginGoldWindow() =>
        System.Threading.Interlocked.Exchange(ref _windowEnd,System.Environment.TickCount64+1800);
    internal static void Observe(NativeDeepDungeonLogMessage message)
    {
        if(!Watched(message.Id))
        {
            // Identify missing log variants near a real gold interaction. No
            // chat text, raw values, pointers or permission to consume items.
            if(System.Environment.TickCount64 < System.Threading.Interlocked.Read(ref _windowEnd))
                TwTrace.Emit("tw-chest-result",new {stage="nearby-log",message.Id,message.Sequence,
                    message.ParameterCount,message.HasString},"gold-nearby",message.Id.ToString());
            return;
        }
        TwTrace.Emit("tw-native-log",Describe(message),"native-id-"+message.Id,
            $"{message.ParameterCount}/{message.HasString}/{(message.Id==7222 && message.Value1<=38 ? message.Value1 : 0)}",sticky:true);
    }

    internal static int? UniqueMatch(string? value,IEnumerable<(int Slot,string Name)> names)
    {
        if(string.IsNullOrWhiteSpace(value) || value.Length>128)return null;
        int? candidate=null;
        foreach(var (slot,name) in names)
        {
            if(slot is <0 or >15 || !string.Equals(name,value,StringComparison.Ordinal))continue;
            if(candidate.HasValue && candidate!=slot)return null;
            candidate=slot;
        }
        return candidate;
    }

    // Alternative parameter shapes are observations only until a TW sample
    // proves their meaning. This runs on the framework thread, never in a hook.
    internal static (int? candidate,string kind) Candidate(uint dungeon,NativeDeepDungeonLogMessage message)
    {
        if(message.Id!=7222 || message.ParameterCount!=1)return (null,"unrecognized-parameters");
        try
        {
            string? name;
            if(message.HasString)
            {
                if(!TwRowReader.Plain(message.StringBytes.Span,out var text))return (null,"invalid-text");
                name=text;
            }
            else if(message.Value1 is >38 and <=65535)
                name=Service.DataManager.GetExcelSheet<Item>()?.GetRowOrDefault(message.Value1)?.Name.ExtractText().Trim();
            else return (null,"unrecognized-row");
            var table=Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.DeepDungeon>()?.GetRowOrDefault(dungeon);
            if(!table.HasValue || string.IsNullOrWhiteSpace(name))return (null,"no-table-match");
            List<(int,string)> names=new();
            for(int i=0;i<Math.Min(16,table.Value.PomanderSlot.Count);i++)
            {
                var row=table.Value.PomanderSlot[i].ValueNullable;
                if(row.HasValue)names.Add((i,row.Value.Name.ExtractText().Trim()));
            }
            return (UniqueMatch(name,names),message.HasString?"string-observed":"item-row-observed");
        }
        catch(Exception e){return (null,e.GetType().Name);}
    }
}
