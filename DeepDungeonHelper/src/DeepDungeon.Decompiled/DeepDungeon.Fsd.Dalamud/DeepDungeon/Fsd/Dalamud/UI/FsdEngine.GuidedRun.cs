#nullable enable
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

// Both setup views edit the same settings. The guide has no second farm plan
// and never starts, creates or deletes a save when navigating between steps.
internal static class GuidedRun
{
    internal static int Goal(FarmingMode m) => m switch
    {
        FarmingMode.DeepProgression => 0, FarmingMode.Hoard => 1,
        FarmingMode.SpeedLeveling => 2, FarmingMode.Aetherpool or FarmingMode.HoardDiscovery => 3, _ => -1
    };

    internal static bool Choose(FarmingSettings f,int goal)
    {
        if (goal is <0 or >3 || Goal(f.Mode)==goal) return false;
        bool party=f.PartyFor(f.Mode).Enabled;
        f.Mode=goal switch {0=>FarmingMode.DeepProgression,1=>FarmingMode.Hoard,
            2=>FarmingMode.SpeedLeveling,_=>FarmingMode.Aetherpool};
        f.TeamEnabled=party && goal is 0 or 1;
        if(goal==1) f.NormalizeHoardEntrance(f.DungeonId);
        if(goal==2) f.NormalizeSpeedLevelingEntrance(f.DungeonId);
        return true;
    }
    internal static bool SetParty(FarmingSettings f,bool enabled)
    {
        if (Goal(f.Mode) is not (0 or 1 or 2) || f.PartyFor(f.Mode).Enabled==enabled) return false;
        if (f.Mode==FarmingMode.SpeedLeveling) f.SpeedLevelingFixedPartyEnabled=enabled;
        else f.TeamEnabled=enabled;
        return true;
    }
    internal static bool Emergency(FarmingSettings f) => f.Mode==FarmingMode.DeepProgression &&
        !f.TeamEnabled && !f.SummitRush && f.DeepProgressionEmergencyTakeoverEnabled;

    internal static bool ShowAction(bool quick,int step,bool running,bool paused) =>
        running || paused || quick || step==2;

    internal static string Route(FarmingSettings f)
    {
        uint id=f.DungeonId;
        if (id is <1 or >4) return L10n.Text("请选择地宫","Select a dungeon");
        if (Emergency(f)) return L10n.Text("仅本组 · 保留原档","Current set only · keep save");
        if (f.Mode==FarmingMode.DeepProgression)
        {
            int start=f.SummitRush ? FarmingPlan.SummitEntry(id) : 1;
            int end=id==1 ? 200 : 100;
            return L10n.Text($"第 {start}–{end} 层",$"F{start}–{end}");
        }
        if(f.Mode==FarmingMode.Hoard && f.DirectedHoard)
        {
            if(f.TeamEnabled && f.TreasureRole==FixedPartyRole.Member)
                return L10n.Text("跟随队长的目标和停止条件","Use the leader’s target and stop condition");
            if(f.SelectedSack() is not { } sack)return L10n.Text("请重新选择目标","Select a target again");
            int from=sack.FirstEntry;
            string fast=from<sack.First?L10n.Text($"{from}–{sack.First-1} 层速刷 > ",$"Rush F{from}–{sack.First-1} > "):"";
            return fast+L10n.Text($"{Math.Max(from,sack.First)}–{sack.Last} 层挖宝 · {sack.Zh}",
                $"Hunt F{Math.Max(from,sack.First)}–{sack.Last} · {sack.En}");
        }
        if (f.Mode is FarmingMode.Hoard or FarmingMode.SpeedLeveling)
        {
            int start=f.Mode==FarmingMode.Hoard?HoardEntryPolicy.NormalizeEntry(id,f.HoardStartFloor)
                :SpeedLevelingPolicy.NormalizeEntry(id,f.SpeedLevelingStartFloor);
            return L10n.Text($"第 {start}–{start+9} 层",$"F{start}–{start+9}");
        }
        return L10n.Text("复用准备存档","Reuse a prepared save");
    }
}

internal partial class FsdEngine
{
    private int _guideStep;
    private void ChooseSetup(bool quick)
    {
        if (_configuration.QuickRunSetup==quick)return;
        _configuration.QuickRunSetup=quick;
        _configuration.Save();
        _resetScroll=true;
    }

    private void GuideStep(int step)
    {
        _guideStep=Math.Clamp(step,0,2);
        _resetScroll=true;
    }

    internal static string AreaTitle(uint id) =>
        id is >=1 and <=4 ? DungeonLabelsFor(true)[id==4 ? 0 : (int)id] : "—";

    private string GuidePlanCaption()
    {
        var f=_configuration.Farming;
        bool team=f.PartyFor(f.Mode).Enabled;
        string mode=f.Mode switch
        {
            FarmingMode.Hoard => f.DirectedHoard ? L10n.Text("定向挖宝","Target hoard") : L10n.Text("挖宝藏","Hoard hunt"),
            FarmingMode.SpeedLeveling => L10n.Text("速刷练级","Leveling"),
            FarmingMode.Aetherpool => L10n.Text("强化／陶片","Potsherds"),
            FarmingMode.HoardDiscovery => L10n.Text("宝藏发现成就","Hoard achievement"),
            _ when GuidedRun.Emergency(f) => L10n.Text("紧急接手","Take over"),
            _ when f.SummitRush => L10n.Text("登顶速刷","Summit Rush"),
            _ => team?L10n.Text("组队登顶","Party climb"):L10n.Text("死灵术士","Necromancer")
        };
        string role=!team ? L10n.Text("单人","Solo") : f.PartyFor(f.Mode).Role==FixedPartyRole.Leader
            ? L10n.Text("队长","Leader") : L10n.Text("队员","Member");
        var name=AreaTitle(f.DungeonId);
        return name+"  ·  "+mode+"  ·  "+role;
    }

    private void GuideToggle()
    {
        bool quick=_configuration.QuickRunSetup;
        string toggle=quick?L10n.Text("带我配置","Guide me"):L10n.Text("切换快速配置","Quick setup");
        float w=ImGui.GetContentRegionAvail().X, gap=ImGui.GetStyle().ItemSpacing.X, button=TextW(toggle)+1.6f*Em;
        bool wrap=w<button+Em*(L10n.English?20:19);
        float left=ImGui.GetCursorPosX(), labelWidth=wrap?w:w-button-gap;
        if (quick) ImGui.TextColored(Gold,L10n.Text("快速配置","Quick setup"));
        else
        {
            float col=MathF.Floor((labelWidth-2*gap)/3);
            for(int i=0;i<3;i++)
            {
                if(i>0) ImGui.SameLine();
                string caption=i switch {0=>L10n.Text("1  选目标","1  Goal"),1=>L10n.Text("2  定计划","2  Plan"),
                    _=>L10n.Text("3  出发核对","3  Review")};
                if(Bevel("##stage"+i,caption,col,_guideStep==i,true))GuideStep(i);
            }
        }
        if(!wrap)ImGui.SameLine(left+w-button);
        if(ImGui.Button(toggle+"##setupMode",new Vector2(button,Em*1.85f)))
        {
            ChooseSetup(!quick);
            if(quick)GuideStep(0);
        }
        if(ImGui.IsItemHovered())ImGui.SetTooltip(L10n.Text("会记住你的选择，切换时沿用当前计划。","Remember this choice. Switching views keeps the plan."));
    }

    private void SelectDungeon(FarmingSettings f,uint id)
    {
        if (id==f.DungeonId)return;
        f.DungeonId=id;
        if(f.Mode==FarmingMode.SpeedLeveling)f.ResetSpeedLevelingEntranceOnDungeonChange();
        else if(f.Mode==FarmingMode.Hoard)
        {
            f.ResetHoardEntranceOnDungeonChange(id);
            if(id==4) _fsfScenarioIndex=_configuration.NecromancerFsdScenarioIndex=0;
        }
        SaveGuideChange();
    }

    private void SaveGuideChange()
    {
        _configuration.Save();
        ClearStalePauseFeedback();
    }

    private void GoalCard(int n,float w,float h,string title,string description,GuideArt.Glyph glyph)
    {
        var f=_configuration.Farming;
        var a=ImGui.GetCursorScreenPos();
        bool hit=ImGui.InvisibleButton("##goal"+n,new(w,h));
        if (hit && GuidedRun.Choose(f,n)) SaveGuideChange();
        bool on=GuidedRun.Goal(f.Mode)==n;
        PanelSurface(a,a+new Vector2(w,h),on,ImGui.IsItemHovered());
        float icon=2.05f*Em;
        var p=a+new Vector2(.66f*Em,(h-icon)*.5f);
        if(n==1)PaintIcon(GuideIcons.Hoard,p,icon);
        else if(!GuideArt.Draw(glyph,p,icon))PaintIcon(GuideIcons.Mode,p,icon);
        var x=a+new Vector2(3.25f*Em,0);
        float box=w-3.8f*Em;
        float indexH=ImGui.CalcTextSize(title,false,box).Y, bodyH=ImGui.CalcTextSize(description,false,box).Y;
        x.Y+=(h-indexH-bodyH-.26f*Em)*.5f;
        CardText(x,title,on?Gold:Ivory,box);
        CardText(x+new Vector2(0,indexH+.26f*Em),description,MutedText,box);
    }

    private void ChooseGoal()
    {
        var f=_configuration.Farming;
        var ids=FarmingDungeonIds;
        var labels=DungeonLabelsFor(ids.Length==4);
        Section(L10n.Text("去哪个地宫？","Choose a dungeon"));
        float w=ImGui.GetContentRegionAvail().X,gap=ImGui.GetStyle().ItemSpacing.X;
        float bw=0;
        foreach(string name in labels) bw=Math.Max(bw,TextW(name)+Em);
        int columns=bw*ids.Length+(ids.Length-1)*gap<=w ? ids.Length : bw*2+gap<=w ? 2 : 1;
        for(int i=0;i<ids.Length;i++)
        {
            if(i%columns!=0) ImGui.SameLine();
            if(Bevel("##chooseArea"+i,labels[i],(w-(columns-1)*gap)/columns,ids[i]==f.DungeonId,true))
                SelectDungeon(f,ids[i]);
        }
        if(Array.IndexOf(ids,f.DungeonId)<0)WrapColor(WarningText,PtUnavailable);
        Section(L10n.Text("这次想做什么？","Choose a goal"));
        bool paired=w>=Em*29.5f;
        float cw=paired?MathF.Floor((w-gap)/2):w;
        string title(int i)=>i switch {0=>L10n.Text("我要登顶","Reach the summit"),1=>L10n.Text("我要挖宝","Hunt for treasure"),
            2=>L10n.Text("我要练级","Level a job"),_=>L10n.Text("陶片与成就","Shards & achievements")};
        string help(int i)=>i switch {0=>L10n.Text("从头挑战、速刷或接手存档","Fresh run, rush or continue a save"),
            1=>L10n.Text("刷固定十层或指定宝藏","Repeat a set or target a sack"),
            2=>L10n.Text("反复打十层，自选开箱类型","Repeat ten floors, choose coffers"),
            _=>L10n.Text("复用准备存档，刷陶片或发现次数","Reuse a save for shards or discoveries")};
        float height=4.2f*Em;
        for(int i=0;i<4;i++)height=Math.Max(height,1.65f*Em+ImGui.CalcTextSize(title(i),false,cw-3.8f*Em).Y+ImGui.CalcTextSize(help(i),false,cw-3.8f*Em).Y);
        for(int i=0;i<4;i++)
        {
            if(paired && i%2==1)ImGui.SameLine();
            GoalCard(i,cw,height,title(i),help(i),i switch { 0=>GuideArt.Glyph.Stairs,2=>GuideArt.Glyph.Sword,_=>GuideArt.Glyph.Scroll });
        }
        Section(L10n.Text("和谁一起？","Who is playing?"));
        if(GuidedRun.Goal(f.Mode)==3) WrapColor(MutedText,L10n.Text("仅单人 · 需要准备存档","Solo · prepare a save first"));
        else
        {
            var party=f.PartyFor(f.Mode);
            float slice=(w-gap)/2;
            if(Bevel("##solo",L10n.Text("单人","Solo"),slice,!party.Enabled,true)&&GuidedRun.SetParty(f,false))SaveGuideChange();
            ImGui.SameLine();
            if(Bevel("##party",L10n.Text("固定队","Party"),slice,party.Enabled,true)&&GuidedRun.SetParty(f,true))SaveGuideChange();
            if(f.PartyFor(f.Mode).Enabled)DrawGuideRole(f);
        }
        ImGui.Spacing();
        if(Array.IndexOf(ids,f.DungeonId)<0)return;
        if(f.Mode==FarmingMode.DeepProgression && f.TeamEnabled && !_currentInDeepDungeon)
            WrapColor(MutedText,L10n.Text("已有组队存档？在「出发核对」选择原队接手。","Already have a save? Select Resume party in Review."));
        if(f.Mode==FarmingMode.DeepProgression && !f.TeamEnabled)
        {
            WrapColor(MutedText,L10n.Text("已有存档可直接接手登顶。只想打完本组？请在下一步选紧急接手。",
                "Continue a save below. For this set only, choose Take over in Plan."));
            DrawSavedClimbButton(false);
        }
        if(Bevel("##goalNext",L10n.Text("下一步 · 定计划","Next · Plan"),w,true))GuideStep(1);
    }

    private void DrawGuideRole(FarmingSettings f)
    {
        var role=f.PartyFor(f.Mode).Role;
        bool leader=role==FixedPartyRole.Leader;
        float half=(ImGui.GetContentRegionAvail().X-ImGui.GetStyle().ItemSpacing.X)/2;
        bool a=Bevel("##glead",L10n.Text("我是队长","Leader"),half,leader,true);
        ImGui.SameLine();
        bool b=Bevel("##gmember",L10n.Text("我是队员","Member"),half,!leader,true);
        if(a&&!leader || b&&leader)
        {
            role=a ? FixedPartyRole.Leader : FixedPartyRole.Member;
            if(f.Mode==FarmingMode.SpeedLeveling)f.SpeedLevelingFixedPartyRole=role;
            else if(f.Mode==FarmingMode.Hoard)f.TreasureRole=role;
            else f.SummitRole=role;
            SaveGuideChange();
        }
    }
    private void GuideDetails()
    {
        var f=_configuration.Farming;
        WrapColor(Gold,GuidePlanCaption());
        if(f.Mode is FarmingMode.DeepProgression or FarmingMode.Aetherpool or FarmingMode.HoardDiscovery)
        {
            bool climb=f.Mode==FarmingMode.DeepProgression;
            bool second=climb?f.SummitRush:f.Mode==FarmingMode.HoardDiscovery;
            float half=(ImGui.GetContentRegionAvail().X-ImGui.GetStyle().ItemSpacing.X)/2;
            string a=!climb?L10n.Text("强化／陶片","Potsherds"):f.TeamEnabled?
                L10n.Text("组队登顶","Party climb"):L10n.Text("死灵术士","Necromancer");
            string b=!climb?L10n.Text("宝藏发现成就","Hoard achievement"):f.TeamEnabled?
                L10n.Text("组队快速登顶","Party rush"):L10n.Text("登顶速刷","Summit rush");
            bool first=Bevel("##firstMode",a,half,!second,true);
            ImGui.SameLine();
            bool last=Bevel("##secondMode",b,half,second,true);
            if(first&&second || last&&!second)
            {
                if(climb) f.SummitRush=last;
                else f.Mode=last?FarmingMode.HoardDiscovery:FarmingMode.Aetherpool;
                SaveGuideChange();
            }
        }
        DrawModeOptions(f,false);
    }

    private void GuideLinks()
    {
        Jump(Page.Treasure,Pane.Chests,L10n.Text("宝箱选择","Coffers"));
        InlineIfFits(10*Em);
        if(CanShow(Pane.Presets)) Jump(Page.Assist,Pane.Presets,L10n.Text("道具预设","Presets"));
        else Jump(Page.Assist,Pane.Strategy,L10n.Text("道具策略","Item strategy"));
        InlineIfFits(11*Em);
        Jump(Page.Settings,Pane.Entrance,L10n.Text("入口设置","Entrance"));
    }

    private void ReviewGuide(FarmingSettings f,FarmingPreferences preferences)
    {
        Section(L10n.Text("出发核对","Review the plan"));
        WrapColor(Gold,GuidePlanCaption());
        var party=f.PartyFor(f.Mode);
        if(!party.Enabled || f.Mode!=FarmingMode.DeepProgression)
            WrapColor(SuccessText,GuidedRun.Route(f));
        bool member=party.Enabled && party.Role==FixedPartyRole.Member;
        bool targeted=f.Mode==FarmingMode.Hoard && f.DirectedHoard;
        bool emergency=GuidedRun.Emergency(f);
        string stop=emergency?L10n.Text("本组结束即停，保留存档。","Stop after this set. Keep the save."):
            party.Enabled&&f.Mode==FarmingMode.DeepProgression?L10n.Text("组队登顶一次后停止。","Stop after one party climb."):
            targeted&&member?L10n.Text("停止条件由队长决定。","The leader sets the limit."):
            targeted&&f.TargetHoardStop==2?L10n.Text($"出本核对 · 实收至少 {f.TargetHoardQuantity} 个后停止。",$"Check on exit. Stop after {f.TargetHoardQuantity}+ sacks."):
            (targeted?f.TargetHoardStop==1:preferences.Infinite)?L10n.Text("无限循环","Unlimited"):
            L10n.Text($"完成 {(targeted?f.TargetHoardRounds:preferences.Cycles)} 轮后停止。",$"Stop after {(targeted?f.TargetHoardRounds:preferences.Cycles)} routes.");
        ImGui.TextWrapped(stop);
        if(!emergency && !(f.TeamEnabled && f.Mode==FarmingMode.DeepProgression))
        {
            string save=f.Mode switch
            {
                FarmingMode.HoardDiscovery or FarmingMode.Aetherpool => L10n.Text("复用准备存档。","Reuse the prepared save."),
                FarmingMode.Hoard when targeted => L10n.Text("原档接续。完成目标层段才重置本轮新档，提前达标保留未完成的档。","Continue the same save. Reset this run’s save only at the tier end. Keep it on early completion."),
                FarmingMode.DeepProgression when party.Enabled && !f.SummitRush => L10n.Text("每人预留一个空槽。登顶后保留存档。","Keep one free slot per member. Keep saves at the summit."),
                FarmingMode.DeepProgression => L10n.Text("从空槽新建，保底奖励未核验时保留现场。","New save. Unverified summit rewards require a manual check."),
                _ => L10n.Text("每组使用新存档，通关后重置本轮新档。","Create a new save for each set and reset it after a clear.")
            };
            WrapColor(MutedText,save);
        }
        if (f.Mode==FarmingMode.DeepProgression && !party.Enabled && !emergency)
        {
            WrapColor(WarningText,L10n.Text("「开始探索」会新建存档。要沿用原档请点这里。","Start creates a new save. To continue an existing one, choose below."));
            DrawSavedClimbButton(false);
        }
        Section(L10n.Text("本次设置","Run options"));
        var boxes=party.Enabled && f.Mode!=FarmingMode.SpeedLeveling ? TeamPolicy.Targets(f.Mode,party.Role) :
            FarmingTargetPolicy.Constrain(f.Mode,new FarmingTargets(FarmingSettings.WantsHoard(f.Mode,preferences.BandedEnabled==true,_configuration.SearchHoardWithIntuitionOnly),preferences.OpenGold,preferences.OpenSilver,preferences.OpenBronze),f.AllowPalaceSilver(f.Mode));
        bool skip=member&&f.Mode==FarmingMode.DeepProgression;
        string coffers=skip?"":(boxes.Gold?L10n.Text("金箱 ","Gold "):"")+(boxes.Silver?L10n.Text("银箱 ","Silver "):"")+(boxes.Bronze?L10n.Text("铜箱","Bronze"):"");
        if(string.IsNullOrWhiteSpace(coffers))coffers=L10n.Text("不开普通宝箱","No regular coffers");
        if(targeted&&!member)coffers=L10n.Text("挖宝段 · ","Hunt sets · ")+coffers;
        if (f.Mode==FarmingMode.Hoard && !member && _configuration.SearchHoardWithIntuitionOnly)
            ImGui.TextWrapped(L10n.Text("埋藏宝藏 · 仅感知生效时探索","Hoard · Intuition only"));
        if (targeted && !party.Enabled && f.SelectedSack() is { } tier)
            DrawHoardDifficulty(tier.Dungeon,tier.First,false);
        if (!targeted && f.Mode==FarmingMode.Hoard && !party.Enabled && f.DungeonId==4)
            DrawHoardDifficulty(f.DungeonId,_fsfScenarioIndex switch {1=>31,2=>71,_=>21},false);
        ImGui.TextWrapped(coffers+"  ·  "+(member?L10n.Text("队长管理共享道具","Leader manages items"):CurrentGuideStrategy()));
        if(!emergency)
        {
            string travel=!_configuration.AutoTravelToEntrance?L10n.Text("自行到场","Travel manually"):
                _configuration.EntranceTravelMode==DeepDungeonTravelMode.Normal?L10n.Text("常规移动","Normal travel"):L10n.Text("快速传送","Quick travel");
            ImGui.TextWrapped(travel+"  ·  "+(_configuration.AutoExchangeGrips
                ?L10n.Text($"兑换聚魔柄 · 保留 +{_configuration.GripReserve}",$"Exchange grips · keep +{_configuration.GripReserve}"):L10n.Text("不自动兑换","Exchange off")));
        }
        GuideLinks();
        if(!emergency){InlineIfFits(9*Em);Jump(Page.Treasure,Pane.Grip,L10n.Text("兑换设置","Grips"));}
        Section(L10n.Text("出发检查","Preflight"));
        if (!_companionCheckFailed)
        {
            var pal = _palantirLoaded ? L10n.Text("已加载","Loaded") : L10n.Text("未加载","Not loaded");
            string nav = _vnavReady ? _navigationLabel : L10n.Text("等待导航","Waiting for navigation");
            string rotation = ProviderName(_configuration.Rotation.Provider);
            WrapColor(MutedText,$"Palantir · {pal}    /    {rotation}    /    {nav}");
        }
        if(!string.IsNullOrWhiteSpace(_rotationPreflightError))WrapColor(ErrorText,_rotationPreflightError);
        if(!emergency&&!_vnavReady)WrapColor(WarningText,FsdStartupPolicy.VNavReminder);
        if(party.Enabled && !_currentInDeepDungeon)WrapColor(MutedText,L10n.Text("全员同模式、同层段，到入口后等队员就绪。","Match the mode and set. Wait for all members at the entrance."));
        if(ImGui.SmallButton(L10n.Text("查看审查报告","Review setup"))) RequestStartupReport();
        InlineIfFits(9*Em);
        Jump(Page.Help,Pane.Audit,L10n.Text("检查配套","Check providers"));
        InlineIfFits(9*Em);
        if(ImGui.SmallButton(L10n.Text("‹ 上一步","< Back")))GuideStep(1);
    }
}
