#nullable enable
using System;
using Dalamud.Game.Text.SeStringHandling;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace DeepDungeon.Fsd.Dalamud.GameState;

// Keep the exact popup instance. A character name may be surrounded by
// SeString colour/link payloads, especially on the API 13 client.
internal static unsafe class VerifiedQuestion
{
    internal static string Decode(ReadOnlySpan<byte> bytes) =>
        bytes.Length is >0 and <=4096 ? SeString.Parse(bytes).TextValue : string.Empty;

    internal static string Text(AtkTextNode* node) =>
        node==null ? string.Empty : Decode(node->NodeText.AsSpan());

    internal static bool Read(AtkUnitBase* dialog,out string question)
    {
        question=string.Empty;
        if (dialog==null || !dialog->IsReady || !dialog->IsVisible) return false;
        var node=((AddonSelectYesno*)dialog)->PromptText;
        if (node==null) node=dialog->GetTextNodeById(2);
        question=Text(node);
        return !string.IsNullOrWhiteSpace(question);
    }
}
