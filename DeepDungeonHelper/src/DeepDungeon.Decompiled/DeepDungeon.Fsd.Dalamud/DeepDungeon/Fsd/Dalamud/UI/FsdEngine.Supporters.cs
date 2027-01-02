#nullable enable
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal enum SupporterTier { Sun, Moon, Star }
internal readonly record struct Supporter(SupporterTier Tier, string? Nickname)
{
    internal string Label => Nickname ?? L10n.Text("匿名支持者", "Anonymous supporter");
    internal string Tooltip => Tier switch
    {
        SupporterTier.Sun => L10n.Text("感谢您无私的开源分享", "Thank you for sharing your work as open source."),
        SupporterTier.Moon => L10n.Text("感谢您对ddh的大力支持", "Thank you for your generous support of DDH."),
        _ => L10n.Text("点滴支持助力ddh走得更远", "Every contribution helps DDH go further.")
    };
}

internal static class SupporterList
{
    internal static readonly Supporter[] Entries =
    [
        new(SupporterTier.Sun, "transparent-duck"),
        new(SupporterTier.Moon, "狐狸"),
        new(SupporterTier.Moon, "Rin"),
        new(SupporterTier.Moon, "Shinyu"),
        new(SupporterTier.Star, "chiy"),
        new(SupporterTier.Star, null)
    ];

    internal static Vector4 Ink(SupporterTier tier, bool paper, bool blocks) => tier switch
    {
        SupporterTier.Sun => Rgb(blocks ? 0x784305 : paper ? 0x904510 : 0xffd570),
        SupporterTier.Moon => Rgb(blocks ? 0x263c65 : paper ? 0x474570 : 0xb4caff),
        _ => Rgb(blocks ? 0x195030 : paper ? 0x245745 : 0x99ead3)
    };

    internal static bool Fits(float used, float item, float gap, float available) =>
        used > 0 && used + gap + item <= available;
}

internal partial class FsdEngine
{
    private bool _focusThanks;
    private void DrawSupporters()
    {
        var title = L10n.Text("特别鸣谢", "Special thanks");
        if (_focusThanks) { ImGui.SetNextItemOpen(true, ImGuiCond.Always); _focusThanks = false; }
        Highlight(title);
        if (!ImGui.CollapsingHeader(title + "###ddhSpecialThanks")) return;
        ImGui.TextWrapped(L10n.Text("感谢原作者打下的基础与大家的发电支持！",
            "Thank you to the original author for laying the groundwork and to everyone supporting DDH!"));
        ImGui.Spacing();
        float em = ImGui.GetFontSize();
        float room = ImGui.GetContentRegionAvail().X;
        float gap = 1.45f * em, pad = .36f * em, used = 0;
        foreach (var person in SupporterList.Entries)
        {
            string label = person.Label;
            float item = em + pad + ImGui.CalcTextSize(label).X;
            if (SupporterList.Fits(used, item, gap, room))
            {
                ImGui.SameLine(0, gap);
                used += gap;
            }
            else used = 0;
            ImGui.BeginGroup();
            var pos = ImGui.GetCursorScreenPos();
            ImGui.Dummy(new Vector2(em));
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(person.Tooltip);
            DrawSupporterMark(person.Tier, pos + new Vector2(em * .5f), em * .47f);
            ImGui.SameLine(0, pad);
            if (item <= room) ImGui.TextUnformatted(label);
            else
            {
                ImGui.PushTextWrapPos(0);
                ImGui.TextUnformatted(label);
                ImGui.PopTextWrapPos();
            }
            ImGui.EndGroup();
            used += item;
        }
        ImGui.Spacing();
    }

    private static void DrawSupporterMark(SupporterTier tier, Vector2 center, float radius)
    {
        var glyph = tier == SupporterTier.Sun ? GuideArt.Glyph.Sun :
            tier == SupporterTier.Moon ? GuideArt.Glyph.Moon : GuideArt.Glyph.Star;
        if (GuideArt.Draw(glyph, center - new Vector2(radius), radius*2)) return;
        var dl = ImGui.GetWindowDrawList();
        uint ink = ImGui.GetColorU32(SupporterList.Ink(tier, Wild, Block));
        Vector2 Polar(float turn, float length) =>
            center + radius * length * new Vector2(MathF.Sin(turn * MathF.Tau), -MathF.Cos(turn * MathF.Tau));
        if (tier == SupporterTier.Sun)
        {
            dl.AddCircleFilled(center, radius * .53f, ink, Block ? 8 : 16);
            for (int i=0;i<8;i++)
                dl.AddLine(Polar(i/8f,.72f), Polar(i/8f,.95f), ink, MathF.Max(1f, radius*.17f));
        }
        else if (tier == SupporterTier.Moon)
        {
            // Two joined arcs leave the cutout transparent, including on a highlighted row.
            var top = Polar(.07f, .95f);
            var bottom = Polar(.43f, .95f);
            Vector2 outer = top, inner = top;
            int steps = Block ? 8 : 16;
            for (int i=1;i<=steps;i++)
            {
                float t = (float)i / steps;
                var a = i==steps ? bottom : Polar(.07f - .64f*t, .95f);
                var b = Vector2.Lerp(top,bottom,t) - Vector2.UnitX * (radius * .53f * MathF.Sin(MathF.PI*t));
                if (i>1) dl.AddTriangleFilled(outer,inner,a,ink);
                if (i<steps) dl.AddTriangleFilled(inner,b,a,ink);
                outer=a;
                inner=b;
            }
        }
        else
        {
            for (int i=0;i<5;i++)
            {
                var tip = Polar(i*.2f,1);
                dl.AddTriangleFilled(center,Polar(i*.2f-.1f,.48f),tip,ink);
                dl.AddTriangleFilled(center,tip,Polar(i*.2f+.1f,.48f),ink);
            }
        }
    }
}
