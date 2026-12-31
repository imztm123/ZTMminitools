#nullable enable
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

// The art is packaged in the UI assembly. These are shared references;
// Dalamud owns the textures. Never keep the per-frame wrap.
internal static class GuideArt
{
    internal const string IconsName = "DDH.Guide.Icons.png", BannerName = "DDH.Guide.Banners.png";
    private static ISharedImmediateTexture? _icons, _banners;
    private static long _iconsRetry, _bannersRetry;
    private static IDalamudTextureWrap? Resolve(ref ISharedImmediateTexture? slot, ref long retry, string name)
    {
        if (Environment.TickCount64 < retry || Service.TextureProvider == null) return null;
        try
        {
            slot ??= Service.TextureProvider.GetFromManifestResource(typeof(GuideArt).Assembly, name);
            return slot != null && slot.TryGetWrap(out var wrap, out _) ? wrap : null;
        }
        catch
        {
            slot = null;
            retry = Environment.TickCount64 + 15000;
            return null;
        }
    }

    // Keep concept art separate from the game's item and spell icons.
    internal enum Glyph
    {
        Clock, LastStand, Cannon, Die, Ward, Pace, Reserve, Wing, Mini, Sun, Moon, Star,
        Section, Stairs, Map, Sword, Scroll, Go, Torch, Palace1, Palace2, Palace3, Palace4,
        Heaven1, Heaven2, Heaven3, Orthos1, Orthos2, Orthos3, Pilgrim1, Pilgrim2, Pilgrim3
    }

    internal static Glyph? Sack(uint item) => item switch
    {
        >=16170 and <=16173 => Glyph.Palace1 + (int)(item-16170),
        >=23223 and <=23225 => Glyph.Heaven1 + (int)(item-23223),
        >=38945 and <=38947 => Glyph.Orthos1 + (int)(item-38945),
        >=47104 and <=47106 => Glyph.Pilgrim1 + (int)(item-47104),
        _ => null
    };

    internal static Glyph? Concept(uint key) => key switch
    {
        3018 => Glyph.Clock, 3655 => Glyph.LastStand, 2669 => Glyph.Cannon, 64690 => Glyph.Die,
        GuideIcons.Shield => Glyph.Ward, GuideIcons.Boots => Glyph.Pace, GuideIcons.Pack => Glyph.Reserve,
        GuideIcons.Speed => Glyph.Wing, _ => null
    };

    internal static bool Draw(Glyph glyph, Vector2 at, float size)
    {
        if (size < 1 || (uint)glyph >= 32 ||
            Resolve(ref _icons, ref _iconsRetry, IconsName) is not { } wrap) return false;
        int i = (int)glyph;
        Vector2 atlas = new(576,288), uv = new(4+i%8*72,4+i/8*72);
        ImGui.GetWindowDrawList().AddImage(wrap.Handle,Vector2.Round(at),Vector2.Round(at+new Vector2(size)),
            uv/atlas,(uv+new Vector2(64))/atlas,ImGui.GetColorU32(Vector4.One));
        return true;
    }

    // Only short windows sacrifice the artwork. Width and saved preferences
    // never affect visibility and growing the window immediately restores it.
    internal static bool ShowBanner(float availableHeight, float em) =>
        float.IsFinite(availableHeight) && float.IsFinite(em) && em > 0 && availableHeight >= em * 25f;

    internal static float TitleWidth(float available) => available*(Block ? .56f : Wild ? .54f : .52f);

    internal static void Banner()
    {
        float width=ImGui.GetContentRegionAvail().X;
        if (width < 1) return;
        float e=Em;
        float h=Math.Clamp(MathF.Round(width*.126f),4.4f*e,6.4f*e);
        var pos=Vector2.Round(ImGui.GetCursorScreenPos());
        var end=pos+new Vector2(width,h);
        var draw=ImGui.GetWindowDrawList();
        int i=Block?2:Wild?1:0;
        if(Resolve(ref _banners,ref _bannersRetry,BannerName) is { } wrap)
            draw.AddImage(wrap.Handle,pos,end,new Vector2(0,(192*i+1.5f)/576),new Vector2(1,(192*i+190.5f)/576),0xffffffff);
        else draw.AddRectFilled(pos,end,ImGui.GetColorU32(Rgb(Wild?0x151311:Block?0x0f2828:0x11172f)));
        draw.AddRect(pos,end,ImGui.GetColorU32(Rgb(Wild?0x796a5b:Block?0x454f41:0x51597d)));
        GuideWordmark.Title(pos,width,h);
        string caption=L10n.Text("深层迷宫探索助手","Deep Dungeon Assistant");
        var size=ImGui.CalcTextSize(caption);
        var center=pos+new Vector2(width*.5f,h*.81f);
        uint ink=ImGui.GetColorU32(Rgb(Wild?0xf9dfb3:0xf6ebcd));
        if(size.X+e<width)
        {
            draw.AddText(Vector2.Round(center-size*.5f),ink,caption);
            if (size.X+6*e<width)
            {
                for(int sign=-1;sign<=1;sign+=2)
                {
                    var p=center+Vector2.UnitX*sign*(size.X*.5f+e);
                    draw.AddLine(p+Vector2.UnitX*sign*.41f*e,p+Vector2.UnitX*sign*1.6f*e,ink);
                    if (Block) GuideBlock.Gem(draw,p,.22f*e);
                    else Diamond(p,.25f*e);
                }
            }
        }
        ImGui.Dummy(new(width,h));
    }
}
