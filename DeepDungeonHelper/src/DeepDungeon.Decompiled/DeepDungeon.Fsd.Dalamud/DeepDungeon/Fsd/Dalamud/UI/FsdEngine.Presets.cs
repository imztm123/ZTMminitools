#nullable enable
using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Dalamud.GameState;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private int _situation;
    private static readonly string[] SituationZh = ["不限","时间富余 ≥ 15 分钟","时间富余 5 至不足 15 分钟","时间富余不足 5 分钟","预计时间不足","血量 ≤ 60%","血量 ≤ 40% 且无可用自动恢复药","传送点尚未开启"];
    private static readonly string[] SituationEn = ["Any","15+ min to spare","5 to <15 min to spare","0 to <5 min to spare","Behind schedule","HP ≤ 60%","HP ≤ 40% and no ready auto-potion","Passage still closed"];
    private static string[] SituationLabels => L10n.Labels(SituationZh,SituationEn);

    private enum PresetForm { None, New, Copy, Rename, Import, Page, RenamePage, DeletePage, Update }
    private PresetForm _presetForm;
    private PresetStyle[]? _styles;
    private UiLanguage _catalogLanguage;
    private int _styleIndex, _pageIndex;
    private bool _builtins = true, _previewRules;
    private string _draftName="", _draftIntro="";
    private StrategyPreset? _sourcePreset;
    private PresetPage? _editPage;

    private void ResetPresetForm()
    {
        _presetForm=PresetForm.None;
        _sourcePreset=null;
        _editPage=null;
        _deletePreset=false;
        _previewRules=false;
        _strategyNotice="";
    }

    private static string Scope(PresetStyle style,bool compact) => !compact || !L10n.English
        ? style.Scope : style.Loot ? "All · Loot / XP" : style.Area==2 ? "HoH · Climb" : "All · Climb";

    private static string Tag(PresetStyle style,bool compact) => !compact || !L10n.English ? style.Trait :
        style.Feature switch { PresetFeature.Timing=>"Timing", PresetFeature.Rescue=>"Rescue",
            PresetFeature.Burst=>"Burst", PresetFeature.Loot=>"Loot", _=>"Magicite" };

    // Fills are deliberately pale on the paper and stone themes.
    private static Vector4 TraitInk(PresetFeature feature) => feature switch
    {
        PresetFeature.Timing => Rgb(Block?0x154f68:Wild?0x20526a:0x86d6ef),
        PresetFeature.Rescue => Rgb(Block?0x154c26:Wild?0x265629:0x88dfad),
        PresetFeature.Burst => Rgb(Block?0x792920:Wild?0x892b14:0xffaa8f),
        PresetFeature.Loot => Rgb(Block?0x694000:Wild?0x75420b:0xffd473),
        _ => Rgb(Block?0x50376f:Wild?0x593466:0xd1b4ff)
    };

    private static uint Tone(Vector4 ink,float alpha=1) => ImGui.GetColorU32(ink with { W=alpha });
    private static float TextW(string label) => ImGui.CalcTextSize(label).X;
    private static void LabelAt(Vector2 p,string label,Vector4 color) =>
        ImGui.GetWindowDrawList().AddText(Vector2.Round(p),Tone(color),label);

    private static void PresetTip(StrategyPreset p,PresetStyle? style=null)
    {
        if (!ImGui.IsItemHovered()) return;
        var viewport=ImGui.GetMainViewport();
        float em=Em, pad=.85f*em;
        string body=string.IsNullOrWhiteSpace(p.Description)
            ? L10n.Text("暂无简介，可在「编辑名称与简介」中补充。","No description yet. Choose Edit details to add one.") : p.Description;
        float width=Math.Min(viewport.WorkSize.X-4*pad,em*(L10n.English?25:21));
        var accent=style==null ? Gold : TraitInk(style.Feature);
        var a=ImGui.GetItemRectMin();
        var z=ImGui.GetItemRectMax();
        var low=viewport.WorkPos+new Vector2(pad);
        var high=viewport.WorkPos+viewport.WorkSize-new Vector2(pad);
        float height=ImGui.CalcTextSize(body,false,width).Y+ImGui.CalcTextSize(p.Name,false,width).Y+4.5f*em;
        float total=width+pad*2;
        var pos=new Vector2(z.X+pad,a.Y-.4f*em);
        if(pos.X+total>high.X)
        {
            pos.X=a.X-total-pad;
            if(pos.X<low.X)
            {
                pos.X=ImGui.GetMousePos().X<(a.X+z.X)*.5f ? z.X-total : a.X;
                pos.Y=a.Y-height>low.Y ? a.Y-height : z.Y+pad;
            }
        }
        ImGui.SetNextWindowPos(Vector2.Clamp(pos,low,Vector2.Max(low,high-new Vector2(total,height))),ImGuiCond.Always);
        ImGui.PushStyleColor(ImGuiCol.PopupBg,LightPopupBackground);
        ImGui.PushStyleColor(ImGuiCol.Border,accent);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize,Block ? 2 : 1);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding,Light ? 0 : em*.28f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding,new Vector2(pad,em*.75f));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing,new Vector2(.45f,.42f)*em);
        try
        {
            ImGui.BeginTooltip();
            ImGui.PushTextWrapPos(pad+width);
            try
            {
                ImGui.PushStyleColor(ImGuiCol.Text,accent);
                try { ImGui.TextUnformatted(p.Name); }
                finally { ImGui.PopStyleColor(); }
                ImGui.Separator();
                ImGui.TextUnformatted(body);
            }
            finally { ImGui.PopTextWrapPos(); ImGui.EndTooltip(); }
        }
        finally { ImGui.PopStyleVar(4); ImGui.PopStyleColor(2); }
    }

    private static void Badge(Vector2 center,string text,Vector4 ink)
    {
        var dl=ImGui.GetWindowDrawList();
        Vector2 half=new(TextW(text)*.5f+.56f*Em,.68f*Em);
        var a=Vector2.Round(center-half);
        var z=Vector2.Round(center+half);
        var bg=Vector4.Lerp(LightPopupBackground,ink,Block?.10f:Wild?.08f:.13f);
        if (Wild)
        {
            // A folded paper tab with inset ink rules.
            dl.AddRectFilled(a,z,Tone(bg));
            dl.AddLine(a,new(z.X,a.Y),Tone(ink,.62f));
            dl.AddLine(new(a.X,z.Y),z,Tone(ink,.62f));
            dl.AddTriangleFilled(a,a+new Vector2(.34f*Em,0),a+new Vector2(0,.34f*Em),Tone(ink,.65f));
        }
        else if(Block)
        {
            dl.AddRectFilled(a,z,Tone(bg));
            dl.AddRect(a,z,Tone(ink,.8f));
            dl.AddLine(a+Vector2.One,new(z.X-1,a.Y+1),Tone(Vector4.One,.68f));
            dl.AddLine(new(a.X,z.Y-1),z-Vector2.One,Tone(ink,.55f));
        }
        else
        {
            dl.AddRectFilled(a,z,Tone(bg),Em*.18f);
            dl.AddRect(a,z,Tone(ink,.47f),Em*.18f);
            dl.AddRectFilled(new(a.X-1,center.Y-1),new(a.X+2,center.Y+2),Tone(ink));
            dl.AddRectFilled(new(z.X-2,center.Y-1),new(z.X+1,center.Y+2),Tone(ink));
        }
        LabelAt(center-ImGui.CalcTextSize(text)*.5f,text,ink);
    }

    private void Rating(string label,uint icon,int score,Vector4 ink,float width,string hint)
    {
        var dl=ImGui.GetWindowDrawList();
        var a=Vector2.Round(ImGui.GetCursorScreenPos());
        float e=Em;
        string value=score switch { 5=>"5/5",4=>"4/5",3=>"3/5",2=>"2/5",_=>"1/5" };
        float margin=e*.57f;
        bool showIcon=width>=TextW(label)+TextW(value)+e*3.05f;
        var z=a+new Vector2(width,e*3.04f);
        float r=Light?0:e*.24f;
        dl.AddRectFilled(a,z,Tone(Rgb(Block?0xb5bcaf:Wild?0xe4d4b1:0x191b32)),r);
        dl.AddRect(a,z,Tone(Block?Ivory:Gold,Block?.55f:.32f),r);
        if(Block) dl.AddLine(a+Vector2.One,new(z.X-1,a.Y+1),Tone(Vector4.One,.72f));
        if(Wild) dl.AddLine(a+new Vector2(2,2),new(a.X+2,z.Y-2),Tone(ink,.7f),2);
        if(showIcon) PaintIcon(icon,a+new Vector2(margin,.24f*e),1.23f*e);
        LabelAt(a+new Vector2(margin+(showIcon?1.58f*e:0),.34f*e),label,Ivory);
        LabelAt(new(z.X-margin-TextW(value),a.Y+.34f*e),value,ink);
        float step=(width-2*margin+.23f*e)/5;
        for (int i=0;i<5;i++)
        {
            bool on=i<score;
            var lo=Vector2.Round(a+new Vector2(margin+i*step,1.81f*e));
            var hi=Vector2.Round(new Vector2(lo.X+step-.23f*e,a.Y+2.51f*e));
            if (Block)
            {
                dl.AddRectFilled(lo,hi,Tone(Rgb(0x353d33)));
                dl.AddRectFilled(lo+Vector2.One,hi-Vector2.One,Tone(on?ink:Rgb(0xccd0c7)));
                if(on) dl.AddRectFilled(lo+Vector2.One,new(hi.X-1,lo.Y+3),Tone(Vector4.One,.44f));
            }
            else if (Wild)
            {
                float cut=Math.Min(e*.18f,(hi.X-lo.X)*.17f);
                dl.AddQuadFilled(new(lo.X+cut,lo.Y),new(hi.X,lo.Y),new(hi.X-cut,hi.Y),new(lo.X,hi.Y),Tone(on?ink:Rgb(0xf5e9cb)));
                dl.AddQuad(new(lo.X+cut,lo.Y),new(hi.X,lo.Y),new(hi.X-cut,hi.Y),new(lo.X,hi.Y),Tone(Rgb(0x674622),.78f));
            }
            else
            {
                float y=(lo.Y+hi.Y)*.5f, cut=(hi.Y-lo.Y)*.31f;
                var light=on ? Vector4.Lerp(ink,Vector4.One,.34f) : Rgb(0x555a76);
                var dark=on ? Vector4.Lerp(ink,Rgb(0x16182f),.32f) : Rgb(0x313650);
                dl.AddQuadFilled(new(lo.X+cut,lo.Y),new(hi.X-cut,lo.Y),new(hi.X,y),new(lo.X,y),Tone(light));
                dl.AddQuadFilled(new(lo.X,y),new(hi.X,y),new(hi.X-cut,hi.Y),new(lo.X+cut,hi.Y),Tone(dark));
                if (on) dl.AddQuadFilled(new(lo.X+cut*2,lo.Y+1),new(hi.X-cut*2,lo.Y+1),
                    new(hi.X-cut,hi.Y-2),new(lo.X+cut,hi.Y-2),Tone(ink));
            }
        }
        ImGui.Dummy(new Vector2(width,z.Y-a.Y));
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(hint);
    }

    private void DrawRatings(PresetStyle selected)
    {
        float width=ImGui.GetContentRegionAvail().X, gap=Em*.48f;
        float title=TextW(L10n.Text("生存","Survival"));
        bool wide=width>=3*(title+TextW("5/5")+Em*3.15f)+gap*2;
        float col=wide ? MathF.Floor((width-2*gap)/3) : width;
        Rating(L10n.Text("生存","Survival"),GuideIcons.Shield,selected.Survival,TraitInk(PresetFeature.Rescue),col,
            L10n.Text("遇到危险时保命、降低翻车风险的能力。","How well the strategy protects you in danger."));
        if (wide) ImGui.SameLine(0,gap);
        Rating(L10n.Text("速度","Speed"),GuideIcons.Boots,selected.Speed,TraitInk(PresetFeature.Timing),col,
            L10n.Text("主动消耗资源，加快探索的倾向。","How readily the strategy spends resources to speed up a run."));
        if (wide) ImGui.SameLine(0,gap);
        Rating(L10n.Text("储备","Reserve"),GuideIcons.Pack,selected.Savings,TraitInk(PresetFeature.Loot),wide?width-2*col-2*gap:width,
            L10n.Text("为高层和首领保留关键资源的倾向。","How much the strategy saves for later floors and bosses."));
        WrapColor(MutedText,L10n.Text("默认已开启自动偏移和灵活动态偏移。评分仅表示策略倾向，不代表通关率。",
            "Ratings assume Auto Offset and Dynamic Offset are on. They describe playstyle, not clear rates."));
    }

    private StrategyPreset PickBuiltin()
    {
        if (_styles==null || _catalogLanguage!=DdhLanguage.Current)
        {
            _styles=PresetCatalog.Create();
            _catalogLanguage=DdhLanguage.Current;
        }
        var book=_configuration.Strategies;
        float w=ImGui.GetContentRegionAvail().X, e=Em;
        float maxName=0, tagW=0, scopeW=0;
        bool compact=false;
        for(int pass=0;pass<2;pass++)
        {
            tagW=scopeW=0;
            foreach(var entry in _styles)
            {
                maxName=Math.Max(maxName,TextW(entry.Template.Name));
                tagW=Math.Max(tagW,TextW(Tag(entry,compact))+1.7f*e);
                scopeW=Math.Max(scopeW,TextW(Scope(entry,compact)));
            }
            if (pass==1 || !L10n.English || maxName+tagW+scopeW+9*e<=w) break;
            compact=true;
        }
        float need=maxName+tagW+scopeW;
        bool narrow=w<need+5.4f*e;
        bool activeText=w>=need+9.2f*e;
        float stateWidth=(activeText?5.4f:1.8f)*e;
        float nameX=2.6f*e;
        float scopeX=Math.Max(w-stateWidth-Math.Max(scopeW,w*.255f),nameX+maxName+tagW+e);
        float tagX=Math.Clamp(.457f*w,nameX+maxName+tagW*.5f+.3f*e,Math.Max(nameX+maxName+tagW*.5f+.3f*e,scopeX-.5f*tagW-.3f*e));
        var dl=ImGui.GetWindowDrawList();
        if (!narrow)
        {
            var h=ImGui.GetCursorScreenPos();
            string intro=L10n.Text("玩法特色","Playstyle");
            LabelAt(h+new Vector2(nameX,0),L10n.Text("预设名称","Preset"),MutedText);
            LabelAt(h+new Vector2(tagX-TextW(intro)/2,0),intro,MutedText);
            LabelAt(h+new Vector2(scopeX,0),L10n.Text("适用范围","Scope"),MutedText);
            ImGui.Dummy(new(w,e*1.08f));
        }
        float height=e*(narrow?3.55f:2.03f);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing,new Vector2(0,0));
        try
        {
            for(int i=0;i<_styles.Length;i++)
            {
                var entry=_styles[i];
                bool live=book.MatchesCurrent(_configuration,entry.Template);
                Vector2 p=ImGui.GetCursorScreenPos(), end=p+new Vector2(w,height);
                ImGui.PushID(i);
                bool click=ImGui.Selectable("##ddhStyle",false,ImGuiSelectableFlags.None,new Vector2(w,height));
                ImGui.PopID();
                if(click) { _styleIndex=i; ResetPresetForm(); }
                bool selected=_styleIndex==i, hover=ImGui.IsItemHovered() || ImGui.IsItemFocused();
                Vector4 fill=selected ? Rgb(Block?0xaac599:Wild?0xe6ca8c:0x3a3c61)
                    : hover ? Rgb(Block?0xb4c6ab:Wild?0xead7ad:0x303454)
                    : i%2==0 ? Rgb(Block?0xbec3b8:Wild?0xe6dbbf:0x252843) : LightPopupBackground;
                if (selected && hover) fill=Vector4.Lerp(fill,Gold,.08f);
                dl.AddRectFilled(p,end, Tone(fill),Light?0:2);
                dl.AddLine(new(p.X,end.Y-1),end-Vector2.One,Tone(MutedText,.15f));
                if (selected)
                {
                    dl.AddRect(p,end, Tone(Gold,.64f),Light?0:2);
                    dl.AddRectFilled(p,new(p.X+.24f*e,end.Y),Tone(Gold));
                    if (Block) dl.AddLine(p+Vector2.One,new(end.X-2,p.Y+1),Tone(Vector4.One,.65f));
                }
                float mid=narrow?.99f*e:height/2;
                PaintIcon(GuideIcons.Preset(entry.Feature),p+new Vector2(.6f*e,mid-.76f*e),1.52f*e);
                LabelAt(p+new Vector2(nameX,mid-e*.5f),entry.Template.Name,selected?Gold:Ivory);
                float tagY=narrow?2.63f*e:mid;
                Badge(p+new Vector2(narrow?nameX+.5f*tagW:tagX,tagY),Tag(entry,compact),TraitInk(entry.Feature));
                LabelAt(p+new Vector2(narrow?w-scopeW-.4f*e:scopeX,tagY-e*.5f),Scope(entry,compact),MutedText);
                if (live)
                {
                    float x=end.X-stateWidth+e*.36f, y=p.Y+mid;
                    uint color=Tone(SuccessText);
                    dl.AddLine(new(x,y),new(x+.26f*e,y+.25f*e),color,2);
                    dl.AddLine(new(x+.26f*e,y+.25f*e),new(x+.72f*e,y-.33f*e),color,2);
                    if(activeText) LabelAt(new(x+e,y-.5f*e),L10n.Text("生效中","Active"),SuccessText);
                }
                PresetTip(entry.Template,entry);
            }
        }
        finally { ImGui.PopStyleVar(); }
        ImGui.Spacing();
        var selectedStyle=_styles[_styleIndex];
        DrawRatings(selectedStyle);
        ImGui.TextWrapped(selectedStyle.Loot ?
            L10n.Text("适用单人及组队挖宝、练级。开箱种类在「寻宝」页设置。","Solo and party hoard runs or leveling. Select coffer types under Loot.") :
            L10n.Text("适用死灵术士、登顶速刷、组队登顶和组队快速登顶。固定队由队长使用共享道具。","Necromancer, Summit Rush, Party Climb and Party Summit Rush. The leader manages shared items."));
        return selectedStyle.Template;
    }

    private void ChoosePage(StrategyBook book,int index)
    {
        ResetPresetForm();
        _builtins=index<0;
        if (_builtins) return;
        _pageIndex=index;
        _presetIndex=book.Saved.FindIndex(p=>book.PageOf(p)==book.UserPages[index]);
    }

    private void DrawPresets(StrategyBook book)
    {
        book.DefaultPage();
        _pageIndex=Math.Clamp(_pageIndex,0,book.UserPages.Count-1);
        var page=book.UserPages[_pageIndex];
        float spacing=ImGui.GetStyle().ItemSpacing.X;
        float width=ImGui.GetContentRegionAvail().X;
        float addWidth=Em*6.7f;
        float builtWidth=Em*8.4f;
        if (Bevel("##presetBuiltin",L10n.Text("内置预设","Built-ins"),builtWidth,_builtins,true)) ChoosePage(book,-1);
        ImGui.SameLine();
        float pageWidth=Math.Max(Em*4,width-addWidth-builtWidth-spacing*2);
        if (book.UserPages.Count==1 && ImGui.CalcTextSize(page.Caption()).X<pageWidth-Em)
        {
            if (Bevel("##singlePage",page.Caption(),pageWidth,!_builtins,true)) ChoosePage(book,0);
        }
        else DrawPagePicker(book,ref page,pageWidth);
        ImGui.SameLine();
        if (Bevel("##newPage",L10n.Text("+ 新分类","+ Page"),addWidth,false,true))
            EditPage(PresetForm.Page,null);
        DrawPresetPage(book,page,width,spacing);
    }

    private void DrawPagePicker(StrategyBook book,ref PresetPage page,float width)
    {
        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo("##myPages",page.Caption()))
        {
            try
            {
                for (int i=0;i<book.UserPages.Count;i++)
                {
                    var pick=book.UserPages[i];
                    if (ImGui.Selectable(pick.Caption()+"###category"+i,!_builtins && i==_pageIndex))
                    {
                        ChoosePage(book,i);
                        page=pick;
                    }
                }
            }
            finally { ImGui.EndCombo(); }
        }
    }

    private void DrawPresetPage(StrategyBook book,PresetPage page,float width,float spacing)
    {
        if (!_builtins)
        {
            ImGui.TextColored(Gold,L10n.Text("个人分类","Personal page"));
            InlineIfFits(Em*8);
            if (ImGui.SmallButton(L10n.Text("修改页名","Rename page"))) EditPage(PresetForm.RenamePage,page);
            InlineIfFits(7*Em);
            if (Danger(L10n.Text("删除分类","Delete page"))) EditPage(PresetForm.DeletePage,page);
        }
        if (_presetForm!=PresetForm.None)
        {
            DrawPresetForm(book);
            return;
        }

        WrapColor(MutedText,_builtins
            ? L10n.Text("悬停查看简介，点击只预览。勾选标记表示与当前配置一致。","Hover for details. Click to preview. A check marks the active configuration.")
            : L10n.Text("悬停名称查看简介。应用后会替换当前规则、智能开关和两种药剂阈值。","Hover for details. Apply replaces rules, smart mode and both potion thresholds."));
        StrategyPreset? preset;
        if (_builtins) preset=PickBuiltin();
        else
        {
            StrategyPreset? first=null;
            foreach(var candidate in book.Saved)
                if (book.PageOf(candidate)==page) { first=candidate; break; }
            preset=_presetIndex>=0 && _presetIndex<book.Saved.Count && book.PageOf(book.Saved[_presetIndex])==page ?
                book.Saved[_presetIndex] : first;
            if (preset==null) ImGui.TextWrapped(L10n.Text("本页暂无预设，可导入、另存或从内置预设复制。","Empty page. Import, save or copy a built-in preset."));
            else
            {
                _presetIndex=book.Saved.IndexOf(preset);
                ImGui.SetNextItemWidth(-1);
                if (ImGui.BeginCombo("##presets",preset.Name,ImGuiComboFlags.HeightLarge))
                {
                    try
                    {
                        for (int index=0;index<book.Saved.Count;index++)
                        {
                            var choice=book.Saved[index];
                            if (book.PageOf(choice)!=page) continue;
                            if (ImGui.Selectable(choice.Name+"###choice"+index,ReferenceEquals(choice,preset)))
                            {
                                _presetIndex=index;
                                preset=choice;
                                ResetPresetForm();
                            }
                            PresetTip(choice);
                        }
                    }
                    finally { ImGui.EndCombo(); }
                }
                else PresetTip(preset);
            }
        }

        if (preset!=null)
        {
            string mode = preset.Smart ? L10n.Text("智能","Smart") : L10n.Text("自定义","Custom");
            WrapColor(Gold,L10n.Text($"{mode}  ·  迷宫药 {preset.DungeonHp}%  ·  通用药 {preset.GeneralHp}%  ·  {preset.Rules.Length} 条规则",
                $"{mode}  ·  Dungeon {preset.DungeonHp}%  ·  General {preset.GeneralHp}%  ·  {preset.Rules.Length} rules"));
            if (ReferenceEquals(_importedNotApplied,preset)) ImGui.TextWrapped(ImportedPresetReminder);
            else if (book.MatchesCurrent(_configuration,preset)) ImGui.TextColored(SuccessText,L10n.Text("当前配置与所选预设一致。","Current settings match this preset."));
            else WrapColor(MutedText,L10n.Text("预览中。应用会替换当前规则、智能开关及两种恢复药阈值。","Preview only. Apply replaces rules, smart mode and both potion thresholds."));

            float third=(width-2*spacing)/3;
            bool shortButtons=third<TextW(L10n.Text("复制到我的预设","Copy to share"))+Em;
            bool available=!TwTrace.Enabled || PilgrimsTraverseAvailability.CanApply(preset);
            if (!available) WrapColor(WarningText,PtUnavailable);
            else if (TwTrace.Enabled && !PilgrimsTraverseAvailability.IsAvailable && preset.Rules.Any(r=>r.Dungeon==4))
                WrapColor(MutedText,L10n.Text("朝圣交错路规则会保留，待该迷宫可用时生效。","Pilgrim’s Traverse rules are kept for when it becomes available."));
            ImGui.BeginDisabled(!available);
            try
            {
                if (Bevel("##usePreset",L10n.Text("应用预设","Apply"),third,true))
                    ApplySelection(book,preset);
            }
            finally { ImGui.EndDisabled(); }
            ImGui.SameLine();
            if (Bevel("##copyPreset",_builtins ? (shortButtons?L10n.Text("保存副本","Copy"):L10n.Text("复制到我的预设","Save a copy")) :
                (shortButtons?L10n.Text("编辑","Edit"):L10n.Text("编辑名称与简介","Edit details")),third))
                EditPreset(_builtins ? PresetForm.Copy : PresetForm.Rename,preset,page);
            ImGui.SameLine();
            if (Bevel("##sharePreset",shortButtons?L10n.Text("复制分享","Share"):L10n.Text("复制分享","Copy to share"),third))
            {
                try
                {
                    ImGui.SetClipboardText(StrategyBook.Export(preset));
                    _strategyNotice=L10n.Text("已复制所选预设，分享内容包含名称和已填写的简介。","Copied the selected preset including its name and description.");
                }
                catch (Exception) { _strategyNotice=L10n.Text("复制失败，请检查剪贴板。","Clipboard unavailable."); }
            }
            if (ImGui.SmallButton(_previewRules ? L10n.Text("收起规则","Hide rules") : L10n.Text("查看详细规则","View rules")))
                _previewRules=!_previewRules;
            if (!_builtins)
            {
                InlineIfFits(11*Em);
                if (ImGui.SmallButton(L10n.Text("用当前配置更新","Update from current"))) EditPreset(PresetForm.Update,preset,page);
                if (book.UserPages.Count>1)
                {
                    InlineIfFits(8*Em);
                    ImGui.SetNextItemWidth(Em*8);
                    if (ImGui.BeginCombo("##movePreset",L10n.Text("移动到","Move to")))
                    {
                        try
                        {
                            for(int i=0;i<book.UserPages.Count;i++)
                            {
                                int destination=i;
                                var next=book.UserPages[i];
                                if (next!=page && ImGui.Selectable(next.Caption()+"###move"+i))
                                {
                                    if (ChangeLibrary(book,()=>book.Move(preset,next)))
                                    {
                                        ChoosePage(book,destination);
                                        _presetIndex=book.Saved.IndexOf(preset);
                                    }
                                    break;
                                }
                            }
                        }
                        finally { ImGui.EndCombo(); }
                    }
                }
                InlineIfFits(9*Em);
                if (Danger(_deletePreset ? L10n.Text("确认删除","Confirm delete") : L10n.Text("删除预设","Delete preset")))
                {
                    if (_deletePreset)
                    {
                        if (ChangeLibrary(book,()=>book.Remove(preset)))
                        {
                            ChoosePage(book,_pageIndex);
                            if (_importedNotApplied==preset) _importedNotApplied=null;
                        }
                        return;
                    }
                    _deletePreset=true;
                }
            }
            if (_previewRules)
            {
                bool visible=ImGui.BeginChild("##presetPreview",new Vector2(0,Em*13));
                try
                {
                    if (visible)
                    {
                        var areas=L10n.Labels(AreasZh,AreasEn);
                        var triggers=L10n.Labels(TriggersZh,TriggersEn);
                        foreach(var r in preset.Rules)
                            if (StrategyBook.Valid(r)) DrawRuleSummary(r,areas,triggers);
                    }
                }
                finally { ImGui.EndChild(); }
            }
        }
        ImGui.Separator();
        if (ImGui.Button(L10n.Text("从剪贴板导入","Import clipboard"))) ImportSelection(book,page);
        InlineIfFits(Em*10);
        if (ImGui.Button(L10n.Text("另存为新预设","Save current as new"))) EditPreset(PresetForm.New,null,page);
        InlineIfFits(Em*9);
        ImGui.TextDisabled(L10n.Text($"个人预设 {book.Saved.Count}/40",$"Personal {book.Saved.Count}/40"));
    }
    private bool ChangeLibrary(StrategyBook book,Func<bool> change)
    {
        var saved=book.Saved.ToList();
        var pages=book.UserPages.Select(p=>p.Clone()).ToList();
        try
        {
            if (!change()) return false;
            _configuration.Save();
            _strategyNotice="";
            return true;
        }
        catch (Exception)
        {
            int index=_editPage==null ? -1 : book.UserPages.IndexOf(_editPage);
            book.Saved=saved;
            book.UserPages=pages;
            _editPage=index>=0 && index<pages.Count ? pages[index] : book.DefaultPage();
            _strategyNotice=L10n.Text("保存失败，已保留原配置。请检查文件权限与磁盘空间。","Save failed. Original settings kept. Check storage and permissions.");
            return false;
        }
    }

    private StrategyPreset CurrentPreset(StrategyBook book)
    {
        var rules=book.Rules.ToArray();
        return new StrategyPreset(StrategyBook.ShareVersion(rules),"",_configuration.RecoveryPotionHpThresholdPercent,
            _configuration.GenericRecoveryPotionHpThresholdPercent,book.Smart,rules);
    }

    private void ApplySelection(StrategyBook book, StrategyPreset selected)
    {
        if (TwTrace.Enabled && !PilgrimsTraverseAvailability.CanApply(selected)) { _strategyNotice=PtUnavailable;return; }
        var previous=CurrentPreset(book);
        if (!StrategyBook.Apply(_configuration,selected))
        {
            _strategyNotice=L10n.Text("预设格式无效，未切换。","Invalid preset. Settings unchanged.");
            return;
        }
        try { _configuration.Save(); }
        catch (Exception)
        {
            book.Rules=previous.Rules.ToList();
            book.Smart=previous.Smart;
            _configuration.RecoveryPotionHpThresholdPercent=previous.DungeonHp;
            _configuration.GenericRecoveryPotionHpThresholdPercent=previous.GeneralHp;
            _strategyNotice=L10n.Text("应用失败，已恢复原规则。","Could not apply. Restored previous settings.");
            return;
        }
        _editingRule=null;
        _ruleNotice="";
        _importedNotApplied=null;
        _strategyNotice=L10n.Text("已应用 ","Applied ")+selected.Name;
    }

    private void ImportSelection(StrategyBook book,PresetPage page)
    {
        ResetPresetForm();
        StrategyPreset? value;
        try
        {
            if (!StrategyBook.TryReadPreset(ImGui.GetClipboardText(),out value) || value==null)
            {
                _strategyNotice=L10n.Text("请复制完整的 V1–V7 预设代码，检查名称、简介和规则。","Copy a complete V1–V7 preset. Check the name, description and rules.");
                return;
            }
        }
        catch (Exception) { _strategyNotice=L10n.Text("无法读取剪贴板。","Could not read the clipboard."); return; }
        if (book.Saved.Count>=StrategyBook.MaxSaved)
        {
            _strategyNotice=L10n.Text("个人预设已达到 40 套上限。","40 personal presets saved. Library full.");
            return;
        }
        if (book.Saved.Any(p=>string.Equals(p.Name,value.Name,StringComparison.OrdinalIgnoreCase)))
        {
            EditPreset(PresetForm.Import,value,page);
            _strategyNotice=L10n.Text("已有同名预设，请改名后保存。原预设不会被覆盖。","Name in use. Rename the incoming preset to save a separate copy.");
            return;
        }
        if (ChangeLibrary(book,()=>book.Store(value,page:page)))
        {
            ChoosePage(book,book.UserPages.IndexOf(page));
            _presetIndex=book.Saved.Count-1;
            _importedNotApplied=book.Saved[_presetIndex];
        }
    }

    private void EditPage(PresetForm action,PresetPage? page)
    {
        ResetPresetForm();
        _presetForm=action;
        _editPage=page;
        _draftName=page?.Caption() ?? "";
    }

    private void EditPreset(PresetForm action, StrategyPreset? source,PresetPage page)
    {
        ResetPresetForm();
        _presetForm=action;
        _editPage=page;
        _sourcePreset=source;
        _draftName=source?.Name ?? "";
        _draftIntro=source?.Description ?? "";
    }

    private void DrawPresetForm(StrategyBook book)
    {
        var form=_presetForm;
        bool pageForm=form is PresetForm.Page or PresetForm.RenamePage or PresetForm.DeletePage;
        bool replace=form is PresetForm.Rename or PresetForm.Update;
        bool canSave=true;
        var page=_editPage;
        if (form == PresetForm.DeletePage)
        {
            var dest=book.UserPages.FirstOrDefault(x=>x!=page)?.Caption() ?? L10n.Text("我的预设","My presets");
            ImGui.TextColored(WarningText,L10n.Text("确认删除这个分类？","Delete this page?"));
            ImGui.PushTextWrapPos(0);
            try { ImGui.TextUnformatted(L10n.Text("其中的预设将移到「","Presets will be moved to “")+dest+
                L10n.Text("」，不会删除预设。","”. All presets will be kept.")); }
            finally { ImGui.PopTextWrapPos(); }
        }
        else
        {
            if (form == PresetForm.Update)
                ImGui.TextWrapped(L10n.Text("确认将当前生效的规则、智能开关和药剂阈值写入此预设？","Replace the saved rules, smart mode and potion thresholds with the active settings?"));
            if (form == PresetForm.New)
                ImGui.TextWrapped(L10n.Text("保存当前生效的配置。要复制内置方案，请选「复制到我的预设」。","Save the active settings. To duplicate a built-in, choose Save a copy."));
            ImGui.TextUnformatted(pageForm ? L10n.Text("分类名称","Page name") : L10n.Text("预设名称","Preset name"));
            ImGui.SameLine();
            ImGui.TextDisabled($"{_draftName.Length}/32");
            ImGui.SetNextItemWidth(-1);
            ImGui.InputText("##presetName",ref _draftName,160);
            canSave=_draftName.Trim().Length is >0 and <=StrategyBook.MaxName && !_draftName.Contains("##");
            if (!pageForm)
            {
                ImGui.TextWrapped(L10n.Text("简介（选填，仅悬停名称时显示）","Description (optional, shown on hover)"));
            InlineIfFits(5*Em);
            ImGui.TextDisabled($"{_draftIntro.Length}/{StrategyBook.MaxDescription}");
                ImGui.InputTextMultiline("##presetIntro",ref _draftIntro,1024,new Vector2(-1,Em*4.5f));
                canSave &= _draftIntro.Length<=StrategyBook.MaxDescription;
                if (!replace && book.Saved.Count>=StrategyBook.MaxSaved)
                {
                    ImGui.TextWrapped(L10n.Text("个人预设已达 40 套上限。","40 personal presets saved. Library full."));
                    canSave=false;
                }
                if (!replace && page!=null)
                {
                    ImGui.SetNextItemWidth(-Em*7);
                    if (ImGui.BeginCombo(L10n.Text("保存到##targetPage","Save to##targetPage"),page.Caption()))
                    {
                        try
                        {
                            for (int i=0;i<book.UserPages.Count;i++)
                            {
                                var dest=book.UserPages[i];
                                if (ImGui.Selectable(dest.Caption()+"###target"+i,page==dest)) page=_editPage=dest;
                            }
                        }
                        finally { ImGui.EndCombo(); }
                    }
                }
            }
        }
        ImGui.BeginDisabled(!canSave);
        bool submit=ImGui.Button(form==PresetForm.DeletePage ? L10n.Text("确认删除","Confirm delete") :
            form==PresetForm.Update ? L10n.Text("确认更新","Confirm update") : L10n.Text("保存","Save"));
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button(L10n.Text("取消##presetEdit","Cancel##presetEdit"))) { ResetPresetForm(); return; }
        if (!submit) return;
        _strategyNotice="";
        if (pageForm)
        {
            if (ChangeLibrary(book,()=>form==PresetForm.DeletePage ? page!=null && book.DeletePage(page) : book.NamePage(page,_draftName)))
                ChoosePage(book,form==PresetForm.DeletePage ? 0 : page==null ? book.UserPages.Count-1 : book.UserPages.IndexOf(page));
            else if (_strategyNotice=="") _strategyNotice=L10n.Text("名称重复或不可用，请换个名称。","That page name is reserved or in use.");
            return;
        }
        var model=form is PresetForm.New or PresetForm.Update ? CurrentPreset(book) : _sourcePreset;
        if (page==null || model==null) return;
        var draft=model.WithDetails(_draftName,_draftIntro);
        int previous=replace ? book.Saved.FindIndex(x=>ReferenceEquals(x,_sourcePreset)) : -1;
        bool remind=form is PresetForm.Import or PresetForm.Copy ||
            form==PresetForm.Rename && ReferenceEquals(_sourcePreset,_importedNotApplied);
        if (ChangeLibrary(book,()=>book.Store(draft,replace ? _sourcePreset : null,page)))
        {
            ChoosePage(book,book.UserPages.IndexOf(page));
            _presetIndex=replace ? previous : book.Saved.Count-1;
            _importedNotApplied=remind ? book.Saved[_presetIndex] : null;
            _strategyNotice=remind ? "" : L10n.Text("预设已保存。","Preset saved.");
        }
        else if (_strategyNotice=="") _strategyNotice=L10n.Text("请检查名称是否重复、简介长度和规则格式。","Check for duplicate names, a long description or invalid rules.");
    }
}
