#nullable enable
using System;
using FFXIVClientStructs.FFXIV.Component.GUI;
using FFXIVClientStructs.FFXIV.Client.UI;
#if DDH_TW
using ChatFlags = FFXIVClientStructs.FFXIV.Client.UI.UIModule.UiFlags;
#else
using ChatFlags = FFXIVClientStructs.FFXIV.Client.UI.UiFlags;
#endif

namespace DeepDungeon.Fsd.Dalamud;

// Use only the native chat channel. Never show a chat layer we didn't hide.
internal sealed class ScreenshotChat(Func<bool?> visible, Func<bool,bool> setVisible)
{
    internal bool Owned { get; private set; }

    internal static ScreenshotChat Native() => new(IsVisible, SetVisible);

    private static unsafe bool? IsVisible()
    {
        static bool? Shown(string name)
        {
            var addon = (AtkUnitBase*)Service.GameGui.GetAddonByName(name, 1).Address;
            return addon == null ? null : addon->IsVisible;
        }
        bool? main = Shown("ChatLog");
        if (main == true || Shown("ChatLogPanel_0") == true || Shown("ChatLogPanel_1") == true ||
            Shown("ChatLogPanel_2") == true || Shown("ChatLogPanel_3") == true) return true;
        return main;
    }

    private static unsafe bool SetVisible(bool show)
    {
        var module = UIModule.Instance();
        if (module == null) return false;
        module->ToggleUi(ChatFlags.Chat, show, true);
        return true;
    }

    internal bool Apply(bool hide)
    {
        try
        {
            if (!hide)
            {
                if (!Owned) return true;
                if (!setVisible(true)) return false;
                Owned = false;
                return true;
            }
            if (Owned) return true; // native hides may nest, always balance a single request
            var shown = visible();
            if (shown != true) return shown == false;
            return Owned = setVisible(false);
        }
        catch (Exception) { return false; }
    }

    internal bool Hidden()
    {
        try { return visible() == false; }
        catch (Exception) { return false; }
    }
}
