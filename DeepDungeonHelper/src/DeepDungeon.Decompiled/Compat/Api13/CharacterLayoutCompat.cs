using System.Runtime.InteropServices;
using GameCharacter = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;

namespace DeepDungeon.Fsd.Dalamud;

internal static class CharacterLayoutCompat
{
    // API15 Character.RepresentationContainer@7040; API13 Character grew by 16 bytes:
    // its known pre-Representation fields are at -16 (ModelContainer 6936 vs 6952),
    // so the inferred API13 equivalent starts at 7024. API13 does not expose the
    // member itself. Pending TW-client verification.
    public static readonly int RepresentationContainerOffset = 7024;
}
