#nullable enable
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Core;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private static void CardText(Vector2 pos, string value, Vector4 ink, float width)
    {
        if(width < 1)return;
        if(TextW(value) <= width) { LabelAt(pos,value,ink);return; }
        // Let ImGui do CJK and word wrapping at the current UI scale.
        var restore=ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(pos);
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX()+width);
        ImGui.PushStyleColor(ImGuiCol.Text,ink);
        try { ImGui.TextUnformatted(value); }
        finally { ImGui.PopStyleColor();ImGui.PopTextWrapPos();ImGui.SetCursorScreenPos(restore); }
    }

    private static void PanelSurface(Vector2 a,Vector2 b,bool selected,bool hot=false,bool live=false)
    {
        var dl=ImGui.GetWindowDrawList();
        Vector4 line=selected?Gold:live?SuccessText:Rgb(Block?0x79806e:Wild?0x796a5b:0x51597d);
        var fill=Rgb(selected?(Block?0xb8d39f:Wild?0x573e2e:0x3b3042):(Block?0xd5d9ce:Wild?0x302c29:0x222640));
        float r=Wild||Block?0:.2f*Em;
        dl.AddRectFilled(a,b,Tone(hot?Vector4.Lerp(fill,Gold,.13f):fill),r);
        dl.AddRect(a,b,Tone(line),r);
        if(Block)
        {
            dl.AddLine(a+Vector2.One,new(b.X-1,a.Y+1),Tone(Vector4.One,.66f),2);
            dl.AddLine(a+Vector2.One,new(a.X+1,b.Y-2),Tone(Vector4.One,.54f),2);
            dl.AddLine(new(a.X+1,b.Y-2),b-new Vector2(1,2),Tone(line,.6f),2);
        }
        if(Wild)
        {
            dl.AddLine(a+new Vector2(1,2),new(a.X+(b.X-a.X)*.46f,a.Y),Tone(line,.64f));
            for (int i=1;i<=4;i++) dl.AddLine(b-new Vector2(4*i+3,2),b-new Vector2(4*i-1,6),Tone(line,.46f));
        }
        if(selected||live)dl.AddRectFilled(a+Vector2.One,new(a.X+.24f*Em,b.Y-1),Tone(live?SuccessText:Gold));
    }

    private PresetStyle[] BuiltinStyles()
    {
        if(_styles==null||_catalogLanguage!=DdhLanguage.Current)
        {
            _styles=PresetCatalog.Create();
            _catalogLanguage=DdhLanguage.Current;
        }
        return _styles;
    }

    private string CurrentGuideStrategy()
    {
        var book=_configuration.Strategies;
        if(book.Smart)return L10n.Text("智能管理","Smart items");
        if (_lastAppliedProfile is { } current && book.Saved.Contains(current) && book.MatchesCurrent(_configuration,current))
            return current.Name;
        foreach(var s in BuiltinStyles())
            if(book.MatchesCurrent(_configuration,s.Template))return s.Template.Name;
        foreach(var p in book.Saved)
            if(book.MatchesCurrent(_configuration,p))return p.Name;
        return L10n.Text("自定义规则","Custom rules");
    }

    private void ConceptIcon(uint key,Vector2 at,float size)
    {
        if(GuideArt.Concept(key) is { } glyph && GuideArt.Draw(glyph,at,size))return;
        PaintIcon(key,at,size);
    }

    private void CardList(PresetStyle[] all)
    {
        float e=Em,w=ImGui.GetContentRegionAvail().X,tw=Math.Max(1,w-e*3.7f);
        WrapColor(SuccessText,L10n.Text("生效中　","Active · ")+CurrentGuideStrategy());
        for(int i=0;i<all.Length;i++)
        {
            var st=all[i];var item=st.Template;
            bool live=_configuration.Strategies.MatchesCurrent(_configuration,item);
            string tag=Tag(st,true),scope=Scope(st,true);
            float badgeWidth=TextW(tag)+1.65f*e;
            bool extra=badgeWidth+TextW(scope)>tw;
            float title=ImGui.CalcTextSize(item.Name,false,tw).Y;
            float height=title+e*2.67f+(extra?ImGui.CalcTextSize(scope,false,tw).Y+.24f*e:0);
            var a=Vector2.Round(ImGui.GetCursorScreenPos());var b=a+new Vector2(w,height);
            ImGui.PushID(i);
            bool clicked=ImGui.InvisibleButton("##ddhStyle",new Vector2(w,height));
            ImGui.PopID();
            if(clicked){_styleIndex=i;_strategyNotice="";_previewRules=false;}
            bool focus=_styleIndex==i;
            PanelSurface(a,b,focus,ImGui.IsItemHovered(),live);
            PresetTip(item,st);
            var pos=a+new Vector2(.55f*e,(height-1.95f*e)/2);
            ConceptIcon(GuideIcons.Preset(st.Feature),pos,1.95f*e);
            float left=a.X+e*3.04f;
            CardText(new(left,a.Y+.44f*e),item.Name,focus?Gold:Ivory,tw);
            float cy=a.Y+title+1.49f*e;
            Badge(new(left+TextW(tag)*.5f+.56f*e,cy),tag,TraitInk(st.Feature));
            CardText(extra?new(left,cy+.81f*e):new(left+badgeWidth,cy-.5f*e),scope,MutedText,extra?tw:tw-badgeWidth);
            if(live)
            {
                var dl=ImGui.GetWindowDrawList();
                var p=TextW(item.Name)+e*1.8f<=tw?new Vector2(b.X-1.63f*e,a.Y+e):pos+new Vector2(1.24f*e,1.74f*e);
                if(p.X<left)dl.AddCircleFilled(p+new Vector2(.36f*e,0),.58f*e,Tone(LightPopupBackground));
                dl.AddLine(p,p+new Vector2(.3f,.28f)*e,Tone(SuccessText),2);
                dl.AddLine(p+new Vector2(.3f,.28f)*e,p+new Vector2(.84f,-.34f)*e,Tone(SuccessText),2);
            }
        }
        WrapColor(MutedText,L10n.Text("悬停看简介，点击只预览。评分以开启自动偏移和灵活动态偏移为前提，仅表示策略倾向，不代表通关率。",
            "Hover for details. Click to preview. Ratings assume Auto Offset and Dynamic Offset. They show strategy, not clear rates."));
    }

    private void CardScore(string label,uint key,int score,Vector4 ink,string tip)
    {
        float w=ImGui.GetContentRegionAvail().X,e=Em;
        var p=Vector2.Round(ImGui.GetCursorScreenPos());
        var dl=ImGui.GetWindowDrawList();
        float nameW=L10n.English?MathF.Max(TextW("Survival"),TextW("Reserve")):2*e;
        float start=nameW+2.2f*e, gap=.24f*e;
        float step=(w-start-2.22f*e)/5;
        bool mini=step<e*.8f;
        if(mini){start=0;step=w/5;}
        float cy=p.Y+(mini?1.92f:.73f)*e;
        ConceptIcon(key,p+new Vector2(.08f,.07f)*e,e*1.28f);
        LabelAt(p+new Vector2(1.63f,.19f)*e,label,Ivory);
        string value=score switch{1=>"1/5",2=>"2/5",3=>"3/5",4=>"4/5",_=>"5/5"};
        LabelAt(new(p.X+w-TextW(value),p.Y+.19f*e),value,ink);
        for(int i=0;i<5;i++)
        {
            float x=p.X+start+i*step;
            var a=Vector2.Round(new Vector2(x,cy-.29f*e));
            var b=Vector2.Round(new Vector2(x+step-gap,cy+.29f*e));
            uint fill=Tone(i<score?ink:Rgb(Block?0x939b8c:Wild?0x5a5147:0x414866));
            float d=Math.Min(.21f*e,step*.22f);
            if(Wild)
                dl.AddQuadFilled(new(a.X+d,a.Y),new(b.X,a.Y),new(b.X-d,b.Y),new(a.X,b.Y),fill);
            else if(Block)
            {
                dl.AddRectFilled(a,b,fill);
                dl.AddRect(a,b,Tone(Ivory,.6f));
                dl.AddLine(a+Vector2.One,new(b.X-1,a.Y+1),Tone(Vector4.One,.53f));
            }
            else
            {
                dl.AddRectFilled(new(a.X+d,a.Y),new(b.X-d,b.Y),fill);
                dl.AddTriangleFilled(new(a.X,cy),new(a.X+d,a.Y),new(a.X+d,b.Y),fill);
                dl.AddTriangleFilled(new(b.X,cy),new(b.X-d,b.Y),new(b.X-d,a.Y),fill);
                if(i<score)dl.AddLine(new(a.X+d,a.Y+1),new(b.X-d,a.Y+1),Tone(Vector4.One,.35f));
            }
        }
        ImGui.Dummy(new(w,(mini?2.4f:1.42f)*e));
        if(ImGui.IsItemHovered())ImGui.SetTooltip(tip);
    }

    private void DetailCard(PresetStyle st,StrategyBook book,PresetPage page)
    {
        var item=st.Template;
        bool live=book.MatchesCurrent(_configuration,item);
        float w=ImGui.GetContentRegionAvail().X;
        WrapColor(live?SuccessText:Gold,live?L10n.Text("当前已生效","Currently active"):L10n.Text("正在预览 · 尚未应用","Preview · not applied"));
        float sz=2.32f*Em;
        ConceptIcon(GuideIcons.Preset(st.Feature),ImGui.GetCursorScreenPos(),sz);
        ImGui.Dummy(new(sz));ImGui.SameLine();
        ImGui.BeginGroup();
        ImGui.TextWrapped(item.Name);
        WrapColor(TraitInk(st.Feature),Tag(st,true)+"  ·  "+Scope(st,true));
        ImGui.EndGroup();
        ImGui.Separator();
        CardScore(L10n.Text("生存","Survival"),GuideIcons.Shield,st.Survival,TraitInk(PresetFeature.Rescue),
            L10n.Text("遇到危险时的保命能力","Surviving danger"));
        CardScore(L10n.Text("速度","Speed"),GuideIcons.Boots,st.Speed,TraitInk(PresetFeature.Timing),
            L10n.Text("主动消耗资源，加快探索","Spending resources for speed"));
        CardScore(L10n.Text("储备","Reserve"),GuideIcons.Pack,st.Savings,TraitInk(PresetFeature.Loot),
            L10n.Text("为高层与首领保留关键资源","Holding items for higher floors and bosses"));
        ImGui.Separator();
        ImGui.TextWrapped(st.Feature switch
        {
            PresetFeature.Timing=>L10n.Text("时间充裕时储备道具，进度落后时提速。","Save items when ahead. Spend when behind."),
            PresetFeature.Rescue=>L10n.Text("低血量时优先防御，残血无药时动用应急储备。","Reserve defenses for low HP without potions."),
            PresetFeature.Burst=>L10n.Text("优先攻击强化，遇远程威胁时补防御。","Prioritize damage. Defend against ranged threats."),
            PresetFeature.Loot=>L10n.Text("优先宝箱和掉落，沿用个人开箱设置。","Favor drops. Keep your own coffer choices."),
            _=>L10n.Text("天宫魔石清场，奥丁优先留给温罗。","Clear with magicite. Save Odin for Onra.")
        });
        WrapColor(Gold,L10n.Text($"迷宫药 {item.DungeonHp}% · 通用药 {item.GeneralHp}% · {item.Rules.Length} 条规则",
            $"Dungeon {item.DungeonHp}% · General {item.GeneralHp}% · {item.Rules.Length} rules"));
        var f=_configuration.Farming;
        bool fits=st.Loot?f.Mode is FarmingMode.SpeedLeveling or FarmingMode.Hoard:
            f.Mode==FarmingMode.DeepProgression && (st.Area==0||st.Area==f.DungeonId);
        if(!fits)WrapColor(WarningText,L10n.Text("这套预设的适用范围与当前计划不同。","Scope differs from the current plan."));
        else if(!live)WrapColor(MutedText,L10n.Text("应用会替换规则、智能开关和两种恢复药阈值。","Applying replaces rules, smart mode and both potion thresholds."));
        PresetActions(item,book,page,w,ImGui.GetStyle().ItemSpacing.X,live);
    }

    private StrategyPreset PickBuiltin(StrategyBook book,PresetPage page)
    {
        var all=BuiltinStyles();
        _styleIndex=Math.Clamp(_styleIndex,0,all.Length-1);
        bool split=ImGui.GetContentRegionAvail().X>=Em*(L10n.English?31.5f:28f);
        if(split&&ImGui.BeginTable("##presetSplit",2,ImGuiTableFlags.SizingStretchProp|ImGuiTableFlags.BordersInnerV))
        {
            try
            {
                ImGui.TableSetupColumn("##list",ImGuiTableColumnFlags.WidthStretch,1.07f);
                ImGui.TableSetupColumn("##detail",ImGuiTableColumnFlags.WidthStretch,1f);
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);CardList(all);
                ImGui.TableSetColumnIndex(1);DetailCard(all[_styleIndex],book,page);
            }
            finally { ImGui.EndTable(); }
        }
        else
        {
            CardList(all);
            ImGui.Separator();
            DetailCard(all[_styleIndex],book,page);
        }
        return all[_styleIndex].Template;
    }
}
