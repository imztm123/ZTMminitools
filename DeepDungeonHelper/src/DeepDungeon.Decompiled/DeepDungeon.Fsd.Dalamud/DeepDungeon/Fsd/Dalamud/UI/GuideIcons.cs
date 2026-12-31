#nullable enable
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures.TextureWraps;
using DeepDungeon.Fsd.Runtime;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

// Native IDs for UI concepts. Actual inventory items keep their sheet IDs.
public static class GuideIcons
{
    public const uint Offset=102, GroundParty=82;
    internal const uint Dungeon=7, Mode=57, Role=56, Floor=60446, Layers=23, Guide=21,
        Sprint=104, Knockback=822, Speed=2878, Forced=41, Hoard=116, Intuition=27916, Status=42,
        Shield=81, Boots=46391, Pack=53496, Search=46;
    internal static uint Preset(PresetFeature feature) => feature switch
    {
        PresetFeature.Timing => 3018,
        PresetFeature.Rescue => 3655,
        PresetFeature.Burst => 2669,
        PresetFeature.Loot => 64690,
        PresetFeature.Magicite => 27966,
        _ => 0
    };
    internal static string Fallback(uint id) => id switch
    {
        3018=>"T", 3655=>"+", 2669=>"!", 64690=>"6", 27966=>"M",
        Dungeon=>"D", Mode=>"N", Role=>"P", Floor=>"^", Layers=>"L", Guide=>"?",
        Sprint=>">", Knockback=>"K", Speed=>">>", Forced=>"F", Hoard=>"$", Intuition=>"i",
        Status=>"=", Shield=>"S", Boots=>">", Pack=>"B", Offset=>"Y", GroundParty=>"P", Search=>"?",
        _=>"+"
    };
}

internal partial class FsdEngine
{
    private IDalamudTextureWrap? IconWrap(uint id)
    {
        try
        {
            var texture = GetIconTexture(id);
            if (texture!=null && texture.TryGetWrap(out var wrap,out _) && wrap!=null) return wrap;
        }
        catch (Exception) { _iconTextureCache[id]=null; }
        return null;
    }

    private void DrawGlyph(GuideArt.Glyph glyph, uint fallback)
    {
        float side = ImGui.GetFrameHeight();
        if (!GuideArt.Draw(glyph, ImGui.GetCursorScreenPos(), side))
            PaintIcon(fallback, ImGui.GetCursorScreenPos(), side);
        ImGui.Dummy(new Vector2(side));
        ImGui.SameLine();
    }

    private void PaintIcon(uint id,Vector2 p,float side)
    {
        var dl=ImGui.GetWindowDrawList();
        p=Vector2.Round(p);
        var end=p+new Vector2(MathF.Round(side));
        if (IconWrap(id) is { } wrap)
        {
            dl.AddImage(wrap.Handle,p,end,Vector2.Zero,Vector2.One,ImGui.GetColorU32(Vector4.One));
            return;
        }
        // The same slot stays legible during delayed loading or on older clients.
        if (DrawFallback(id,p,side)) return;
        var mark=GuideIcons.Fallback(id);
        var text=ImGui.CalcTextSize(mark);
        if (text.X>side) { mark=">"; text=ImGui.CalcTextSize(mark); }
        dl.AddRectFilled(p,end,ImGui.GetColorU32(Light?Rgb(0xe7d8ad):Rgb(0x363958)),Block?0:2);
        dl.AddRect(p,end,ImGui.GetColorU32(Gold),Block?0:2);
        dl.AddText(Vector2.Round((p+end-text)*.5f),ImGui.GetColorU32(Gold),mark);
    }

    private static bool DrawFallback(uint id, Vector2 p, float size)
    {
        var dl=ImGui.GetWindowDrawList();
        var color=Tone(Gold);
        float weight=Math.Max(1.4f,size/11);
        Vector2 P(float x,float y)=>p+new Vector2(x,y)*(size/16f);
        void Line(int x,int y,int ex,int ey)=>dl.AddLine(P(x,y),P(ex,ey),color,weight);
        switch(id)
        {
            case 3018:
                dl.AddCircle(P(8,9),size*.34f,color,Block?8:16,weight);
                Line(8,5,8,9); Line(8,9,11,10); Line(6,1,10,1);
                break;
            case 3655:
                dl.AddRectFilled(P(6,2),P(10,14),Tone(SuccessText));
                dl.AddRectFilled(P(2,6),P(14,10),Tone(SuccessText));
                break;
            case 2669:
                for (int i=0;i<8;i++)
                {
                    float a=i*MathF.PI/4;
                    var axis=new Vector2(MathF.Cos(a),MathF.Sin(a))*size;
                    dl.AddLine(P(8,8)+axis*.2f,P(8,8)+axis*.43f,Tone(ErrorText),weight);
                }
                dl.AddCircleFilled(P(8,8),size*.135f,color);
                break;
            case 64690:
                dl.AddRect(P(2,2),P(14,14),color,Block?0:2,ImDrawFlags.None,weight);
                for(int j=4;j<=12;j+=4) dl.AddCircleFilled(P(j,16-j),size*.086f,color);
                break;
            case 27966:
                dl.AddQuad(P(8,1),P(14,7),P(8,15),P(2,7),color,weight);
                Line(2,7,14,7);Line(8,1,8,15);
                break;
            case GuideIcons.Shield:
                Line(2,4,8,2);Line(8,2,14,4);Line(2,4,3,10);Line(14,4,13,10);
                Line(3,10,8,14);Line(13,10,8,14);Line(8,2,8,14);
                break;
            case GuideIcons.Boots: case GuideIcons.Sprint: case GuideIcons.Speed:
                Line(2,4,7,8);Line(7,8,2,12);Line(8,4,13,8);Line(13,8,8,12);
                break;
            case GuideIcons.Pack:
                dl.AddRect(P(3,4),P(13,14),color,2,ImDrawFlags.None,weight);
                Line(6,4,6,2);Line(6,2,10,2);Line(10,2,10,4);Line(3,9,13,9);Line(8,9,8,11);
                break;
            case GuideIcons.Search:
                dl.AddCircle(P(6,6),size*.28f,color,12,weight);
                Line(9,9,14,14);
                break;
            case GuideIcons.Floor:
                for(int i=0;i<3;i++) dl.AddRectFilled(P(2+4*i,10-4*i),P(6+4*i,14),color);
                break;
            case GuideIcons.Role: case GuideIcons.GroundParty:
                dl.AddCircleFilled(P(5,5),size*.16f,color);
                dl.AddCircleFilled(P(11,6),size*.13f,color);
                dl.AddRectFilled(P(1,9),P(9,14),color,2);dl.AddRectFilled(P(10,10),P(15,14),color,2);
                break;
            default:return false;
        }
        return true;
    }

    private enum Metal { Gold, Silver, Bronze }
    private static void DrawCoffer(Metal metal)
    {
        var dl=ImGui.GetWindowDrawList();
        float size=ImGui.GetFrameHeight(), u=size/16;
        Vector2 p=ImGui.GetCursorScreenPos();
        var (edge,face,shine,inset)=metal switch
        {
            Metal.Gold => (0x674016,0xe39b22,0xffec8c,0xaa5513),
            Metal.Silver => (0x344961,0x9cb6cf,0xeffaff,0x527294),
            _ => (0x592d20,0xc57a51,0xffba85,0x8e4628)
        };
        int ink=Block?0x1b211b:Wild?0x392514:0x120f22;
        void Box(int x,int y,int w,int h,int c) =>
            dl.AddRectFilled(Vector2.Round(p+new Vector2(x,y)*u),Vector2.Round(p+new Vector2(x+w,y+h)*u),ImGui.GetColorU32(Rgb(c)));
        Box(1,5,14,9,ink); Box(2,4,12,1,ink); Box(3,3,10,1,ink);
        Box(2,5,12,8,edge); Box(3,4,10,1,face);
        Box(2,6,12,6,face); Box(2,5,12,1,shine);
        Box(4,6,8,6,inset); Box(5,6,6,1,face); Box(5,9,6,2,face);
        Box(2,7,12,1,ink); Box(2,8,12,1,edge);
        Box(3,5,1,7,shine); Box(12,5,1,7,shine);
        Box(6,7,4,4,ink); Box(7,7,2,3,shine); Box(7,9,2,1,face);
        if(metal==Metal.Gold) { Box(12,1,1,5,shine); Box(10,3,5,1,shine); }
        if(metal==Metal.Silver) { Box(4,4,2,1,shine); Box(10,4,2,1,shine); }
        if(metal==Metal.Bronze) { Box(5,10,1,2,edge); Box(10,10,1,2,edge); }
        ImGui.Dummy(new Vector2(size));
        ImGui.SameLine();
    }

    private static void InlineIfFits(float width)
    {
        float right=ImGui.GetCursorScreenPos().X+ImGui.GetContentRegionAvail().X;
        if (ImGui.GetItemRectMax().X+ImGui.GetStyle().ItemSpacing.X+width<=right) ImGui.SameLine();
    }

    private static void WrapColor(Vector4 color,string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text,color);
        ImGui.PushTextWrapPos(0);
        try { ImGui.TextUnformatted(text); }
        finally { ImGui.PopTextWrapPos(); ImGui.PopStyleColor(); }
    }

    private static bool Danger(string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text,ErrorText);
        ImGui.PushStyleColor(ImGuiCol.Button,Block ? Rgb(0xdcb2a0) : Wild ? Rgb(0x432821) : Rgb(0x462a3b));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered,Light?Rgb(0xffc8ad):Rgb(0x693344));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive,Light?Rgb(0xe0a78b):Rgb(0x593142));
        try { return ImGui.SmallButton(text); }
        finally { ImGui.PopStyleColor(4); }
    }
}