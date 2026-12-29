using System.Runtime.InteropServices;
using GameCharacter = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;

namespace DeepDungeon.Fsd.Dalamud;

internal static class CharacterLayoutCompat
{
    public static readonly int RepresentationContainerOffset =
        (int)Marshal.OffsetOf<GameCharacter>(nameof(GameCharacter.RepresentationContainer));
}
