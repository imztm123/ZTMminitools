#nullable enable
using System;
using System.Collections.Generic;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Runtime;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private ItemRule? _editingRule;
    private int _linkedSlot, _linkedKeep;
    private int _matchMode, _matchMinimum = 2;
    private FloorMask _includeEffects, _excludeEffects;
    private string _ruleNotice = "";
    private static readonly string[] EffectLabelsZh =
    [
        "禁止使用道具","失明","最大体力降低","伤害降低","能力封印","禁止冲刺",
        "禁止击退和吸引","禁止自然回血","天宫·禁用魔石","U 宫·禁用亚灵体","妖宫·禁用魔香","妖雾弥漫",
        "加速","最大体力魔力提升","冲刺"
    ];
    private static readonly string[] EffectLabelsEn =
    [
        "Item penalty","Blindness","Lower max HP","Less damage dealt","Ability penalty","No sprint",
        "No knockback","No HP regen","No magicite","No demiclones","No incense","Gloom",
        "Haste","Max HP/MP up","Sprint"
    ];
    private static readonly string[] MatchZh = ["满足任意一项","满足全部","至少满足 N 项"];
    private static readonly string[] MatchEn = ["Any selected","All selected","At least N"];
    private static readonly string[] PriorityZh = ["禁止使用","低优先","普通","高优先","紧急"];
    private static readonly string[] PriorityEn = ["Disabled","Low","Normal","High","Urgent"];
    private static readonly int[] TierValues = [0,1,5,7,9];

    internal static int RulePriorityTier(int value) => value switch
    {
        <= 0 => 0, <= 3 => 1, <= 6 => 2, <= 8 => 3, _ => 4
    };

    internal static string RulePriorityLabel(int priority)
    {
        int tier = RulePriorityTier(priority);
        var label = L10n.Labels(PriorityZh,PriorityEn)[tier];
        // Older values remain exact even after editing a different field.
        return TierValues[tier] == priority ? label : $"{label} ({priority})";
    }

    private void PickRulePriority()
    {
        ImGui.SetNextItemWidth(-1);
        if (!ImGui.BeginCombo("##priority",RulePriorityLabel(_priority))) return;
        try
        {
            for (int i=0;i<TierValues.Length;i++)
            {
                bool selected = RulePriorityTier(_priority) == i;
                if (ImGui.Selectable(RulePriorityLabel(TierValues[i]),selected) && !selected) _priority=TierValues[i];
                if (selected) ImGui.SetItemDefaultFocus();
            }
        }
        finally { ImGui.EndCombo(); }
    }

    private static string SelectedEffects(FloorMask mask)
    {
        string[] labels=L10n.Labels(EffectLabelsZh,EffectLabelsEn);
        var names=new List<string>();
        for (int i=0;i<labels.Length;i++)
            if (((int)mask & (1<<i)) != 0) names.Add(labels[i]);
        return string.Join(L10n.English ? ", " : "、",names);
    }

    internal static string CombinationSummary(FloorCombination condition)
    {
        string match = condition.Mode == CombinationMode.AtLeast
            ? L10n.Text($"至少 {condition.Minimum} 项",$"At least {condition.Minimum}")
            : L10n.Labels(MatchZh,MatchEn)[(int)condition.Mode];
        string exclude = condition.Exclude == 0 ? "" : L10n.Text("  /  排除 ","  /  Exclude ") + SelectedEffects(condition.Exclude);
        return $"{match} · {SelectedEffects(condition.Include)}{exclude}";
    }

    private void EffectGrid(bool excluding)
    {
        var labels=L10n.Labels(EffectLabelsZh,EffectLabelsEn);
        float cell=0;
        foreach (var value in labels) cell=Math.Max(cell,TextW(value));
        int columns=Math.Clamp((int)(ImGui.GetContentRegionAvail().X/(cell+3*Em)),1,3);
        if (!ImGui.BeginTable(excluding ? "##excludeEffects" : "##includeEffects",columns,ImGuiTableFlags.SizingStretchSame)) return;
        try
        {
            for (int i=0;i<labels.Length;i++)
            {
                if (i==12)
                {
                    ImGui.TableNextRow();
                    ImGui.TableSetColumnIndex(0);
                    ImGui.TextColored(Gold,L10n.Text("增益效果","Beneficial effects"));
                    ImGui.TableNextRow();
                }
                var bit=(FloorMask)(1<<i);
                bool selected=((excluding ? _excludeEffects : _includeEffects) & bit) != 0;
                bool unavailable=(FloorCombination.Available(_ruleDungeon) & bit) == 0;
                ImGui.TableNextColumn();
                ImGui.BeginDisabled(unavailable && !selected);
                try
                {
                    var id=excluding ? "##exclude" : "##include";
                    if (ImGui.Checkbox(labels[i]+id,ref selected))
                    {
                        if (excluding)
                        {
                            _excludeEffects ^= bit;
                            _includeEffects &= ~bit;
                        }
                        else
                        {
                            _includeEffects ^= bit;
                            _excludeEffects &= ~bit;
                        }
                    }
                }
                finally { ImGui.EndDisabled(); }
            }
        }
        finally { ImGui.EndTable(); }
    }

    private FloorCombination DrawCombination()
    {
        var modes=L10n.Labels(MatchZh,MatchEn);
        ImGui.SetNextItemWidth(Em*13);
        ImGui.Combo("##matchMode",ref _matchMode,modes,modes.Length);
        if (_matchMode==(int)CombinationMode.AtLeast)
        {
            InlineIfFits(Em*11);
            ImGui.SetNextItemWidth(Em*9);
            if (ImGui.InputInt("N##minimum",ref _matchMinimum,1,1)) _matchMinimum=Math.Clamp(_matchMinimum,1,3);
        }
        ImGui.TextColored(Gold,L10n.Text("负面效果与限制","Penalties and restrictions"));
        EffectGrid(false);
        ImGui.Spacing();
        if (ImGui.TreeNode(L10n.Text("排除条件 · 出现任意一项就跳过本条","Exclusions · any match skips this rule")+"###excludeConditions"))
        {
            try
            {
                ImGui.TextWrapped(L10n.Text("勾选后，该效果会从上方的触发条件中移除。","Checking an exclusion removes it from the list above."));
                EffectGrid(true);
            }
            finally { ImGui.TreePop(); }
        }
        var condition=new FloorCombination((CombinationMode)_matchMode,_includeEffects,_excludeEffects,
            _matchMode==(int)CombinationMode.AtLeast ? _matchMinimum : 1);
        if (condition.Include == 0)
            ImGui.TextWrapped(L10n.Text("请至少勾选一项触发条件。","Select at least one effect to trigger this rule."));
        else if (((condition.Include | condition.Exclude) & ~FloorCombination.Available(_ruleDungeon)) != 0)
            ImGui.TextWrapped(L10n.Text("已选效果不属于当前迷宫。请取消不适用的勾选，或更换迷宫。","Remove selections unavailable in this dungeon or change the dungeon."));
        else if (!condition.Valid(_ruleDungeon))
            ImGui.TextWrapped(L10n.Text($"所选效果最多同时出现 {condition.Possible()} 项。每层最多各有一项状态、一项限制和妖雾。请减少所需项数。",
                $"Only {condition.Possible()} selected effects can coexist. A floor can have one status, one restriction and Gloom. Lower the required count."));
        else
            ImGui.TextWrapped(CombinationSummary(condition));
        if (_ruleSlot==10)
            ImGui.TextWrapped(L10n.Text("魔法效果解除会一并清除增益。想保留某项增益时，将它加入排除条件。",
                "Serenity also removes buffs. Exclude any buff you want to keep."));
        return condition;
    }

    internal static string LinkedReserveSummary(int dungeon,int reserve,StoneReserve link)
    {
        var item=RuleItemLabel(dungeon,link.OtherSlot,L10n.English);
        return L10n.Text($"持有「{item}」时保留 {link.Keep} 个，未持有时保留 {reserve} 个。",
            $"Keep {link.Keep} if you have {item}, otherwise keep {reserve}.");
    }

    private StoneReserve? DrawLinkedReserve()
    {
        bool enabled = _linkedSlot != 0;
        if (ImGui.Checkbox(L10n.Text("按另一种道具的库存切换保留量","Adjust reserve based on another item"),ref enabled))
        {
            _linkedSlot = enabled ? (_ruleSlot == 101 ? 102 : 101) : 0;
            _linkedKeep = _reserve == 0 ? 1 : 0;
        }
        ImGui.SameLine();
        DrawHelpMarker(L10n.Text("只统计本宫共享栏中实际持有的道具，包含已保留的份数。已召唤的亚灵体不算库存。此选项只调整保留量，不改变使用条件。",
            "Counts copies in the current dungeon inventory, including reserved copies. Active summons do not count. Only the reserve changes."));
        if (!enabled) return null;
        if (ImGui.BeginTable("##linkedStock",2,ImGuiTableFlags.SizingStretchSame))
        {
            try
            {
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(L10n.Text("检查库存的道具","Check inventory for"));
                ImGui.SetNextItemWidth(-1);
                if (ImGui.BeginCombo("##owned",RuleItemLabel(_ruleDungeon,_linkedSlot,L10n.English)))
                {
                    try
                    {
                        for (int id=1; id<=StrategyBook.StoneTypes(_ruleDungeon); id++)
                        {
                            int slot=StrategyBook.StoneBase+id;
                            if (slot == _ruleSlot) continue;
                            bool selected=_linkedSlot==slot;
                            if (ImGui.Selectable(RuleItemLabel(_ruleDungeon,slot,L10n.English),selected)) _linkedSlot=slot;
                            if (selected) ImGui.SetItemDefaultFocus();
                        }
                    }
                    finally { ImGui.EndCombo(); }
                }
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(L10n.Text("持有时改为保留 0–3 个","Keep when present (0–3)"));
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputInt("##linkedKeep",ref _linkedKeep,1,1)) _linkedKeep=Math.Clamp(_linkedKeep,0,3);
            }
            finally { ImGui.EndTable(); }
        }
        var link=new StoneReserve(_linkedSlot,_linkedKeep);
        ImGui.TextWrapped(LinkedReserveSummary(_ruleDungeon,_reserve,link));
        return link;
    }

    private void LoadRule(ItemRule rule)
    {
        _editingRule=rule;
        _stockSlot=rule.Stock?.Slot ?? -1;
        _stockMin=rule.Stock?.Min ?? 1;
        _stockMax=rule.Stock?.Max ?? 3;
        _useGroup=rule.UseGroup;
        _nearMinimum=Math.Max(1,rule.Threat?.MinimumNearby ?? 0);
        _situation=(int)rule.Situation;
        _stormMinimum=rule.Storms?.MinimumAggro ?? 0;
        _stormInterval=rule.Storms?.IntervalSeconds ?? 0;
        _checkRanged=rule.Threat!=null;
        _undergroundOnly=rule.Threat?.UndergroundOnly ?? true;
        _threatMode=(int)(rule.Threat?.Kind ?? ThreatKind.Unavoidable);
        _linkedSlot=rule.WhenOwned?.OtherSlot ?? 0;
        _linkedKeep=rule.WhenOwned?.Keep ?? 0;
        _ruleNotice="";
        (_ruleDungeon,_ruleMode,_ruleFirst,_ruleLast,_ruleSlot,_reserve,_trigger,_priority)=
            (rule.Dungeon,rule.Mode,rule.First,rule.Last,rule.Slot,rule.Reserve,(int)rule.Trigger,rule.Priority);
        _includeEffects=rule.Combination?.Include ?? 0;
        _excludeEffects=rule.Combination?.Exclude ?? 0;
        _matchMode=(int)(rule.Combination?.Mode ?? CombinationMode.Any);
        _matchMinimum=rule.Combination is { Mode:CombinationMode.AtLeast } c ? c.Minimum : 2;
    }

    private void SaveRuleDraft(StrategyBook book, ItemRule draft, bool update)
    {
        if (!book.SaveRule(draft,update ? _editingRule : null))
        {
            _ruleNotice=L10n.Text("未保存。相同范围和条件不能重复添加，最多 128 条规则。可载入原规则编辑。",
                "Not saved. Edit an existing match instead of adding a duplicate. Limit 128 rules.");
            return;
        }
        _configuration.Save();
        _editingRule=null;
        _ruleNotice=update ? L10n.Text("已更新这条规则。","Rule updated.") : L10n.Text("已新增规则。","Rule added.");
    }
}
