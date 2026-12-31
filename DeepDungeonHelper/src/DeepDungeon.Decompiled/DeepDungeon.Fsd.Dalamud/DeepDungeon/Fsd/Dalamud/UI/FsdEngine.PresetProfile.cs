#nullable enable
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Runtime;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    // A draft never aliases live lists, the saved preset or the rule editor.
    private bool _saveEnemies, _saveRecovery, _rateProfile;
    private int _draftSurvival, _draftSpeed, _draftSavings, _draftDungeonHp, _draftGeneralHp;
    private string _draftAllow="", _draftAvoid="";
    private bool _draftUseDungeon, _draftUseGeneric;
    private uint _draftPotionId;
    private StrategyPreset? _lastAppliedProfile;

    private void StartProfileDraft(PresetForm form,StrategyPreset? saved)
    {
        var s=_configuration;
        bool snapshot=form is PresetForm.New or PresetForm.Update;
        _saveEnemies=snapshot || saved?.Enemies!=null;
        _saveRecovery=snapshot || saved?.Recovery!=null;
        var lists=snapshot?null:saved?.Enemies;
        var meds=snapshot?null:saved?.Recovery;
        _draftAllow=lists?.Allow ?? s.Strategies.Allow;
        _draftAvoid=lists?.Avoid ?? s.Strategies.Avoid;
        _draftUseDungeon=meds?.UseDungeon ?? s.AutoUseRecoveryPotion;
        _draftUseGeneric=meds?.UseGeneric ?? s.AutoUseGenericRecoveryPotion;
        _draftPotionId=meds?.GenericItemId ?? s.GenericRecoveryPotionItemId;
        _draftDungeonHp=snapshot?s.RecoveryPotionHpThresholdPercent:saved!.DungeonHp;
        _draftGeneralHp=snapshot?s.GenericRecoveryPotionHpThresholdPercent:saved!.GeneralHp;
        var rating=saved?.Ratings;
        if(form==PresetForm.Copy && saved!=null)
        {
            foreach(var built in BuiltinStyles())
                if(ReferenceEquals(saved,built.Template))
                    rating=new(built.Survival,built.Speed,built.Savings);
        }
        _rateProfile=rating!=null || form==PresetForm.New;
        _draftSurvival=rating?.Survival ?? 3;
        _draftSpeed=rating?.Speed ?? 3;
        _draftSavings=rating?.Savings ?? 3;
    }

    private StrategyPreset FinishProfileDraft(StrategyPreset model) =>
        (model with {
            DungeonHp=_draftDungeonHp,GeneralHp=_draftGeneralHp,
            Enemies=_saveEnemies ? new(_draftAllow,_draftAvoid) : null,
            Recovery=_saveRecovery ? new(_draftUseDungeon,_draftUseGeneric,_draftPotionId) : null,
            Ratings=_rateProfile ? new(_draftSurvival,_draftSpeed,_draftSavings) : null
        }).WithDetails(_draftName,_draftIntro);

    private void EditProfileFields()
    {
        Section(L10n.Text("玩法评分","Playstyle ratings"));
        ImGui.Checkbox(L10n.Text("自定义三维评分##userRating","Show my ratings##userRating"),ref _rateProfile);
        if (_rateProfile)
        {
            Radar(new(_draftSurvival,_draftSpeed,_draftSavings),true);
            WrapColor(MutedText,L10n.Text("作者评分仅用作展示，调整分数不会改变道具使用逻辑。",
                "Author ratings are for display only and never change item use."));
        }
        Section(L10n.Text("恢复药与血量阈值","Potions and HP thresholds"));
        ImGui.Checkbox(L10n.Text("包含药品种类与自动使用开关##meds","Include potion type and auto-use settings##meds"),ref _saveRecovery);
        if(_saveRecovery)
        {
            ImGui.Checkbox(L10n.Text("自动使用迷宫恢复药##draftDuty","Auto dungeon potion##draftDuty"),ref _draftUseDungeon);
            InlineIfFits(13*Em);
            ImGui.Checkbox(L10n.Text("自动使用通用恢复药##draftGeneric","Auto general potion##draftGeneric"),ref _draftUseGeneric);
            ImGui.TextWrapped(L10n.Text("专用药跟随地宫。下方选择通用恢复药。","Dedicated potions follow the dungeon. Choose a general potion below."));
            var labels=GenericRecoveryPotionLabels;
            int index=GenericRecoveryPotionCatalog.IndexOf(_draftPotionId);
            ImGui.SetNextItemWidth(-1);
            if(ImGui.Combo("##profilePotion",ref index,labels,labels.Length))
                _draftPotionId=GenericRecoveryPotionCatalog.Options[index].ItemId;
        }
        else WrapColor(MutedText,L10n.Text("应用时保留本地药品和开关。两种阈值仍会应用。","Keep local potion options. Both HP thresholds still apply."));
        ImGui.SetNextItemWidth(-Em*8);
        ImGui.SliderInt(L10n.Text("迷宫药##draftDhp","Dungeon HP##draftDhp"),ref _draftDungeonHp,1,100,"%d%%");
        ImGui.SetNextItemWidth(-Em*8);
        ImGui.SliderInt(L10n.Text("通用药##draftGhp","General HP##draftGhp"),ref _draftGeneralHp,1,100,"%d%%");
        Section(L10n.Text("怪物名单","Enemy lists"));
        ImGui.Checkbox(L10n.Text("包含黑白名单##profileEnemies","Include enemy lists##profileEnemies"),ref _saveEnemies);
        if(_saveEnemies)
        {
            WrapColor(WarningText,L10n.Text("应用时将替换两份名单，留空会清空对应名单。填写完整怪名或名称 ID，以逗号分隔。",
                "Apply replaces both lists. An empty list clears it. Enter exact names or name IDs, separated by commas."));
            ImGui.SetNextItemWidth(-Em*6);
            ImGui.InputText(L10n.Text("黑名单##draftAvoid","Avoid##draftAvoid"),ref _draftAvoid,StrategyBook.MaxEnemyText);
            ImGui.SetNextItemWidth(-Em*6);
            ImGui.InputText(L10n.Text("白名单##draftAllow","Allow##draftAllow"),ref _draftAllow,StrategyBook.MaxEnemyText);
        }
        else WrapColor(MutedText,L10n.Text("不分享名单，应用时保留本地名单。","Omit both lists. Keep local lists on apply."));
        ImGui.Separator();
    }

    private void Radar(PresetRatings p,bool editing,bool chartOnly=false)
    {
        float e=Em, width=ImGui.GetContentRegionAvail().X;
        bool side=width>=e*23;
        float r=MathF.Min(width*.34f,e*2.75f);
        var origin=ImGui.GetCursorScreenPos();
        var center=origin+new Vector2(side?4.2f*e:width*.5f,3.85f*e);
        var dl=ImGui.GetWindowDrawList();
        Vector2 axis(int i)=>i==0?new(0,-1):new(i==1?.8660254f:-.8660254f,.5f);
        int value(int i)=>i==0?p.Survival:i==1?p.Speed:p.Savings;
        Vector2 pos(int i)=>center+axis(i)*(value(i)*r/5);
        string label(int i)=>i==0?L10n.Text("生存","Survival"):i==1?L10n.Text("速度","Speed"):L10n.Text("储备","Reserve");
        Vector4 hue(int i)=>TraitInk(i==0?PresetFeature.Rescue:i==1?PresetFeature.Timing:PresetFeature.Loot);
        for(int j=1;j<=5;j++)
        {
            float s=j*r/5;
            dl.AddTriangle(center+axis(0)*s,center+axis(1)*s,center+axis(2)*s,Tone(MutedText,j==5?.72f:.28f));
        }
        for(int i=0;i<3;i++)dl.AddLine(center,center+axis(i)*r,Tone(MutedText,.49f));
        dl.AddTriangleFilled(pos(0),pos(1),pos(2),Tone(Gold,.28f));
        dl.AddTriangle(pos(0),pos(1),pos(2),Tone(Gold),1.8f);
        for(int i=0;i<3;i++)
        {
            dl.AddCircleFilled(pos(i),.19f*e,Tone(hue(i)));
            var a=center+axis(i)*r+new Vector2(0,(i==0?-1.13f:.29f)*e);
            LabelAt(a-Vector2.UnitX*TextW(label(i))*.5f,label(i),hue(i));
        }
        ImGui.Dummy(new Vector2(side?8.45f*e:width,6.82f*e));
        if(chartOnly)return;
        if(side)ImGui.SameLine();
        ImGui.BeginGroup();
        for(int i=0;i<3;i++)
        {
            if(!editing)
            {
                ImGui.TextColored(hue(i),label(i)+"   "+value(i)+"/5");
                if(i!=2)ImGui.Spacing();
                continue;
            }
            ImGui.SetNextItemWidth(-5.1f*e);
            int score=value(i);
            if(ImGui.SliderInt(label(i)+"##score"+i,ref score,1,5,"%d/5"))
            {
                score=Math.Clamp(score,1,5);
                if(i==0)_draftSurvival=score;else if(i==1)_draftSpeed=score;else _draftSavings=score;
            }
        }
        ImGui.EndGroup();
    }

    private void ShowPersonalInputs(StrategyPreset preset)
    {
        if(preset.Ratings is { } scores && ImGui.GetContentRegionAvail().X>=Em*29 &&
            ImGui.BeginTable("##myStyle",2,ImGuiTableFlags.BordersInnerV|ImGuiTableFlags.SizingStretchProp))
        {
            try
            {
                ImGui.TableSetupColumn("##chart",ImGuiTableColumnFlags.WidthFixed,Em*10f);
                ImGui.TableSetupColumn("##values",ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                Radar(scores,false,true);
                ImGui.TableSetColumnIndex(1);
                WrapColor(Gold,L10n.Text($"生存 {scores.Survival}　速度 {scores.Speed}　储备 {scores.Savings}",
                    $"Survival {scores.Survival} · Speed {scores.Speed} · Reserve {scores.Savings}"));
                PersonalValues(preset);
            }
            finally {ImGui.EndTable();}
            return;
        }
        if(preset.Ratings is { } compact)Radar(compact,false);
        PersonalValues(preset);
    }

    private static void PersonalValues(StrategyPreset preset)
    {
        var mode = preset.Smart ? L10n.Text("智能","Smart") : L10n.Text("自定义","Custom");
        ImGui.TextWrapped(L10n.Text($"{mode} · 迷宫药 {preset.DungeonHp}% · 通用药 {preset.GeneralHp}% · {preset.Rules.Length} 条规则",
            $"{mode} · Dungeon {preset.DungeonHp}% · General {preset.GeneralHp}% · {preset.Rules.Length} rules"));
        if(preset.Recovery is { } potions)
        {
            var d=potions.UseDungeon?L10n.Text("开","On"):L10n.Text("关","Off");
            var g=potions.UseGeneric?L10n.Text("开","On"):L10n.Text("关","Off");
            string name=GenericRecoveryPotionCatalog.GetOption(potions.GenericItemId).Name;
            ImGui.TextWrapped(L10n.Text($"迷宫专用药 · {d}　通用药 · {name}（{g}）",$"Dungeon potion · {d}    {name} · {g}"));
        }
        else WrapColor(MutedText,L10n.Text("药品和开关沿用本地设置。","Keep local potion choices and switches."));
        if(preset.Enemies is { } lists)
        {
            string display(string s)=>string.IsNullOrWhiteSpace(s)?L10n.Text("空（应用会清空）","Empty (clears on apply)"):s;
            WrapColor(WarningText,L10n.Text("应用时替换黑白名单，名称跨语言不会自动翻译。","Applying replaces both lists. Names are not translated between clients."));
            if(ImGui.TreeNodeEx(L10n.Text("核对两份名单##checkLists","Inspect both lists##checkLists"),ImGuiTreeNodeFlags.NoTreePushOnOpen))
            {
                WrapColor(ErrorText,L10n.Text("黑名单 · ","Avoid · ")+display(lists.Avoid));
                WrapColor(SuccessText,L10n.Text("白名单 · ","Allow · ")+display(lists.Allow));
            }
        }
        else WrapColor(MutedText,L10n.Text("不更改当前黑白名单。","Keep current enemy lists."));
    }
}
