#nullable enable
using System;
using System.Linq;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private int _ruleDungeon, _ruleMode, _ruleFirst = 1, _ruleLast = 100, _ruleSlot = 3, _reserve, _trigger, _priority = 5;
    private int _stormMinimum, _stormInterval;
    private int _presetIndex;
    private bool _deletePreset;
    private StrategyPreset? _importedNotApplied;
    internal static string ImportedPresetReminder => L10n.Text(
        "预设已保存，当前配置未切换。需要使用时，请点击「应用预设」。",
        "Preset saved. Your settings haven't changed. Select Apply to use this preset.");
    private string _strategyNotice = "";
    private static readonly string[] AreasZh = ["全部迷宫","死者宫殿","天之御柱","正统优雷卡","朝圣交错路"];
    private static readonly string[] AreasEn = ["All areas","Palace","Heaven","Orthos","Pilgrim"];
    private static readonly string[] RuleModesZh = ["全部模式","挖宝藏","强化／陶片","宝藏发现成就","死灵术士","速刷练级","登顶速刷","组队挖宝","组队登顶","组队练级","登顶通用"];
    private static readonly string[] RuleModesEn = ["All modes","Hoard","Potsherds","Hoard achievement","Necromancer","Leveling","Summit rush","Party hoard","Party climb","Party leveling","All climbs"];
    private static readonly string[] ItemNamesZh = ["咒印解除","全景","强化攻击","强化防御","增加宝箱","减少敌人","改变敌人","解除诅咒","提高掉落","形态变化","魔法效果解除","","","感知宝藏","重生",""];
    private static readonly string[] ItemNamesEn = ["Safety","Sight","Strength","Steel","Affluence","Flight","Alteration","Purity","Fortune","Witching","Serenity","","","Intuition","Raising",""];
    // These arrays are indexed by the stored ItemTrigger value. Keep their order stable.
    private static readonly string[] TriggersZh = [
        "按插件默认时机使用","仅 Boss 层","仅战斗中（含 Boss）","普通层 · 自身仇恨怪 ≥ 3 只",
        "仅普通层","挖宝模式 · 仅普通层","禁止自动使用","传送门已开启",
        "禁止使用道具","楼层 · 失明","楼层 · 最大体力降低","楼层 · 伤害降低",
        "楼层 · 能力封印","楼层 · 禁止冲刺","楼层 · 禁止击退和吸引","楼层 · 禁止体力自然恢复",
        "天宫 · 禁用魔石","U 宫 · 禁用亚灵复制体","妖宫 · 禁用魔香（杜松香）","楼层 · 妖雾弥漫","自定义组合条件","普通层 · 满仓时使用","金箱溢出时使用"
    ];
    private static readonly string[] TriggersEn = [
        "Use default timing","Boss floors only","While you are in combat","Normal floor · 3+ enemies on you",
        "Normal floors only","Hoard · normal floors only","Never use automatically","Passage is open",
        "Floor · item penalty","Floor · blindness","Floor · lower max HP","Floor · reduced damage dealt",
        "Floor · ability penalty","Floor · no sprint","Floor · no knockback or draw-in","Floor · no natural HP regen",
        "HoH · no magicite","EO · no demiclones","PT · no incense","Floor · gloom","Custom combination","Normal floor · inventory full","Gold coffer overflow"
    ];

    internal static string RuleTriggerHint(ItemTrigger trigger) => trigger switch
    {
        ItemTrigger.GoldOverflow => L10n.Text("普通层已持有 3 个，金箱又开出同一件时，使用 1 个再取回。攻防强化和妖宫加速可刷新已有增益。开门后仍可触发，同层不同箱独立判断。遵守保留量、库存条件和互斥组。",
            "On normal floors, spend one when a gold coffer offers a fourth Strength, Steel or PT Haste. Refreshes an active buff. Each coffer counts separately, even after the passage opens. Reserves, filters and groups still apply."),
        ItemTrigger.AtCapacity => L10n.Text("仅在普通层、传送点未开时。魔陶器本身有 3 个，或魔石、亚灵体、魔香共享槽共 3 个。仍遵守单品保留量和互斥组。可用于攻防、重生、弱化、石化、缓速、大漩涡、加速及三类共享道具。",
            "Before the passage opens on normal floors, use a pomander at 3 or a special item when all three shared slots are filled. Individual reserves and groups still apply."),
        ItemTrigger.Combination => L10n.Text("选择同一普通层的多个效果。排除项优先，只跳过命中排除条件的这条规则。",
            "Match several effects on a normal floor. An exclusion skips this rule only."),
        ItemTrigger.Default => L10n.Text("沿用插件原来的使用时机，只额外限制保留数量。提高优先级不会让它提前使用。",
            "Keep the original timing and apply your reserve. A higher priority will not make this item fire sooner."),
        ItemTrigger.Boss => L10n.Text("按楼层判断，开战前也可能使用。需要等进战的道具仍会等，比如天宫魔石。",
            "Checks the floor, so use can start before the pull. Items such as HoH magicite still require combat."),
        ItemTrigger.Combat => L10n.Text("普通层和 Boss 层都适用。只有角色处于战斗中才会尝试使用。",
            "Try only while your character is in combat, on either normal or boss floors."),
        ItemTrigger.Emergency => L10n.Text("只统计正在与你交战、仍可选中的活怪。路过的怪和只打队友的怪不计入。",
            "Count living, targetable enemies fighting you and on your enmity list. Nearby enemies and those fighting only teammates do not count."),
        ItemTrigger.Floor => L10n.Text("普通层有机会就会尝试使用，无需进战。Boss 层和终局房不触发。",
            "Try as soon as possible on a normal floor, even outside combat. Excludes bosses and final rooms."),
        ItemTrigger.Hoard => L10n.Text("单人挖宝和组队挖宝的普通层均可触发，无需先发现宝藏。宝藏发现成就模式不触发。",
            "Solo and party hoard runs on normal floors. No treasure discovery required. Excludes hoard achievements."),
        ItemTrigger.Never => L10n.Text("停用这条规则。要完全禁止该道具自动使用，请确认该范围内没有其他启用的规则。手动使用不受影响。",
            "Disable this rule. To disable automatic use for this item, leave no other enabled rule in scope. Manual use is unaffected."),
        ItemTrigger.PassageOpen => L10n.Text("传送门一开启就满足条件，无需走进传送圈。咒印解除、全景和魔法效果解除开门后禁用。",
            "The passage only needs to be open. You need not stand in it. Safety, Sight and Serenity are blocked after opening."),
        ItemTrigger.ItemPenalty => L10n.Text("检查楼层效果「禁止使用道具」。即使同时有能力封印或妖雾，只要本层有这项限制就满足条件。",
            "Matches a floor with Item Penalty, including when Ability Penalty or Gloom is also present."),
        ItemTrigger.Blind => L10n.Text("本层全队命中率降低时触发。怪物技能造成的短暂失明不计入。",
            "Requires floor-wide reduced accuracy. Temporary blindness from enemies does not count."),
        ItemTrigger.HpPenalty => L10n.Text("本层降低全队体力上限时触发。受伤掉血不会触发。",
            "Requires reduced maximum HP for the party. Taking damage does not trigger this."),
        ItemTrigger.DamagePenalty => L10n.Text("本层降低全队造成的伤害时触发。敌人受到的伤害降低属于妖雾效果。",
            "Requires reduced damage dealt by the party. Enemy damage resistance is part of Gloom."),
        ItemTrigger.AbilityPenalty => L10n.Text("本层禁止全队使用能力类技能时触发。短暂沉默或陷阱封印不计入。",
            "Requires a floor-wide ability lock. Temporary silence or traps do not count."),
        ItemTrigger.SprintPenalty => L10n.Text("只看本层是否禁止冲刺，冲刺技能的冷却时间不影响判断。",
            "Requires a floor-wide sprint ban. Sprint being on cooldown does not count."),
        ItemTrigger.KnockbackPenalty => L10n.Text("对应进层提示「身体变得沉重」。本层敌我双方都不会被击退或吸引。",
            "The floor prevents knockback and draw-in for both players and enemies."),
        ItemTrigger.RegenPenalty => L10n.Text("本层无法自然回血时触发。能否使用恢复药取决于是否还有「禁止使用道具」效果。",
            "The floor stops natural HP recovery. This is separate from the item penalty."),
        ItemTrigger.MagicitePenalty => L10n.Text("只看本层是否禁用魔石，魔石库存不影响判断。",
            "Requires a HoH floor that seals magicite. Having none does not count."),
        ItemTrigger.DemiclonePenalty => L10n.Text("U 宫本层禁止召唤亚灵复制体时触发。已有亚灵体在场不会触发此条件。",
            "Requires an EO floor that seals demiclones. An active demiclone alone does not count."),
        ItemTrigger.IncensePenalty => L10n.Text("只看本层是否禁用杜松香，魔香库存不影响判断。",
            "Requires a PT floor that seals incense. Having none does not count."),
        ItemTrigger.Gloom => L10n.Text("本层妖雾强化所有敌人时触发。单只怪物的强化效果不计入。",
            "Requires Gloom empowering enemies on this floor. An individual enemy buff does not count."),
        _ => string.Empty
    };

    internal static string RuleConflict(ItemTrigger trigger, int area, int mode, int slot)
    {
        if (trigger == ItemTrigger.GoldOverflow && !StrategyBook.GoldBuff(area,slot))
            return L10n.Text("金箱溢出续时仅支持强化攻击、强化防御和妖宫加速。","Gold overflow supports Strength, Steel and Pilgrim’s Haste only.");
        if (trigger == ItemTrigger.GoldOverflow && mode is 2 or 3)
            return L10n.Text("强化／陶片和宝藏发现成就模式不自动使用攻防增益。","This mode does not use combat buffs automatically.");
        if (trigger == ItemTrigger.AtCapacity && !StrategyBook.CapacitySupported(area,slot))
            return L10n.Text("这件道具不支持满仓触发。专属道具请先指定地宫。","This item cannot trigger at capacity. Choose its dungeon first.");
        if (trigger == ItemTrigger.PassageOpen && slot is 0 or 1 or 10)
            return L10n.Text("此道具在开门后禁用，选这个条件不会自动使用。","This item is blocked after the passage opens, so this rule will not fire.");
        if (trigger == ItemTrigger.Hoard && mode is not (0 or 1 or 7))
            return L10n.Text("当前模式不含挖宝。请选择挖宝藏、组队挖宝或全部模式。","Choose Hoard, Party hoard or All modes for this trigger.");
        if (trigger == ItemTrigger.ItemPenalty && slot != 10 && !StrategyBook.IsStone(slot))
            return L10n.Text("本层禁止使用道具时，插件无法自动使用这件道具。要解除这项限制，请选「魔法效果解除」。","This item cannot be used automatically under item penalty. Choose Serenity to remove it.");
        int required = trigger switch { ItemTrigger.MagicitePenalty => 2, ItemTrigger.DemiclonePenalty => 3,
            ItemTrigger.IncensePenalty => 4, _ => 0 };
        if (required != 0 && area != 0 && area != required)
            return L10n.Text("所选迷宫不会出现这项限制，请检查迷宫和使用条件。","This penalty does not occur in the selected dungeon.");
        if (required != 0 && StrategyBook.IsStone(slot))
            return L10n.Text("本层正好禁用这类道具，选这个条件无法使用它。","The floor seals this very item type. It cannot be used with this trigger.");
        return string.Empty;
    }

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

    private int _stockSlot=-1, _stockMin=1, _stockMax=3, _useGroup;
    private static string StockName(int area, int slot) => slot != StrategyBook.StoneBase
        ? RuleItemLabel(area,slot,L10n.English) : area switch
        {
            2 => L10n.Text("魔石总数","All magicite"),
            3 => L10n.Text("亚灵体总数","All demiclones"),
            _ => L10n.Text("魔香总数","All incense")
        };

    private StockGate? DrawStockGate()
    {
        if (_stockSlot == _ruleSlot || !StockGate.ValidReference(_ruleDungeon,_stockSlot)) _stockSlot=-1;
        bool enabled=_stockSlot>=0;
        if (ImGui.Checkbox(L10n.Text("附加其他道具的库存条件","Require another item's stock"), ref enabled))
        {
            _stockSlot = enabled ? (_ruleSlot==0 ? 1 : 0) : -1;
            _stockMin=1; _stockMax=3;
        }
        if (enabled)
        {
            ImGui.TextWrapped(L10n.Text("只看本宫实际库存，包含保留份数。0–0 表示没有，1–3 表示持有。","Counts include reserves. Use 0–0 for none or 1–3 for any."));
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##stockGate",StockName(_ruleDungeon,_stockSlot)))
            {
                try
                {
                    for (int slot=0;slot<=104;++slot)
                        if (slot!=_ruleSlot && StockGate.ValidReference(_ruleDungeon,slot) &&
                            ImGui.Selectable(StockName(_ruleDungeon,slot),slot==_stockSlot)) _stockSlot=slot;
                } finally { ImGui.EndCombo(); }
            }
            ImGui.SetNextItemWidth(Em*8);
            if (ImGui.InputInt(L10n.Text("最少##gate","Min##gate"),ref _stockMin,1,1)) _stockMin=Math.Clamp(_stockMin,0,3);
            ImGui.SameLine();
            _stockMax=Math.Clamp(_stockMax,_stockMin,3);
            ImGui.SetNextItemWidth(Em*8);
            if (ImGui.InputInt(L10n.Text("最多##gate","Max##gate"),ref _stockMax,1,1)) _stockMax=Math.Clamp(_stockMax,_stockMin,3);
            if (_stockMin==0 && _stockMax==3)
                ImGui.TextWrapped(L10n.Text("0–3 不限制库存，请关闭此条件或缩小范围。","0–3 has no effect. Narrow the range or disable the filter."));
        }
        ImGui.SetNextItemWidth(Em*8);
        if (ImGui.InputInt(L10n.Text("同层互斥组（0 关闭）","Per-floor group (0 off)"),ref _useGroup,1,1))
            _useGroup=Math.Clamp(_useGroup,0,9);
        ImGui.SameLine();
        DrawHelpMarker(L10n.Text("1–9 任选一组。同组任一道具确认使用后，本层不再自动用同组道具。失败仍可用其他道具。","Use groups 1–9. A confirmed use blocks its group until the next floor. Failed uses leave alternatives available."));
        return enabled ? new StockGate(_stockSlot,_stockMin,_stockMax) : null;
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
                    if (_ruleSlot != slot || (d != 0 && _ruleDungeon != d))
                    {
                        _linkedSlot=0;
                        _stormMinimum=_stormInterval=0;
                    }
                    _ruleSlot = slot;
                    if (d != 0 && d != _ruleDungeon) { _ruleDungeon = d; _stockSlot=-1; }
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

    private string? _focusGroup;
    private ItemRule? _pendingRemoval;
    private bool StrategyHeader(string zh,string en)
    {
        string caption=L10n.Text(zh,en);
        if (_focusGroup==zh)
        {
            ImGui.SetNextItemOpen(true,ImGuiCond.Always);
            _focusGroup=null;
        }
        bool found=Highlight(caption);
        if (found) ImGui.PushStyleColor(ImGuiCol.Header,Block ? Rgb(0xa2bf8d) : Wild ? Rgb(0x594333) : Rgb(0x704f2b));
        try { return ImGui.CollapsingHeader(caption); }
        finally { if (found) ImGui.PopStyleColor(); }
    }

    private void DrawStrategySettings(bool overviewOnly=false)
    {
        var book = _configuration.Strategies;
        Section(L10n.Text("探索策略", "Run strategy"));
        bool smart = book.Smart;
        if (ImGui.Checkbox(L10n.Text("智能魔陶器管理","Smart pomanders"),ref smart))
        {
            book.Smart = smart;
            _strategyNotice = "";
            _configuration.Save();
        }
        InlineIfFits(Em*11);
        ImGui.TextColored(Gold, smart ? L10n.Text("自动决策","Automatic") : L10n.Text($"自定义 · {book.Rules.Count} 条",$"Custom · {book.Rules.Count} rules"));
        if (!smart) ImGui.TextWrapped(L10n.Text("默认预设已有不错的成功率，但未必适合每种打法。推荐按自己的喜好调整，也可以在「预设管理与分享」中选用内置趣味预设。",
            "Default settings work well for many runs. Tune them to your playstyle or try the built-in styles in Manage and share presets."));
        if (smart)
        {
            ImGui.TextWrapped(L10n.Text("按模式、楼层和威胁分配道具。登顶时保留关键资源，时间紧张时优先用富余道具。","Uses floor, mode and threats to manage items. Keeps key resources for climbs and uses spares when time runs low."));
            bool party = _configuration.SmartProtectPartyFromRanged;
            if (ImGui.Checkbox(L10n.Text("队长同时关注攻击队友的远程怪","Leader also checks ranged enemies targeting teammates"),ref party))
            {
                _configuration.SmartProtectPartyFromRanged=party;
                _configuration.Save();
            }
        }
        if (ImGui.CollapsingHeader(L10n.Text("最近道具决策##ddhItemLog","Recent item decisions##ddhItemLog")))
            DrawItemDecisions();
        if (overviewOnly) return;
        if (!smart && StrategyHeader("预设管理与分享","Manage and share presets")) DrawPresets(book);
        if (_strategyNotice.Length != 0) ImGui.TextWrapped(_strategyNotice);
        if (!smart && StrategyHeader("魔陶器与专属道具规则","Pomander and special item rules")) DrawRules(book);
        if (smart && Highlight(L10n.Text("魔陶器与专属道具规则","Pomander and special item rules")))
        {
            _focusGroup=null;
            WrapColor(WarningText,L10n.Text("关闭「智能魔陶器管理」后可编辑规则。","Turn off Smart pomanders to edit rules."));
        }
        if (StrategyHeader("怪物名单","Enemy lists"))
        {
            DrawMonsterLists(book);
        }
    }

    private void DrawMonsterLists(StrategyBook book)
    {
            ImGui.TextWrapped(L10n.Text("填完整怪名或名称 ID，逗号分隔。黑名单优先，其次白名单，再按内置避战。白名单解除避战，不强制优先攻击。","Exact names or name IDs, comma-separated. Avoid overrides Allow, then built-in rules. Allow only removes avoidance."));
            ImGui.TextWrapped(L10n.Text("已交战的怪照常处理。传送开启后不为过层拉怪。未开门且巡房用尽后先找非黑名单怪，确无选择才打最近的避战怪。","Defend against engaged foes. No quota pulls after passage opens. When search is exhausted, try allowed enemies first, then the nearest avoided foe."));
            string allow = book.Allow, avoid = book.Avoid;
            float labelEnd=ImGui.GetCursorPosX()+Em*5;
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(SuccessText,L10n.Text("白名单","Allow"));
            ImGui.SameLine(labelEnd);
            ImGui.SetNextItemWidth(-1);
            if (ImGui.InputText("##allowList",ref allow,1600)) { book.Allow = allow; _configuration.Save(); }
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(ErrorText,L10n.Text("黑名单","Avoid"));
            ImGui.SameLine(labelEnd);
            ImGui.SetNextItemWidth(-1);
            if (ImGui.InputText("##avoidList",ref avoid,1600)) { book.Avoid = avoid; _configuration.Save(); }
    }

    internal static string ItemUseDetail(string reason) => reason switch
    {
        "smart crowded jump" => L10n.Text("危险楼层且附近有多只远程怪，优先开门","Dangerous floor with multiple ranged enemies: opening passage"),
        "smart time pressure" => L10n.Text("本组时间紧张，优先开门","Short on time: opening passage"),
        "smart poisonfruit" => L10n.Text("多怪应急或末段清场","Emergency or late floor clear"),
        "smart petrification" or "smart floor clear" => L10n.Text("本层清场","Floor clear"),
        "smart magicite seal" => L10n.Text("持有魔石，解除魔石封印","Unseal stocked magicite"),
        "smart boss magicite" => L10n.Text("90 层首领已进战","Floor 90 boss engaged"),
        "smart low hp" => L10n.Text("血量偏低，暂时无药可用","Low HP without a ready potion"),
        "ranged pre-pull" or "ranged aggro" => L10n.Text("远程威胁，优先解封","Ranged threat: remove item penalty"),
        "smart item penalty" or "hoard-discovery serenity" => L10n.Text("解除道具封印","Remove item penalty"),
        "smart floor hazard" or "auto serenity" => L10n.Text("解除楼层负面效果","Remove floor penalties"),
        "smart surplus demiclone" or "smart strength" or "smart steel" or "smart haste" =>
            L10n.Text("使用保留量以外的库存","Use surplus stock"),
        "smart raising" or "boss raising" or "auto raising" => L10n.Text("补充重生","Apply Raising"),
        "smart purity" or "auto purity" or "combat purity during chest relief" => L10n.Text("解除诅咒","Remove Pox"),
        "EO storms (3+ aggroed mobs)" => L10n.Text("至少 3 只仇恨怪","At least three enemies engaged"),
        "custom strategy" => L10n.Text("命中自定义规则","Custom rule matched"),
        "gold overcap refresh" => L10n.Text("金箱开出第 4 个，刷新已有增益","Fourth item in gold coffer · refresh active buff"),
        "gold overcap buff" => L10n.Text("金箱开出第 4 个，使用一份腾位","Fourth item in gold coffer · use one spare"),
        _ when reason.Contains("capacity") => L10n.Text("库存已满，使用一份腾位","Inventory full · use one spare"),
            _ when reason.Contains("overcap") => L10n.Text("宝箱溢出，腾出库存","Make space for coffer loot"),
        _ when reason.Contains("boss") => L10n.Text("首领战准备或补给","Boss preparation or refresh"),
        _ when reason.Contains("intuition") => L10n.Text("检查本层宝藏","Check for a hoard"),
        _ => L10n.Text("按当前探索模式使用","Mode-based use")
    };

    private static string ItemReasonText(ItemReason reason) => reason switch
            {
                ItemReason.Sent => L10n.Text("已请求使用","Requested"),
                ItemReason.Reserve => L10n.Text("保留库存","Reserved"),
                ItemReason.Conditions => L10n.Text("条件未满足或本层已用","Condition not met or already used"),
                ItemReason.ClosedGroup => L10n.Text("同组已用","Group used"),
                ItemReason.NoThreat => L10n.Text("未达到解除条件","No cleanse needed"),
                ItemReason.NoStock => L10n.Text("库存不足","No stock"),
                ItemReason.Passage => L10n.Text("传送点已开","Passage open"),
                ItemReason.ReArm => L10n.Text("复活后重新检查","Rechecking after revival"),
                ItemReason.NoConfirmation => L10n.Text("使用未确认","Use unconfirmed"),
                _ => L10n.Text("受使用限制","Restricted")
            };

    internal static string ItemDecisionLine(ItemDecision d, SmartItemPolicy p, FarmingPlan plan,
        bool smart, ItemRule? rule, long delayMs)
    {
        if (d.Dungeon is < 1 or > 4 || !StrategyBook.ValidSlot((int)d.Dungeon,d.Slot)) return d.Reason.ToString();
        var mode=StrategyBook.ModeKey(plan.Mode,plan.FixedParty.Enabled,plan.SummitRush);
        string area=L10n.Labels(AreasZh,AreasEn)[(int)d.Dungeon];
        string item=RuleItemLabel((int)d.Dungeon,d.Slot,L10n.English);
        string source=smart ? L10n.Text("智能","Smart") : L10n.Text("自定义","Custom");
        var parts=new System.Collections.Generic.List<string>
        {
            $"{area} F{d.Floor} · {ModeLabels[mode]} · {source}",
            $"{item} · {ItemReasonText(d.Reason)}"
        };
        if (d.Reason==ItemReason.Sent) parts.Add(ItemUseDetail(d.Detail));
        if (d.Reason==ItemReason.NoThreat)
        {
            if (p.Effects.Ban is 5 or 6 or 7)
                parts.Add(L10n.Text("专属道具余量或威胁未达到解封标准","No spare special item or insufficient threat"));
            else if (p.Effects.Status is 4 or 6)
                parts.Add(L10n.Text("保留本层增益","Preserve floor buff"));
            else parts.Add(L10n.Text("当前风险较低，节省解除","Low risk, saving Serenity"));
        }
        if (d.Reason==ItemReason.Reserve && smart && p.Climb && d.Keep>0)
            parts.Add(L10n.Text("为后续楼层或首领保留","Saved for later floors or bosses"));
        if (d.Stock>=0) parts.Add(L10n.Text($"库存 {d.Stock}，保留 {d.Keep}",$"Stock {d.Stock}, keep {d.Keep}"));
        if (p.Effects.Active()!=0) parts.Add(SelectedEffects(p.Effects.Active()));
        if (smart || rule?.Threat!=null)
        {
            if (!p.Boss && !plan.ReusesSave)
                parts.Add(L10n.Text($"25 米内远程怪 {d.Nearby} 只",$"Ranged enemies within 25y: {d.Nearby}"));
            if (p.Threat.Pull) parts.Add(L10n.Text("即将拉远程怪","About to pull ranged enemy"));
            if (p.Threat.Engaged) parts.Add(L10n.Text("远程怪已交战","Engaged ranged enemy"));
            if (p.PartyThreat) parts.Add(L10n.Text("队友正被远程怪攻击","Ranged threat to teammate"));
        }
        if (rule?.Situation == RunGate.Hp60) parts.Add(L10n.Text($"血量 {p.HpPercent}%",$"HP {p.HpPercent}%"));
        if ((smart || rule?.Situation==RunGate.Critical) && p.HpPercent<=45)
            parts.Add(L10n.Text($"血量 {p.HpPercent}%，",$"HP {p.HpPercent}%, ")+
                (p.RecoveryReady ? L10n.Text("恢复药可用","Potion ready") : L10n.Text("暂无可用恢复药","No ready potion")));
        if (p.SecondsLeft>0)
            parts.Add(L10n.Text($"本组剩余 {p.SecondsLeft} 秒，估算需 {p.BudgetSeconds} 秒",
                $"Set: {p.SecondsLeft}s left, estimated {p.BudgetSeconds}s needed"));
        if (rule!=null && !ReferenceEquals(rule,StrategyBook.Blocked))
        {
            string condition=rule.Combination!=null ? CombinationSummary(rule.Combination) :
                L10n.Labels(TriggersZh,TriggersEn)[(int)rule.Trigger];
            parts.Add($"F{rule.First}–{rule.Last} · {condition} · {RulePriorityLabel(rule.Priority)}");
            if (rule.Situation != RunGate.None) parts.Add(SituationLabels[(int)rule.Situation]);
            if (rule.Stock is { } gate) parts.Add($"{StockName(rule.Dungeon,gate.Slot)} {gate.Min}–{gate.Max}");
            if (rule.Threat != null) parts.Add(RangedFilterSummary(rule.Threat));
            if (rule.UseGroup>0) parts.Add(L10n.Text($"互斥组 {rule.UseGroup}",$"Group {rule.UseGroup}"));
        }
        if (delayMs>0) parts.Add(L10n.Text($"使用间隔剩余 {delayMs/1000f:F1} 秒",$"Cooldown {delayMs/1000f:F1}s"));
        return string.Join(" | ",parts);
    }

    internal static string ItemConfirmationLine(uint area, int floor, int slot, int before, int after)
    {
        if (area is <1 or >4 || !StrategyBook.ValidSlot((int)area,slot)) return $"F{floor} #{slot}";
        string item=RuleItemLabel((int)area,slot,L10n.English);
        return $"F{floor} · {item} · "+L10n.Text("已确认使用","Confirmed")+
            (after<0 ? "" : L10n.Text($" · 库存 {before} → {after}",$" · Stock {before} → {after}"));
    }

    private void DrawItemDecisions()
    {
        var history = _ddHost?.Context?.RecentItemDecisions;
        if (history is not { Length:>0 })
        {
            ImGui.TextDisabled(L10n.Text("探索时在此查看使用或保留原因。","Reasons appear here during a run."));
            return;
        }
        long now = Environment.TickCount64;
        long cooldown = history.Max(e=>e.ReadyAt)-now;
        if (cooldown>0)
            ImGui.TextColored(WarningText,L10n.Text($"道具使用间隔剩余 {cooldown/1000f:F1} 秒",$"Item cooldown: {cooldown/1000f:F1}s"));
        foreach (var e in history)
        {
            if (e.Dungeon is <1 or >4 || !StrategyBook.ValidSlot((int)e.Dungeon,e.Slot)) continue;
            string title=RuleItemLabel((int)e.Dungeon,e.Slot,L10n.English);
            string why=ItemReasonText(e.Reason);
            ImGui.Separator();
            ImGui.TextColored(e.Reason==ItemReason.Sent ? SuccessText : Gold,$"F{e.Floor}  {title} · {why}");
            string line=L10n.Text($"库存 {e.Stock}  ·  保留 {e.Keep}  ·  附近远程 {e.Nearby}",
                $"Stock {e.Stock}  ·  Keep {e.Keep}  ·  Nearby ranged {e.Nearby}");
            if (e.Reason==ItemReason.Sent) line+="  ·  "+ItemUseDetail(e.Detail);
            if (e.SecondsLeft>0 && e.SecondsLeft<=e.BudgetSeconds)
                line+=L10n.Text($"  ·  时间紧张（剩余 {e.SecondsLeft/60} 分 {e.SecondsLeft%60} 秒）",
                    $"  ·  Low time ({e.SecondsLeft/60}m {e.SecondsLeft%60}s left)");
            if (e.Trigger is { } trigger && Enum.IsDefined(trigger))
                line+="  ·  "+L10n.Labels(TriggersZh,TriggersEn)[(int)trigger]+" / "+RulePriorityLabel(e.Priority);
            if (e.Group>0) line+=L10n.Text($"  ·  互斥组 {e.Group}",$"  ·  Group {e.Group}");
            ImGui.TextWrapped(line);
        }
    }

    private string _filterRules = "", _filterPreview = "";

    internal static bool GuideRuleMatches(ItemRule rule,string query,string[] areas,string[] triggers)
    {
        if (string.IsNullOrWhiteSpace(query))return true;
        if(int.TryParse(query,out int floor))return floor>=rule.First && floor<=rule.Last;
        return areas[rule.Dungeon].Contains(query,StringComparison.OrdinalIgnoreCase) ||
            ModeLabels[rule.Mode].Contains(query,StringComparison.OrdinalIgnoreCase) ||
            triggers[(int)rule.Trigger].Contains(query,StringComparison.OrdinalIgnoreCase) ||
            RuleItemLabel(rule.Dungeon,rule.Slot,L10n.English).Contains(query,StringComparison.OrdinalIgnoreCase);
    }

    private static void FilterRules(string id,ref string value)
    {
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint(id,L10n.Text("按道具、地宫、模式、使用条件或楼层号筛选","Filter by item, area, mode, trigger or floor"),ref value,80);
    }

    private void DrawRules(StrategyBook book)
    {
        var conditions = L10n.Labels(TriggersZh, TriggersEn);
        string[] areas = L10n.Labels(AreasZh, AreasEn);
        if (!PilgrimsTraverseAvailability.IsAvailable)
        {
            areas = areas[..4];
            if (_ruleDungeon == 4)
            {
                // A hidden area must not silently turn an edited rule into an all-area rule.
                WrapColor(WarningText,PtUnavailable);
                if (!ImGui.SmallButton(L10n.Text("放弃当前草稿，编辑其他迷宫","Discard draft and edit another area")))return;
                _editingRule=null;
                _ruleDungeon=0;_ruleSlot=3;_trigger=0;_linkedSlot=0;_stockSlot=-1;_ruleNotice="";
            }
            if (book.Rules.Exists(r=>r.Dungeon==4))
                WrapColor(MutedText,L10n.Text("已保留朝圣交错路规则，当前仅显示可用迷宫。","Pilgrim’s Traverse rules are kept. Only available areas are shown."));
        }
        WrapColor(Gold,L10n.Text("留空的道具按插件默认逻辑走。","Items without rules use the default logic."));
        if (ImGui.TreeNodeEx(L10n.Text("如何匹配多条规则","How rules are matched"),ImGuiTreeNodeFlags.NoTreePushOnOpen))
        {
            ImGui.TextWrapped(L10n.Text("登顶模式的默认攻防时机以 Boss 和溢出为主。如需主动消耗富余库存，可选「仅战斗中」并设置保留量。","Default climb buffs focus on bosses and overflow. Choose combat and set a reserve to spend extras during fights."));
            ImGui.TextWrapped(L10n.Text("同一道具可添加多条规则。先匹配迷宫、模式和层段最具体的一组，再按优先级选一条。条件都不满足时不使用，除非另设了默认时机。",
                "Add multiple rules per item. In the most specific scope, the highest eligible priority wins. No match means no use unless you add a default timing rule."));
            ImGui.TextWrapped(L10n.Text("同一道具通常每层最多触发一次。库存不足时保留，不改用低优先级规则。道具和队伍限制始终生效。",
                "Normally once per item per floor. Reserves never fall through to a lower priority. Item and party limits still apply."));
        }
        bool tight=ImGui.GetContentRegionAvail().X < Em*(L10n.English?35:31);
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
        if (ImGui.BeginTable("##ruleScope",tight?1:2,ImGuiTableFlags.SizingStretchSame))
        {
            try
            {
                ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding(); ImGui.TextUnformatted(L10n.Text("探索迷宫","Dungeon"));
                int oldArea = _ruleDungeon;
                Pick("##area",ref _ruleDungeon,areas);
                if (_ruleDungeon != oldArea) _stockSlot=-1;
                if (_ruleDungeon != oldArea && StrategyBook.IsExclusive(_ruleSlot)) { _ruleSlot = 3; _linkedSlot=0; }
                ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding(); ImGui.TextUnformatted(L10n.Text("探索模式","Mode"));
                Pick("##mode",ref _ruleMode,ModeLabels);
                ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding(); ImGui.TextUnformatted(L10n.Text("道具（专属道具自动限定迷宫）","Item (area-specific if marked)"));
                PickRuleItem();
                ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding(); ImGui.TextUnformatted(L10n.Text("使用条件","Trigger"));
                ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##when", conditions[_trigger], ImGuiComboFlags.HeightLarge))
                {
                    try
                    {
                        for (int i=0; i<conditions.Length; i++)
                        {
                            if (i is (int)ItemTrigger.ItemPenalty or (int)ItemTrigger.Combination) ImGui.Separator();
                            bool selected = i==_trigger;
                            if (ImGui.Selectable(conditions[i],selected)) _trigger=i;
                            if (selected) ImGui.SetItemDefaultFocus();
                            if (ImGui.IsItemHovered())
                            {
                                ImGui.BeginTooltip();
                                ImGui.PushTextWrapPos(Em * 26);
                                try { ImGui.TextUnformatted(RuleTriggerHint((ItemTrigger)i)); }
                                finally { ImGui.PopTextWrapPos(); ImGui.EndTooltip(); }
                            }
                        }
                    }
                    finally { ImGui.EndCombo(); }
                }
            } finally { ImGui.EndTable(); }
        }
        if(_ruleMode==StrategyBook.AllClimbs)
            WrapColor(MutedText,L10n.Text("登顶通用覆盖死灵术士、登顶速刷及两种组队登顶。指定单一模式的同地宫规则优先。",
                "All climbs covers solo and party climbs and rushes. A specific mode in this dungeon takes precedence."));
        var trigger = (ItemTrigger)_trigger;
        ImGui.TextWrapped(RuleTriggerHint(trigger));
        var combination = trigger == ItemTrigger.Combination ? DrawCombination() : null;
        string conflict = RuleConflict(trigger,_ruleDungeon,_ruleMode,_ruleSlot);
        if (conflict.Length != 0) WrapColor(WarningText,conflict);
        StormsGate? storms = null;
        if (_ruleSlot == 12 && _ruleDungeon == 3 && trigger != ItemTrigger.Never)
        {
            if (trigger == ItemTrigger.Default)
                ImGui.TextWrapped(L10n.Text("默认时机为普通层至少 3 只自身仇恨怪，间隔 30 秒。选择其他条件可自行设置。",
                    "Default timing requires 3+ enemies on you on a normal floor, 30s apart. Choose another trigger to customize."));
            else
            {
                if (ImGui.BeginTable("##eoStorms",tight ? 1 : 2,ImGuiTableFlags.SizingStretchSame))
                {
                    try
                    {
                        ImGui.TableNextColumn();
                        ImGui.TextWrapped(L10n.Text("附加最低仇恨怪数","Min. enemies on you"));
                        if(trigger==ItemTrigger.AtCapacity) _stormMinimum=Math.Max(1,_stormMinimum);
                        Number("##stormAggro",ref _stormMinimum,trigger==ItemTrigger.AtCapacity?1:0,32);
                        ImGui.TableNextColumn();
                        ImGui.TextWrapped(L10n.Text("使用间隔（秒）","Interval (seconds)"));
                        Number("##stormInterval",ref _stormInterval,0,3600);
                    }
                    finally { ImGui.EndTable(); }
                }
                ImGui.TextWrapped(L10n.Text("0 表示不加限制。按上方条件和保留量使用，可能连续消耗。单怪也想用，可选「战斗中」并填 1。",
                    "Zero adds no limit. Repeated use is possible down to your reserve. To allow a single enemy, choose combat and set the minimum to 1."));
                if (trigger == ItemTrigger.Emergency)
                    WrapColor(Gold,L10n.Text("当前使用条件本身要求至少 3 只。要降低门槛，请改选「战斗中」或「普通层」。",
                        "The selected trigger itself requires 3 enemies. Choose combat or normal floors to lower that requirement."));
                if (_stormMinimum != 0 || _stormInterval != 0)
                    storms = new StormsGate(_stormMinimum,_stormInterval);
            }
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
        if (ImGui.BeginTable("##ruleValues",tight?2:4,ImGuiTableFlags.SizingStretchSame))
        {
            try
            {
                ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding(); ImGui.TextUnformatted(L10n.Text("起始层","From"));
                Number("##first",ref _ruleFirst,1,max);
                ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding(); ImGui.TextUnformatted(L10n.Text("结束层","To"));
                Number("##last",ref _ruleLast,_ruleFirst,max);
                ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding(); ImGui.TextUnformatted(L10n.Text("保留 0–3","Keep 0–3"));
                ImGui.SameLine();
                DrawHelpMarker(L10n.Text("库存必须多于保留量才会用。保留 1 个时，剩 2 个可以用，剩 1 个就停。","Stock must exceed the reserve. Keep 1 allows use at 2 and stops at 1."));
                Number("##keep",ref _reserve,0,3);
                ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding(); ImGui.TextUnformatted(L10n.Text("优先级","Priority"));
                ImGui.SameLine();
                DrawHelpMarker(L10n.Text("紧急 > 高优先 > 普通 > 低优先。旧规则按原数字排序，数字相同先用列表靠前的。禁止使用只停用当前这条。","Urgent > High > Normal > Low. Exact legacy values are kept. Ties use list order. Disabled skips this rule."));
                PickRulePriority();
            } finally { ImGui.EndTable(); }
        }
        var linked = StrategyBook.IsStone(_ruleSlot) ? DrawLinkedReserve() : null;
        ImGui.TextUnformatted(L10n.Text("附加实况条件","Additional run condition"));
        ImGui.SameLine();
        DrawHelpMarker(L10n.Text("时间余量 = 本组剩余时间减去预计用时，普通层按 150 秒、首领层 240 秒、终局房 45 秒估算。读不到计时时不触发时间条件。血量条件取本人，恢复药只检查已开启的自动用药。","Time margin is the duty timer minus 150s per normal floor, 240s per boss and 45s for the result room. Time conditions require a valid timer. HP and enabled auto-potions are your own."));
        Pick("##situation",ref _situation,SituationLabels);
        var stock = DrawStockGate();
        var threat = DrawRangedFilter(trigger);
        if (_priority == 0 || trigger == ItemTrigger.Never)
            ImGui.TextColored(Gold,L10n.Text("此条已停用。其他匹配的规则仍可生效。","This rule is disabled. Other matching rules can still apply."));
        _ruleLast = Math.Max(_ruleFirst,_ruleLast);
        var draft = new ItemRule(_ruleDungeon,_ruleMode,_ruleFirst,_ruleLast,_ruleSlot,_reserve,trigger,_priority)
            { Combination=combination, WhenOwned=linked, Threat=threat, Stock=stock, UseGroup=_useGroup, Situation=(RunGate)_situation, Storms=storms };
        bool editing=_editingRule != null;
        ImGui.BeginDisabled(!StrategyBook.Valid(draft));
        try
        {
            if (ImGui.Button(editing ? L10n.Text("保存修改","Save changes") : L10n.Text("新增规则","Add rule")))
                SaveRuleDraft(book,draft,editing);
            if (editing)
            {
                ImGui.SameLine();
                if (ImGui.Button(L10n.Text("另存为新规则","Add as new"))) SaveRuleDraft(book,draft,false);
            }
        }
        finally { ImGui.EndDisabled(); }
        if (editing)
        {
            ImGui.SameLine();
            if (ImGui.Button(L10n.Text("取消编辑","Cancel edit"))) { _editingRule=null; _ruleNotice=""; }
        }
        if (_ruleNotice.Length != 0) ImGui.TextWrapped(_ruleNotice);
        if (book.Rules.Count==0) return;
        ImGui.Spacing();
        string heading=L10n.Text($"已设规则 · {book.Rules.Count}","Saved rules · "+book.Rules.Count);
        if (!ImGui.TreeNodeEx(heading+"###ddhConfiguredRules",ImGuiTreeNodeFlags.NoTreePushOnOpen | ImGuiTreeNodeFlags.DefaultOpen)) return;
        FilterRules("##filterRules",ref _filterRules);
        var query = _filterRules.Trim();
        int shown=0;
        for (int i=0;i<book.Rules.Count;i++)
        {
            var r = book.Rules[i];
            if (!StrategyBook.Valid(r) || r.Dungeon >= areas.Length || !GuideRuleMatches(r,query,areas,conditions)) continue;
            shown++;
            DrawRuleSummary(r,areas,conditions);
            if (ImGui.SmallButton(L10n.Text("载入编辑","Edit")+"##load"+i)) { _pendingRemoval=null; LoadRule(r); }
            ImGui.SameLine();
            if (!ReferenceEquals(_pendingRemoval,r))
            {
                if (ImGui.SmallButton(L10n.Text("移除","Remove")+"##askRemove"+i)) _pendingRemoval=r;
                continue;
            }
            // A second click at the same location cancels, never confirms.
            if (ImGui.SmallButton(L10n.Text("取消","Cancel")+"##cancelRemove"+i)) _pendingRemoval=null;
            InlineIfFits(10*Em);
            if (Danger(L10n.Text("确认移除","Confirm removal")+"##delete"+i))
            {
                if (ReferenceEquals(r,_editingRule)) _editingRule=null;
                _ruleNotice="";
                book.Rules.RemoveAt(i);
                _pendingRemoval=null;
                _configuration.Save();
                break;
            }
        }
        if(shown==0)WrapColor(MutedText,L10n.Text("没有匹配规则，请清空筛选。","No matching rules. Clear the filter."));
    }

    private static void DrawRuleSummary(ItemRule r, string[] areas, string[] conditions)
    {
            ImGui.Separator();
            WrapColor(Gold,$"{areas[r.Dungeon]} · {ModeLabels[r.Mode]} · {r.First}–{r.Last}");
            string priorityLabel = r.Priority == 0 || r.Trigger == ItemTrigger.Never
                ? L10n.Text("已停用","Disabled") : RulePriorityLabel(r.Priority);
            ImGui.TextWrapped($"{RuleItemLabel(r.Dungeon,r.Slot,L10n.English)}  /  {conditions[(int)r.Trigger]}  /  {L10n.Text("保留","Keep")} {r.Reserve}  /  {priorityLabel}");
            if (r is { Dungeon:3,Slot:12,Priority:>0,Trigger:not (ItemTrigger.Default or ItemTrigger.Never) })
        {
            int minimum=Math.Max(r.Trigger==ItemTrigger.Emergency?3:0,r.Storms?.MinimumAggro??0);
            int interval=r.Storms?.IntervalSeconds??0;
            ImGui.TextWrapped(L10n.Text($"大漩涡 · 最低仇恨数 {minimum} · 间隔 {interval} 秒（0 不限制）",
                $"Storms · Min. enemies {minimum} · Interval {interval}s (0 = no limit)"));
        }
        if (r.Situation != RunGate.None) ImGui.TextWrapped(SituationLabels[(int)r.Situation]);
            if (r.Combination != null) ImGui.TextWrapped(CombinationSummary(r.Combination));
            if (r.WhenOwned != null) ImGui.TextWrapped(LinkedReserveSummary(r.Dungeon,r.Reserve,r.WhenOwned));
            if (r.Stock is { } gate) ImGui.TextWrapped(L10n.Text("库存条件 · ","Stock · ")+StockName(r.Dungeon,gate.Slot)+$" {gate.Min}–{gate.Max}");
            if (r.UseGroup>0) ImGui.TextWrapped(L10n.Text($"同层互斥组 {r.UseGroup}",$"Per-floor group {r.UseGroup}"));
            if (r.Threat != null) ImGui.TextWrapped(RangedFilterSummary(r.Threat));
    }
}
