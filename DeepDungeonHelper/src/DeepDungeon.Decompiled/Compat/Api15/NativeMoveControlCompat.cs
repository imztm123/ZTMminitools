using FFXIVClientStructs.FFXIV.Client.Game.Character;

namespace DeepDungeon.Fsd.Dalamud;

internal static unsafe class NativeMoveControlCompat
{
    public static FFXIVClientStructs.FFXIV.Client.Game.Control.MoveControl.MoveController* Get(Character* character)
        => character == null ? null : &character->MoveController;
}
