using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed partial class GoldReceipt
{
    partial void TraceGoldWindow()=>TwNativeLog.BeginGoldWindow();
    partial void DescribeVariant(NativeDeepDungeonLogMessage message)
    {
        var info=TwNativeLog.Candidate(_area,message);
        TwTrace.Emit("tw-chest-result",new {stage="sample-only",message.Sequence,info.kind,info.candidate,
            raw=TwNativeLog.Describe(message)},"gold-variant",info.kind);
    }
}
