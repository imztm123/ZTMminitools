#nullable enable
using System.Diagnostics;
using DeepDungeon.Fsd.Dalamud.Runtime;

namespace DeepDungeon.Fsd.Dalamud;

internal static class TwTrace
{
    internal static bool Enabled=>false;
    [Conditional("DDH_TW")] internal static void Initialize(string config,string version) { }
    [Conditional("DDH_TW")] internal static void Emit(string type,object data,string? key=null,string? state=null,bool sticky=false) { }
    [Conditional("DDH_TW")] internal static void ObserveDuty(uint area,int floor,bool duty,bool loading,bool invalid,int mode) { }
    [Conditional("DDH_TW")] internal static void Annotate(System.Collections.Generic.Dictionary<string,object?>? fields) { }
    [Conditional("DDH_TW")] internal static void Attach(DeepDungeonRunRecorder recorder) { }
    [Conditional("DDH_TW")] internal static void Drain(DeepDungeonRunRecorder? recorder,bool closing=false) { }
    [Conditional("DDH_TW")] internal static void Shutdown() { }
    internal static byte[]? Recent(string folder) => null;
}
