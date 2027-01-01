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
        PresetFeature.Timing => Rgb(Block?0x154f68:Wild?0xa6c8cc:0x86d6ef),
        PresetFeature.Rescue => Rgb(Block?0x154c26:Wild?0xb6cb9d:0x88dfad),
        PresetFeature.Burst => Rgb(Block?0x792920:Wild?0xe6a28b:0xffaa8f),
        PresetFeature.Loot => Rgb(Block?0x694000:Wild?0xe7cc85:0xffd473),
        _ => Rgb(Block?0x50376f:Wild?0xc6b3db:0xd1b4ff)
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
            ? L10n.Text("暂无简介，可在「编辑预设」中补充。","No description yet. Choose Edit details to add one.") : p.Description;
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
            dl.AddRectFilled(a,z,Tone(ink));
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
        LabelAt(center-ImGui.CalcTextSize(text)*.5f,text,Wild?Rgb(0x241d15):ink);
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
        if(book.Smart)return;
        book.DefaultPage();
        _pageIndex=Math.Clamp(_pageIndex,0,book.UserPages.Count-1);
        var page=book.UserPages[_pageIndex];
        float spacing=ImGui.GetStyle().ItemSpacing.X;
        float width=ImGui.GetContentRegionAvail().X;
        float addWidth=Em*6.7f;
        float builtWidth=Em*8.4f;
        if (Bevel("##presetBuiltin",L10n.Text("内置预设 5","Built-ins 5"),builtWidth,_builtins,true)) ChoosePage(book,-1);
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

        if (!_builtins) WrapColor(MutedText,L10n.Text("悬停名称查看简介，应用前请核对下面的设置。","Hover for details. Review the included settings before applying."));
        StrategyPreset? preset;
        if (_builtins) preset=PickBuiltin(book,page);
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
            if (!_builtins)
            {
                ShowPersonalInputs(preset);
                bool matches=book.MatchesCurrent(_configuration,preset);
                if (ReferenceEquals(_importedNotApplied,preset)) ImGui.TextWrapped(ImportedPresetReminder);
                else if (matches) WrapColor(SuccessText,L10n.Text("当前配置与所选预设一致。","Current settings match this preset."));
                else WrapColor(MutedText,L10n.Text("预览中。应用会替换规则、智能开关、两种药剂阈值和预设包含的选项。",
                    "Preview only. Apply replaces rules, smart mode, thresholds and included options."));
                PresetActions(preset,book,page,width,spacing,false);
            }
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
                FilterRules("##previewQuery",ref _filterPreview);
                var query=_filterPreview.Trim();
                bool visible=ImGui.BeginChild("##presetPreview",new Vector2(0,Em*13));
                try
                {
                    if (visible)
                    {
                        var areas=L10n.Labels(AreasZh,AreasEn);
                        var triggers=L10n.Labels(TriggersZh,TriggersEn);
                        bool shown=false;
                        foreach(var r in preset.Rules)
                            if (StrategyBook.Valid(r) && GuideRuleMatches(r,query,areas,triggers))
                            {
                                DrawRuleSummary(r,areas,triggers);
                                shown=true;
                            }
                        if(!shown)WrapColor(MutedText,L10n.Text("没有匹配规则。","No matching rules."));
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
    private void PresetActions(StrategyPreset preset,StrategyBook book,PresetPage page,float width,float spacing,bool live)
    {
            float third=_builtins ? (width-spacing)/2 : (width-2*spacing)/3;
            bool shortButtons=third<TextW(L10n.Text("复制到我的预设","Copy to share"))+Em;
            bool available=!TwTrace.Enabled || PilgrimsTraverseAvailability.CanApply(preset);
            if (!available) WrapColor(WarningText,PtUnavailable);
            else if (TwTrace.Enabled && !PilgrimsTraverseAvailability.IsAvailable && preset.Rules.Any(r=>r.Dungeon==4))
                WrapColor(MutedText,L10n.Text("朝圣交错路规则会保留，待该迷宫可用时生效。","Pilgrim’s Traverse rules are kept for when it becomes available."));
            ImGui.BeginDisabled(!available || live);
            try
            {
                if (Bevel("##usePreset",live ? L10n.Text("当前已生效","Active") : L10n.Text("应用预设","Apply"),_builtins?width:third,true))
                    ApplySelection(book,preset);
            }
            finally { ImGui.EndDisabled(); }
            if (!_builtins) ImGui.SameLine();
            if (Bevel("##copyPreset",_builtins ? (shortButtons?L10n.Text("保存副本","Copy"):L10n.Text("复制到我的预设","Save a copy")) :
                (shortButtons?L10n.Text("编辑","Edit"):L10n.Text("编辑预设","Edit preset")),third))
                EditPreset(_builtins ? PresetForm.Copy : PresetForm.Rename,preset,page);
            ImGui.SameLine();
            if (Bevel("##sharePreset",shortButtons?L10n.Text("复制分享","Share"):L10n.Text("复制分享","Copy to share"),third))
            {
                try
                {
                    ImGui.SetClipboardText(StrategyBook.Export(preset));
                    _strategyNotice=L10n.Text("已复制预设。分享内容包括该预设保存的规则及选填项目。","Preset copied, including its saved rules and optional fields.");
                }
                catch (Exception) { _strategyNotice=L10n.Text("复制失败，请检查剪贴板。","Clipboard unavailable."); }
            }
            if (ImGui.SmallButton(_previewRules ? L10n.Text("收起规则","Hide rules") : L10n.Text("查看详细规则","View rules")))
                _previewRules=!_previewRules;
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

    private void ApplySelection(StrategyBook book, StrategyPreset selected)
    {
        if (TwTrace.Enabled && !PilgrimsTraverseAvailability.CanApply(selected)) { _strategyNotice=PtUnavailable;return; }
        try
        {
            if(!StrategyBook.ApplyAndSave(_configuration,selected))
            {
                _strategyNotice=L10n.Text("预设格式无效，未切换。","Invalid preset. Settings unchanged.");
                return;
            }
        }
        catch (Exception)
        {
            _strategyNotice=L10n.Text("保存失败，已恢复原规则、药剂和名单。","Save failed. Rules, potions and enemy lists restored.");
            return;
        }
        _lastAppliedProfile=selected;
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
                _strategyNotice=L10n.Text("请复制完整的 V1–V9 预设代码，检查名称、评分、药剂、名单和规则。","Copy a complete V1–V9 preset. Check the name, ratings, potions, lists and rules.");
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
        StartProfileDraft(action,source);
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
                ImGui.TextWrapped(L10n.Text("使用当前生效的规则更新预设。请核对下方药剂、名单与评分后再保存。",
                    "Update from active rules. Review potions, lists and ratings before saving."));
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
                EditProfileFields();
                canSave &= _draftDungeonHp is >=1 and <=100 && _draftGeneralHp is >=1 and <=100;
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
        var model=form is PresetForm.New or PresetForm.Update
            ? StrategyBook.Capture(_configuration,_draftName,_draftIntro) : _sourcePreset;
        if (page==null || model==null) return;
        var draft=FinishProfileDraft(model);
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
