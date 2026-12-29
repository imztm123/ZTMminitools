using Lumina.Excel.Sheets;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

internal static class ItemActionCompat
{
    public static uint GetActionId(in ItemAction action) => action.Action.RowId;
}
