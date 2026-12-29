#nullable enable
using System;
using System.Linq;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Dalamud.GameState;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private int _ruleDungeon, _ruleMode, _ruleFirst = 1, _ruleLast = 100, _ruleSlot = 3, _reserve, _trigger, _priority = 5;
    private int _presetIndex;
    private bool _deletePreset;
    private string _presetName = "", _strategyNotice = "";
    private static readonly string[] AreasZh = ["全部迷宫","死者宫殿","天之御柱","正统优雷卡","朝圣交错路"];
    private static readonly string[] AreasEn = ["All areas","Palace","Heaven","Orthos","Pilgrim"];
    private static readonly string[] RuleModesZh = ["全部模式","挖宝藏","强化／陶片","宝藏发现成就","死灵术士","速刷练级","登顶速刷","组队挖宝","组队登顶","组队练级"];
    private static readonly string[] RuleModesEn = ["All modes","Hoard","Potsherds","Hoard achievement","Necromancer","Leveling","Summit rush","Party hoard","Party climb","Party leveling"];
    private static readonly string[] ItemNamesZh = ["咒印解除","全景","强化攻击","强化防御","增加宝箱","减少敌人","改变敌人","解除诅咒","提高掉落","形态变化","魔法效果解除","","","感知宝藏","重生",""];
    private static readonly string[] ItemNamesEn = ["Safety","Sight","Strength","Steel","Affluence","Flight","Alteration","Purity","Fortune","Witching","Serenity","","","Intuition","Raising",""];
    private static readonly string[] TriggersZh = ["默认条件","仅 Boss","战斗中","仇恨怪 ≥ 3","普通层","仅挖宝","禁止自动使用","传送门开启"];
    private static readonly string[] TriggersEn = ["Default","Boss only","Combat","3+ enemies","Non-boss","Hoard only","Never","Passage open"];
    private static string[] ModeLabels => L10n.Labels(RuleModesZh, RuleModesEn);

    private static readonly string[][] ExclusiveZh = [
        ["四宫同槽位 · 12","四宫同槽位 · 13","四宫同槽位 · 16"],
        ["死宫专属·曼提克化","死宫专属·梦魔化","死宫专属·基路伯化"],
        ["天宫专属·弱化敌人","天宫专属·隐形","天宫专属·石化敌人","天宫魔石·伊弗利特","天宫魔石·泰坦","天宫魔石·迦楼罗","天宫魔石·奥丁"],
        ["U宫专属·缓速","U宫专属·大漩涡","U宫专属·恐慌装甲","U宫亚灵体·乌内","U宫亚灵体·多加","U宫亚灵体·洋葱剑士"],
        ["妖宫专属·加速","妖宫专属·净化护符","妖宫专属·朝圣的指引","妖宫魔香·宿命","妖宫魔香·敏慧","妖宫魔香·安宁"]
    ];
    private static readonly string[][] ExclusiveEn = [
        ["All areas · slot 12","All areas · slot 13","All areas · slot 16"],
        ["PotD · Rage","PotD · Lust","PotD · Resolution"],
        ["HoH · Frailty","HoH · Concealment","HoH · Petrification","HoH Magicite · Inferno","HoH Magicite · Crag","HoH Magicite · Vortex","HoH Magicite · Elder"],
        ["EO · Lethargy","EO · Storms","EO · Dread","EO Demiclone · Unei","EO Demiclone · Doga","EO Demiclone · Onion Knight"],
        ["PT · Haste","PT · Purification","PT · Devotion","PT Incense · Poisonfruit","PT Incense · Mazeroot","PT Incense · Barkbalm"]
    ];
    internal static string RuleItemLabel(int dungeon, int slot, bool english)
    {
        if (!StrategyBook.IsExclusive(slot)) return english ? ItemNamesEn[slot] : L10n.Chinese(ItemNamesZh[slot]);
        int index = slot switch { 11 => 0, 12 => 1, 15 => 2, _ => slot - StrategyBook.StoneBase + 2 };
        return english ? ExclusiveEn[dungeon][index] : L10n.Chinese(ExclusiveZh[dungeon][index]);
    }

    private void PickRuleItem()
    {
        bool english = L10n.English;
        ImGui.SetNextItemWidth(-1);
        if (!ImGui.BeginCombo("##item", RuleItemLabel(_ruleDungeon, _ruleSlot, english), ImGuiComboFlags.HeightLarge)) return;
        try
        {
            int area = _ruleDungeon;
            void Option(int d, int slot)
            {
                bool selected = _ruleSlot == slot && (d == 0 || area == d);
                if (ImGui.Selectable(RuleItemLabel(d,slot,english),selected))
                {
                    _ruleSlot = slot;
                    if (d != 0) _ruleDungeon = d;
                }
                if (selected) ImGui.SetItemDefaultFocus();
            }
            for (int i=0; i<16; ++i)
                if (!StrategyBook.IsExclusive(i)) Option(0,i);
            for (int d=1; d<=(PilgrimsTraverseAvailability.IsAvailable ? 4 : 3); ++d)
            {
                if (area != 0 && area != d) continue;
                ImGui.Separator();
                Option(d,11); Option(d,12); Option(d,15);
                for (int id=1; id<=StrategyBook.StoneTypes(d); ++id) Option(d,StrategyBook.StoneBase+id);
            }
        }
        finally { ImGui.EndCombo(); }
    }

    private void DrawStrategySettings()
    {
        var book = _configuration.Strategies;
        Section(L10n.Text("探索策略", "Run strategy"));
        bool smart = book.Smart;
        if (ImGui.Checkbox(L10n.Text("智能魔陶器管理","Smart pomanders"),ref smart))
        {
            book.Smart = smart;
            _configuration.Save();
        }
        ImGui.SameLine();
        ImGui.TextColored(Gold, smart ? L10n.Text("自动决策","Automatic") : L10n.Text($"自定义 · {book.Rules.Count} 条",$"Custom · {book.Rules.Count} rules"));
        if (!smart && ImGui.CollapsingHeader(L10n.Text("魔陶器与专属道具规则","Pomander and special item rules"))) DrawRules(book);
        if (ImGui.CollapsingHeader(L10n.Text("怪物名单","Enemy lists")))
        {
            ImGui.TextWrapped(L10n.Text("填完整怪名或名称 ID，逗号分隔。黑名单优先，其次白名单，再按内置避战。白名单解除避战，不强制优先攻击。","Exact names or name IDs, comma-separated. Avoid overrides Allow, then built-in rules. Allow only removes avoidance."));
            ImGui.TextWrapped(L10n.Text("已交战的怪照常处理。传送开启后不为过层拉怪。未开门且巡房用尽后先找非黑名单怪，确无选择才打最近的避战怪。","Defend against engaged foes. No quota pulls after passage opens. When search is exhausted, try allowed enemies first, then the nearest avoided foe."));
            string allow = book.Allow, avoid = book.Avoid;
            ImGui.SetNextItemWidth(-10 * Em);
            if (ImGui.InputText(L10n.Text("白名单","Allow"),ref allow, 1600)) { book.Allow = allow; _configuration.Save(); }
            ImGui.SetNextItemWidth(-10 * Em);
            if (ImGui.InputText(L10n.Text("黑名单","Avoid"),ref avoid, 1600)) { book.Avoid = avoid; _configuration.Save(); }
        }
        if (ImGui.CollapsingHeader(L10n.Text("预设管理与分享","Manage and share presets"))) DrawPresets(book);
        if (_strategyNotice.Length != 0) ImGui.TextWrapped(_strategyNotice);
    }

    private void DrawRules(StrategyBook book)
    {
        var conditions = L10n.Labels(TriggersZh, TriggersEn);
        string[] areas = L10n.Labels(AreasZh, AreasEn);
        if (!PilgrimsTraverseAvailability.IsAvailable)
        {
            areas = areas[..4];
            if (_ruleDungeon == 4) { _ruleDungeon = 0; _ruleSlot = 3; }
        }
        ImGui.TextColored(Gold,L10n.Text("留空的道具按插件默认逻辑走。","Items without rules use the default logic."));
        ImGui.TextWrapped(L10n.Text("只在匹配层段生效。优先匹配更具体的迷宫和模式，再取较窄层段，同范围以后保存的为准。","Rules apply only in range. More specific area/mode wins, then narrower range, then newest."));
        ImGui.TextWrapped(L10n.Text("优先级 0 表示不自动使用，包括默认条件和溢出处理。1–9 数值越大越优先。默认条件沿用原策略并限制保留量。","Priority 0 disables automatic use, including default and overflow uses. Higher priorities (1–9) go first. Default keeps the original strategy and applies reserves."));
        ImGui.TextWrapped(L10n.Text("传送门开启后，咒印解除、全景、魔法效果解除始终不自动使用。其他条件每层触发一次，仍受道具和队伍限制。正统大漩涡保留应急条件与冷却。","Safety, Sight and Serenity are never used automatically after the passage opens. Custom triggers run once per floor, subject to item and party restrictions. EO Storms keeps its emergency limit and cooldown."));
        void Pick(string key, ref int value, string[] options)
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.Combo(key,ref value,options,options.Length);
        }
        void Number(string key,ref int value,int min,int max)
        {
            ImGui.SetNextItemWidth(-1);
            if (ImGui.InputInt(key,ref value,1,10)) value = Math.Clamp(value,min,max);
        }
        if (ImGui.BeginTable("##ruleScope",2,ImGuiTableFlags.SizingStretchSame))
        {
            try
            {
                ImGui.TableNextColumn(); ImGui.TextUnformatted(L10n.Text("探索迷宫","Dungeon"));
                int oldArea = _ruleDungeon;
                Pick("##area",ref _ruleDungeon,areas);
                if (_ruleDungeon != oldArea && StrategyBook.IsExclusive(_ruleSlot)) _ruleSlot = 3;
                ImGui.TableNextColumn(); ImGui.TextUnformatted(L10n.Text("探索模式","Mode"));
                Pick("##mode",ref _ruleMode,ModeLabels);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(L10n.Text("道具（专属道具自动限定迷宫）","Item (area-specific if marked)"));
                PickRuleItem();
                ImGui.TableNextColumn(); ImGui.TextUnformatted(L10n.Text("使用条件","Trigger"));
                Pick("##when",ref _trigger,conditions);
            } finally { ImGui.EndTable(); }
        }
        if (_ruleSlot == 9 && _ruleDungeon is 0 or 3)
            ImGui.TextWrapped(L10n.Text("形态变化会使周围的敌人变形。正统优雷卡不自动使用此道具，自定义规则也不会生效。",
                "Witching transforms nearby enemies. Automatic use is disabled in Eureka Orthos, even with a custom rule."));
        if (StrategyBook.IsStone(_ruleSlot))
            ImGui.TextWrapped(_ruleDungeon switch
            {
                2 => L10n.Text("按魔石种类保留。主动清场每层最多一次，Boss 进战后才会使用。","Keep counts are per magicite. One planned use per floor. Bosses must be engaged."),
                3 => L10n.Text("已有亚灵体在场时不重复召唤。速刷练级只在 Boss 层召唤。","No summon while a demiclone is active. Leveling reserves summons for bosses."),
                _ => L10n.Text("宿命、敏慧只在普通层传送点开启前使用。安宁生效时不重复使用。","Poisonfruit and Mazeroot require a closed passage on a normal floor. Barkbalm does not refresh while active.")
            });
        int max = _ruleDungeon is 0 or 1 ? 200 : 100;
        _ruleLast = Math.Clamp(_ruleLast,1,max);
        _ruleFirst = Math.Clamp(_ruleFirst,1,_ruleLast);
        if (ImGui.BeginTable("##ruleValues",4,ImGuiTableFlags.SizingStretchSame))
        {
            try
            {
                ImGui.TableNextColumn(); ImGui.TextUnformatted(L10n.Text("起始层","From"));
                Number("##first",ref _ruleFirst,1,max);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(L10n.Text("结束层","To"));
                Number("##last",ref _ruleLast,_ruleFirst,max);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(L10n.Text("保留 0–3","Keep 0–3"));
                Number("##keep",ref _reserve,0,3);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(L10n.Text("优先级 0–9","Priority 0–9"));
                Number("##priority",ref _priority,0,9);
            } finally { ImGui.EndTable(); }
        }
        if (ImGui.Button(L10n.Text("保存规则","Save rule")))
        {
            _ruleLast = Math.Max(_ruleFirst,_ruleLast);
            var rule = new ItemRule(_ruleDungeon,_ruleMode,_ruleFirst,_ruleLast,_ruleSlot,_reserve,(ItemTrigger)_trigger,_priority);
            book.Rules.RemoveAll(r => (r.Dungeon,r.Mode,r.First,r.Last,r.Slot) == (rule.Dungeon,rule.Mode,rule.First,rule.Last,rule.Slot));
            if (book.Rules.Count < 128) { book.Rules.Add(rule); _configuration.Save(); _strategyNotice = ""; }
            else _strategyNotice = L10n.Text("最多 128 条规则。","Limit of 128 rules.");
        }
        for (int i=0;i<book.Rules.Count;i++)
        {
            var r = book.Rules[i];
            if (!StrategyBook.Valid(r) || r.Dungeon >= areas.Length) continue;
            ImGui.Separator();
            ImGui.TextColored(Gold,$"{areas[r.Dungeon]} · {ModeLabels[r.Mode]} · {r.First}–{r.Last}");
            ImGui.TextWrapped($"{RuleItemLabel(r.Dungeon,r.Slot,L10n.English)}  /  {conditions[(int)r.Trigger]}  /  {L10n.Text("保留","Keep")} {r.Reserve}  /  P{r.Priority}");
            if (ImGui.SmallButton(L10n.Text("载入编辑","Edit")+"##load"+i))
                (_ruleDungeon,_ruleMode,_ruleFirst,_ruleLast,_ruleSlot,_reserve,_trigger,_priority)=(r.Dungeon,r.Mode,r.First,r.Last,r.Slot,r.Reserve,(int)r.Trigger,r.Priority);
            ImGui.SameLine();
            if (ImGui.SmallButton(L10n.Text("移除","Remove")+"##delete"+i)) { book.Rules.RemoveAt(i); _configuration.Save(); break; }
        }
    }

    private void DrawPresets(StrategyBook book)
    {
        var s = _configuration;
        ImGui.TextWrapped(L10n.Text("分享内容仅含两种恢复药阈值、智能开关和道具规则。导入后需手动应用。","Shares only potion thresholds, smart mode and item rules. Apply imported presets manually."));
        ImGui.TextUnformatted(L10n.Text("预设名称","Preset name"));
        ImGui.SetNextItemWidth(-12*Em);
        ImGui.InputText("##presetName",ref _presetName,96);
        ImGui.SameLine();
        bool add = ImGui.Button(L10n.Text("另存为新预设","Save as new"));
        bool import = ImGui.Button(L10n.Text("从剪贴板导入","Import clipboard"));
        if (add || import)
        {
            int before = book.Saved.Count;
            try
            {
                var text = add ? StrategyBook.Export(new(1,_presetName.Trim(),s.RecoveryPotionHpThresholdPercent,s.GenericRecoveryPotionHpThresholdPercent,book.Smart,book.Rules.ToArray())) : ImGui.GetClipboardText();
                if (!book.Import(text)) throw new FormatException();
                s.Save();
                _presetIndex = before;
                _deletePreset = false;
                _strategyNotice = L10n.Text("已保存预设。","Preset saved.");
            }
            catch
            {
                if (book.Saved.Count > before) book.Saved.RemoveAt(before);
                _strategyNotice = L10n.Text("保存失败。请检查格式、版本、重名或 40 套上限。","Check format, version, duplicate name or 40-preset limit.");
            }
        }
        if (book.Saved.Count == 0) return;
        ImGui.Spacing();
        _presetIndex = Math.Clamp(_presetIndex,0,book.Saved.Count-1);
        ImGui.SetNextItemWidth(-1);
        if (ImGui.Combo("##presets",ref _presetIndex,book.Saved.Select(p=>p.Name).ToArray(),book.Saved.Count)) _deletePreset=false;
        var preset=book.Saved[_presetIndex];
        ImGui.TextColored(Gold,$"{preset.DungeonHp}% / {preset.GeneralHp}%    ·    {(preset.Smart ? L10n.Text("智能","Smart") : L10n.Text("自定义","Custom"))}    ·    {preset.Rules.Length} {L10n.Text("条规则","rules")}");
        if (ImGui.Button(L10n.Text("应用预设","Apply")) && StrategyBook.Apply(s,preset))
        {
            s.Save();
            _strategyNotice=L10n.Text("已应用 ","Applied ")+preset.Name;
        }
        ImGui.SameLine();
        if (ImGui.Button(L10n.Text("复制分享","Copy to share")))
        {
            ImGui.SetClipboardText(StrategyBook.Export(preset));
            _strategyNotice=L10n.Text("已复制到剪贴板。","Copied.");
        }
        ImGui.SameLine();
        if (ImGui.Button(_deletePreset ? L10n.Text("确认删除","Confirm delete") : L10n.Text("删除预设","Delete")))
        {
            if (_deletePreset) { book.Saved.RemoveAt(_presetIndex); s.Save(); _deletePreset=false; }
            else _deletePreset=true;
        }
    }
}
