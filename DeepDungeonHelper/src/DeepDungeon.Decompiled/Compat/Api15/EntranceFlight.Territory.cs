using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

internal sealed partial class EntranceFlight
{
    static unsafe partial void CheckTerritory(ref bool allowed)
    {
        var territory=TerritoryInfo.Instance();
        allowed=allowed && territory!=null && !territory->FlyingDisabled &&
            !territory->MountsAndOrnamentsDisabled && !territory->LalafellOnly;
    }
}
