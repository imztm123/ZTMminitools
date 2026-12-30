#if !DDH_TW
namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private DdhSmartDiveTpFeature? _smartDiveTp;

    private DdhSmartDiveTpFeature SmartDiveTp =>
        _smartDiveTp ??= new DdhSmartDiveTpFeature(_configuration);

    private void DrawSmartDiveTpOptions()
    {
        SmartDiveTp.DrawOptions();
    }

    internal object HandleSmartDiveTpCommand(string[] args)
    {
        return SmartDiveTp.HandleCommand(args);
    }
}
#endif
