#nullable enable
using System;
using System.IO;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud;

internal sealed class LauncherGesture
{
    private Vector2 _mouse, _start;
    internal bool Pressed {get;private set;}
    internal bool Dragging {get;private set;}
    internal Vector2 Position {get;private set;}

    internal static float Edge(float em,int percent) =>
        MathF.Round(Math.Clamp(2.45f*em,32,62)*Math.Clamp(percent,
            FsdSettings.MinLauncherScale,FsdSettings.MaxLauncherScale)/100f);

    internal static Vector2 Restore(Vector2 stored,Vector2 min,Vector2 extent,float em)
    {
        bool valid=stored.X is >=0 and <=1 && stored.Y is >=0 and <=1;
        return min+(valid?stored*extent:new Vector2(MathF.Min(em*.75f,extent.X),extent.Y*.30f));
    }

    internal static Vector2 Normalize(Vector2 point, Vector2 min, Vector2 extent) =>
        Vector2.Clamp((point-min)/Vector2.Max(Vector2.One,extent),Vector2.Zero,Vector2.One);

    internal void Press(Vector2 mouse,Vector2 at)
    {
        Pressed=true; Dragging=false; _mouse=mouse; _start=Position=at;
    }

    internal void Move(Vector2 mouse,Vector2 min,Vector2 extent,float threshold)
    {
        if (!Pressed) return;
        var delta=mouse-_mouse;
        if (!Dragging && delta.LengthSquared()<threshold*threshold) return;
        Dragging=true;
        Position=Vector2.Clamp(_start+delta,min,min+extent);
    }

    internal bool Release(bool hovered)
    {
        bool toggle=Pressed && !Dragging && hovered;
        Cancel();
        return toggle;
    }

    internal void Cancel() { Pressed=Dragging=false; }
}

internal partial class FsdEngine
{
    private readonly LauncherGesture _launcher=new();
    private ISharedImmediateTexture? _launcherTexture;
    private long _launcherRetry;

    internal bool DrawLauncher(bool screenshot)
    {
        if (!_configuration.LauncherEnabled || screenshot || Service.ClientState?.IsLoggedIn!=true ||
            Service.GameGui?.GameUiHidden!=false || !Service.PluginInterface.UiBuilder.UiPrepared)
        {
            _launcher.Cancel();
            return false;
        }
        return DrawLauncherWindow();
    }

    private bool DrawLauncherWindow()
    {
        var vp=ImGui.GetMainViewport();
        float em=ImGui.GetFontSize();
        float edge=LauncherGesture.Edge(em,_configuration.LauncherScalePercent);
        Vector2 size=new(edge), pad=new(4);
        var min=vp.WorkPos+pad;
        var extent=vp.WorkSize-size-2*pad;
        if (extent.X<0 || extent.Y<0) { _launcher.Cancel(); return false; }
        var mouse=ImGui.GetMousePos();
        if (_launcher.Pressed)
        {
            if (!float.IsFinite(mouse.LengthSquared()) || Math.Abs(mouse.X)>1e6f || Math.Abs(mouse.Y)>1e6f) _launcher.Cancel();
            else _launcher.Move(mouse,min,extent,Math.Max(4,em*.25f));
        }
        var pos=_launcher.Dragging?_launcher.Position:LauncherGesture.Restore(
            new(_configuration.LauncherX,_configuration.LauncherY),min,extent,em);
        ImGui.SetNextWindowPos(Vector2.Round(pos),ImGuiCond.Always);
        ImGui.SetNextWindowSize(size,ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding,Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize,0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize,Vector2.One);
        try
        {
            bool visible=ImGui.Begin("###DDHQuickLauncher",ImGuiWindowFlags.NoDecoration |
                ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoNav |
                ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoBackground |
                ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoScrollWithMouse);
            try
            {
                if(!visible) { _launcher.Cancel(); return false; }
                ImGui.InvisibleButton("##toggleDDH",size);
                bool hover=ImGui.IsItemHovered();
                var at=ImGui.GetItemRectMin();
                if(ImGui.IsItemActivated()) _launcher.Press(mouse,at);
                DrawLauncherImage(at,size,hover || _launcher.Dragging);
                if (hover && !_launcher.Pressed)
                    ImGui.SetTooltip(L10n.Text("深宫引路人 · 单击开关主面板，拖动移动图标。","DDH · Click to toggle the main panel. Drag to move."));
                if (_launcher.Pressed && ImGui.IsItemDeactivated())
                {
                    if (_launcher.Dragging)
                    {
                        var relative=LauncherGesture.Normalize(_launcher.Position,min,extent);
                        _configuration.LauncherX=relative.X;
                        _configuration.LauncherY=relative.Y;
                        _configuration.Save();
                    }
                    return _launcher.Release(hover && ImGui.IsMouseReleased(ImGuiMouseButton.Left));
                }
                if(_launcher.Pressed && !ImGui.IsItemActive())_launcher.Cancel();
                return false;
            }
            finally { ImGui.End(); }
        }
        finally { ImGui.PopStyleVar(3); }
    }

    private void DrawLauncherImage(Vector2 at,Vector2 size,bool hover)
    {
        var draw=ImGui.GetWindowDrawList();
        if (Environment.TickCount64>=_launcherRetry)
        {
            try
            {
                // The installer already provides images/icon.png. The texture
                // provider owns the shared reference and this frame's wrap.
                _launcherTexture ??= Service.TextureProvider.GetFromFile(Path.Combine(
                    Service.PluginInterface.AssemblyLocation.DirectoryName!,"images","icon.png"));
                if (_launcherTexture.TryGetWrap(out var texture,out var error) && texture!=null)
                {
                    var inset=hover ? Vector2.Zero : Vector2.One;
                    draw.AddImage(texture.Handle,at+inset,at+size-inset,Vector2.Zero,Vector2.One,
                        hover?0xffffffffu:0xeaffffffu);
                    return;
                }
                if(error!=null){ _launcherTexture=null;_launcherRetry=Environment.TickCount64+10000; }
            }
            catch { _launcherTexture=null;_launcherRetry=Environment.TickCount64+10000; }
        }
        var label=ImGui.CalcTextSize("DDH").X<=size.X-2 ? "DDH" : "D";
        draw.AddRectFilled(at,at+size,hover?0xffbd5523u:0xe8923212u,5);
        draw.AddText(Vector2.Round(at+(size-ImGui.CalcTextSize(label))*.5f),0xffffffffu,label);
    }
}