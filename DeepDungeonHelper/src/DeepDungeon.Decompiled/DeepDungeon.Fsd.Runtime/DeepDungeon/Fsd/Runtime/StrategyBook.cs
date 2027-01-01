#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Runtime;

// Values are serialized as integers. Keep the original 0-7 stable.
public enum ItemTrigger
{
    Default, Boss, Combat, Emergency, Floor, Hoard, Never, PassageOpen,
    ItemPenalty = 8, Blind, HpPenalty, DamagePenalty, AbilityPenalty, SprintPenalty,
    KnockbackPenalty, RegenPenalty, MagicitePenalty, DemiclonePenalty, IncensePenalty, Gloom, Combination, AtCapacity, GoldOverflow
}

// These are the three independent director sheet rows. They are not player
// status IDs or DeepDungeonFloorEffectUI IDs (notably, ability penalty is row 5).
public readonly record struct FloorEffectIds(byte Status, byte Ban, byte Danger)
{
    public FloorMask Active() => (Status switch
    {
        1 => FloorMask.Blind, 2 => FloorMask.HpPenalty, 3 => FloorMask.DamagePenalty,
        4 => FloorMask.Haste, 5 => FloorMask.AbilityPenalty, 6 => FloorMask.HpMpBoost,
        7 => FloorMask.Sprint, _ => FloorMask.None
    }) | (Ban switch
    {
        1 => FloorMask.ItemPenalty, 2 => FloorMask.SprintPenalty, 3 => FloorMask.KnockbackPenalty,
        4 => FloorMask.RegenPenalty, 5 => FloorMask.MagicitePenalty, 6 => FloorMask.DemiclonePenalty,
        7 => FloorMask.IncensePenalty, _ => FloorMask.None
    }) | (Danger == 1 ? FloorMask.Gloom : FloorMask.None);

    public bool Matches(ItemTrigger trigger) =>
        trigger is >= ItemTrigger.ItemPenalty and <= ItemTrigger.Gloom &&
        (Active() & (FloorMask)(1 << (trigger - ItemTrigger.ItemPenalty))) != 0;
}

// Only actual items in the current dungeon inventory count. Never consult another
// rule's available stock (two rules may refer to each other).
public sealed record StoneReserve(int OtherSlot, int Keep)
{
    public bool Valid(int dungeon, int slot) =>
        StrategyBook.IsStone(slot) && StrategyBook.ValidSlot(dungeon,slot) &&
        StrategyBook.IsStone(OtherSlot) && StrategyBook.ValidSlot(dungeon,OtherSlot) &&
        OtherSlot != slot && Keep is >= 0 and <= 3;
}

// Reads physical counts, including reserves. Slot 100 is the dungeon's entire shared stone bar.
public sealed record StockGate(int Slot, int Min, int Max)
{
    public static bool ValidReference(int dungeon,int slot) =>
        dungeon is >= 0 and <= 4 && (slot == StrategyBook.StoneBase ? StrategyBook.StoneTypes(dungeon) > 0 :
            StrategyBook.ValidSlot(dungeon,slot) && (dungeon != 0 || !StrategyBook.IsExclusive(slot)));

    public bool Valid(int dungeon, int ownSlot) =>
        Min >= 0 && Min <= Max && Max <= 3 && (Min > 0 || Max < 3) &&
        Slot != ownSlot && ValidReference(dungeon,Slot);
    public bool Matches(int count) => count >= Min && count <= Max;
}

// Optional V6 conditions are independent of the floor effect and stock filters.
public enum RunGate { None, Ahead15, Ahead5, Last5, Behind, Hp60, Critical, PassageClosed }

public readonly record struct RunVitals(int SecondsLeft,int BudgetSeconds,int HpPercent,bool RecoveryReady)
{
    public bool Matches(RunGate gate,bool passageOpen=false)
    {
        if (gate==RunGate.None) return true;
        if (gate==RunGate.PassageClosed) return !passageOpen;
        if (gate==RunGate.Hp60) return HpPercent is >0 and <=60;
        if (gate==RunGate.Critical) return HpPercent is >0 and <=40 && !RecoveryReady;
        if (SecondsLeft<=0 || BudgetSeconds<=0) return false;
        int spare=SecondsLeft-BudgetSeconds;
        return gate switch
        {
            RunGate.Ahead15 => spare>=900,
            RunGate.Ahead5 => spare is >=300 and <900,
            RunGate.Last5 => spare is >=0 and <300,
            RunGate.Behind => spare<0,
            _ => false
        };
    }
}

// Only explicit Orthos Storms rules can add these gates. Zero means no extra gate.
public sealed record StormsGate(int MinimumAggro, int IntervalSeconds)
{
    public bool Valid() => MinimumAggro is >= 0 and <= 32 && IntervalSeconds is >= 0 and <= 3600;
}

public sealed record ItemRule(int Dungeon, int Mode, int First, int Last, int Slot, int Reserve, ItemTrigger Trigger, int Priority)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FloorCombination? Combination { get; init; }
    // Dalamud also serializes plugin configuration through Newtonsoft.Json.
    public bool ShouldSerializeCombination() => Combination != null;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoneReserve? WhenOwned { get; init; }
    public bool ShouldSerializeWhenOwned() => WhenOwned != null;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ThreatFilter? Threat { get; init; }
    public bool ShouldSerializeThreat() => Threat != null;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StockGate? Stock { get; init; }
    public bool ShouldSerializeStock() => Stock != null;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int UseGroup { get; init; }
    public bool ShouldSerializeUseGroup() => UseGroup != 0;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public RunGate Situation { get; init; }
    public bool ShouldSerializeSituation() => Situation != RunGate.None;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StormsGate? Storms { get; init; }
    public bool ShouldSerializeStorms() => Storms != null;
    public bool NeedsAggro() => Trigger == ItemTrigger.Emergency || Storms is { MinimumAggro: > 0 };
    // For magicite, demiclones and incense the three spaces are shared.
    // ReserveFor still counts just this particular item.
    public bool NeedsInventory() => Stock != null || Trigger is ItemTrigger.AtCapacity or ItemTrigger.GoldOverflow;
    public bool MeetsInventory(Func<int,int>? inventory)
    {
        if (!NeedsInventory()) return true;
        if (inventory == null) return false;
        if ((Trigger is ItemTrigger.AtCapacity or ItemTrigger.GoldOverflow) &&
            inventory(StrategyBook.IsStone(Slot) ? StrategyBook.StoneBase : Slot) != 3) return false;
        return Stock == null || Stock.Matches(inventory(Stock.Slot));
    }
    public bool GroupUsed(int mask) => UseGroup > 0 && (mask & (1 << UseGroup)) != 0;
    public bool MeetsThreat(bool boss, RangedThreat state) =>
        Threat == null || (!boss && Threat.Valid(Trigger) && Threat.Matches(state));

    public int ReserveFor(int otherCount) =>
        WhenOwned is { } alternate && alternate.Valid(Dungeon,Slot) && otherCount > 0 ? alternate.Keep : Reserve;

    public bool SameScope(ItemRule r) => Slot == r.Slot && Dungeon == r.Dungeon && Mode == r.Mode &&
        First == r.First && Last == r.Last;

    public bool MatchesEffects(FloorEffectIds effects) => Trigger == ItemTrigger.Combination
        ? Combination != null && Combination.Valid(Dungeon) && Combination.Matches(effects.Active())
        : effects.Matches(Trigger);

    public bool AllowsStock(int stock) => AllowsStock(stock,0);

    public bool AllowsStock(int stock, int otherCount) =>
        Priority > 0 && Trigger != ItemTrigger.Never && stock > ReserveFor(otherCount) &&
        (Trigger is not (ItemTrigger.AtCapacity or ItemTrigger.GoldOverflow) || (StrategyBook.IsStone(Slot) ? stock is > 0 and <= 3 : stock == 3));

    public static bool IsFloorEffect(ItemTrigger trigger) => trigger is >= ItemTrigger.ItemPenalty and <= ItemTrigger.Combination;

    public bool Allows(int stock, bool boss, bool combat, bool hoard, int enemies, bool passageOpen = false) =>
        Allows(stock, boss, combat, hoard, enemies, passageOpen, default);

    public bool Allows(int stock, bool boss, bool combat, bool hoard, int enemies, bool passageOpen, FloorEffectIds effects,
        RangedThreat threat = default, RunVitals vitals = default) =>
        AllowsStock(stock) && Triggered(boss,combat,hoard,enemies,passageOpen,effects,threat,vitals);

    public bool Triggered(bool boss, bool combat, bool hoard, int enemies, bool passageOpen, FloorEffectIds effects,
        RangedThreat threat = default, RunVitals vitals = default) =>
        vitals.Matches(Situation,passageOpen) && MeetsThreat(boss,threat) &&
        (Storms == null || enemies >= Storms.MinimumAggro) && Trigger switch
        {
            ItemTrigger.Default => true,
            ItemTrigger.Boss => boss,
            ItemTrigger.Combat => combat,
            ItemTrigger.Emergency => !boss && enemies >= 3,
            ItemTrigger.Floor => !boss,
            ItemTrigger.Hoard => hoard && !boss,
            ItemTrigger.PassageOpen => passageOpen,
            ItemTrigger.AtCapacity => !boss && !passageOpen,
            // Only a correlated gold receipt can authorize this trigger.
            ItemTrigger.GoldOverflow => false,
            _ => !boss && MatchesEffects(effects)
        };
}

// Optional V8 fields. Null preserves the corresponding local settings.
// The dedicated item itself is fixed by the current dungeon, never by a share code.
public sealed record PresetEnemies(string Allow, string Avoid);
public sealed record PresetRecovery(bool UseDungeon, bool UseGeneric, uint GenericItemId);
public sealed record PresetRatings(int Survival, int Speed, int Savings);

public sealed record StrategyPreset(int Version, string Name, int DungeonHp, int GeneralHp, bool Smart, ItemRule[] Rules)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Description { get; init; }
    public bool ShouldSerializeDescription() => Description != null;
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public PresetEnemies? Enemies { get; init; }
    public bool ShouldSerializeEnemies() => Enemies != null;
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public PresetRecovery? Recovery { get; init; }
    public bool ShouldSerializeRecovery() => Recovery != null;
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public PresetRatings? Ratings { get; init; }
    public bool ShouldSerializeRatings() => Ratings != null;
    internal bool HasProfile() => Enemies != null || Recovery != null || Ratings != null;


    public StrategyPreset WithDetails(string name,string? description)
    {
        string? summary = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        return this with { Name=name.Trim(), Description=summary, Rules=Rules.ToArray(),
            Version=Math.Max(StrategyBook.ShareVersion(Rules), HasProfile() ? 8 : summary==null ? 1 : 6) };
    }
}

// Page membership is local. Sharing a preset never imports another player's pages.
public sealed class PresetPage
{
    public string Name { get; set; } = "";
    public List<string> Members { get; set; } = new();
    public string Caption() => string.IsNullOrWhiteSpace(Name) ? DdhLanguage.Text("我的预设","My presets") : Name;
    public PresetPage Clone() => new() { Name=Name, Members=new(Members) };
}

public sealed class StrategyBook
{
    // 0..15 remain the original zero-based pomander slots. Magicite uses
    // dungeon-local type ids, never inventory positions or sheet row ids.
    // A rule scope, never a new runtime mode. Party rush uses the existing key 8.
    public const int AllClimbs = 10;
    public static bool MatchesMode(int filter,int mode) =>
        filter == 0 || filter == mode || filter == AllClimbs && mode is 4 or 6 or 8;

    public const int StoneBase = 100;
    public static int StoneTypes(int dungeon) => dungeon switch { 2 => 4, 3 or 4 => 3, _ => 0 };
    public static bool IsStone(int slot) => slot is > StoneBase and <= StoneBase + 4;
    public static bool IsExclusive(int slot) => slot is 11 or 12 or 15 || IsStone(slot);
    public static bool ValidSlot(int dungeon, int slot) =>
        slot is >= 0 and < 16 || (IsStone(slot) && slot - StoneBase <= StoneTypes(dungeon));

    public bool Smart { get; set; } = true;
    public List<ItemRule> Rules { get; set; } = new();
    public List<StrategyPreset> Saved { get; set; } = new();
    public List<PresetPage> UserPages { get; set; } = new();

    public PresetPage DefaultPage()
    {
        if (UserPages.Count==0) UserPages.Add(new());
        return UserPages[0];
    }

    public PresetPage PageOf(StrategyPreset preset) =>
        UserPages.Find(p=>p.Members.Contains(preset.Name)) ?? DefaultPage();

    private bool ValidPageTitle(string title,PresetPage? owner) =>
        title.Length is >0 and <=MaxName && !title.Any(char.IsControl) && !title.Contains("##") &&
        !new[]{"内置预设","內置預設","Built-in presets","Built-ins"}.Contains(title,StringComparer.OrdinalIgnoreCase) &&
        !UserPages.Any(p=>p!=owner && (string.Equals(p.Caption(),title,StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrEmpty(p.Name) && new[]{"我的预设","我的預設","My presets"}.Contains(title,StringComparer.OrdinalIgnoreCase)));

    public bool NamePage(PresetPage? page,string name)
    {
        DefaultPage();
        name=name.Trim();
        if (page!=null && !UserPages.Contains(page) || !ValidPageTitle(name,page)) return false;
        if (page==null) UserPages.Add(new(){Name=name});
        else page.Name=name;
        return true;
    }

    private void Detach(string name)
    {
        foreach(var page in UserPages) page.Members.RemoveAll(s=>s==name);
    }

    public bool Move(StrategyPreset preset,PresetPage target)
    {
        if (!UserPages.Contains(target) || !Saved.Any(x=>ReferenceEquals(x,preset))) return false;
        Detach(preset.Name);
        target.Members.Add(preset.Name);
        return true;
    }

    public bool DeletePage(PresetPage page)
    {
        if (!UserPages.Contains(page)) return false;
        // Unassigned (including legacy) entries always belong to the first
        // personal page. Deleting the last page recreates a localized default.
        UserPages.Remove(page);
        DefaultPage();
        return true;
    }

    public bool Remove(StrategyPreset preset)
    {
        int index=Saved.FindIndex(x=>ReferenceEquals(x,preset));
        if (index<0) return false;
        Detach(preset.Name);
        Saved.RemoveAt(index);
        return true;
    }
    public string Allow { get; set; } = "";
    public string Avoid { get; set; } = "";

    // Mode 0 and dungeon 0 mean all. More specific scope wins, then narrower range, then newest.
    public ItemRule? Find(uint dungeon, int mode, int floor, uint slot) =>
        Find(dungeon,mode,floor,slot,out _);

    public ItemRule? Find(uint dungeon, int mode, int floor, uint slot, out bool multiple) =>
        FindScope(dungeon,mode,floor,slot,false,out multiple);

    // Chest rules do not narrow or shadow the player's usual combat/Boss scope.
    // If there is only a chest rule, it must not enable default timing.
    private ItemRule? FindScope(uint dungeon,int mode,int floor,uint slot,bool gold,out bool multiple)
    {
        multiple = false;
        if (Smart || Rules.Count == 0) return null;
        ItemRule? best = null, chestOnly = null;
        int score = -1;
        foreach (var r in Rules)
        {
            if (r.Slot != slot || !ValidSlot(r.Dungeon,r.Slot) || floor < r.First || floor > r.Last ||
                (r.Dungeon != 0 && r.Dungeon != dungeon) || !MatchesMode(r.Mode,mode)) continue;
            if ((r.Trigger == ItemTrigger.GoldOverflow) != gold)
            {
                if (!gold) chestOnly = r;
                continue;
            }
            // Preserve the old order of precedence. An exact mode beats a
            // climb-wide rule, which itself beats an all-mode fallback.
            int next = (r.Dungeon == 0 ? 0 : 400) + (r.Mode == 0 ? 0 : r.Mode == AllClimbs ? 200 : 400)
                + 200 - (r.Last - r.First);
            if (next >= score) { multiple = next == score; best = r; score = next; }
        }
        // Equally specific but different ranges still use the old newest-scope policy.
        if (multiple && best != null)
        {
            multiple = false;
            foreach (var r in Rules)
                if ((r.Trigger == ItemTrigger.GoldOverflow) == gold && !ReferenceEquals(best,r) && best.SameScope(r)) { multiple = true; break; }
        }
        // A coffer-only configuration must never disable the game's
        // ordinary boss-floor timing, even when its range includes a boss.
        return best ?? (chestOnly!=null && DeepDungeonFloorClassifier.Classify(dungeon,floor)==DeepDungeonFloorKind.Mob
            ? chestOnly : null);
    }

    public static bool GoldBuff(int dungeon,int slot) =>
        (dungeon is >=0 and <=4 && slot is 2 or 3) || (dungeon==4 && slot==11);

    // null = no opt-in, keep the existing chest policy. Blocked = an explicit
    // event rule exists, but the current observation does not authorize a use.
    public ItemRule? GoldRule(uint dungeon,int mode,int floor,uint slot,bool open,int usedGroups,
        Func<int,int> inventory,RunVitals vitals=default,RangedThreat threat=default)
    {
        if (Smart || !GoldBuff((int)dungeon,(int)slot)) return null;
        var scope=FindScope(dungeon,mode,floor,slot,true,out _);
        if (scope==null) return null;
        if (DeepDungeonFloorClassifier.Classify(dungeon,floor)!=DeepDungeonFloorKind.Mob ||
            mode is 2 or 3 || inventory((int)slot)!=3) return Blocked;
        var normal=Find(dungeon,mode,floor,slot);
        ItemRule? chosen=null;
        foreach (var r in Rules)
        {
            if (r.Slot!=slot) continue;
            if (r.Trigger!=ItemTrigger.GoldOverflow)
            {
                // A coffer cannot unlock a protected stock or an already spent group.
                if (normal!=null && normal.SameScope(r) &&
                    (r.Trigger==ItemTrigger.Never || r.Reserve==3 || r.GroupUsed(usedGroups)) &&
                    vitals.Matches(r.Situation,open) && r.MeetsThreat(false,threat) && r.MeetsInventory(inventory))
                    return Blocked;
                continue;
            }
            if (!scope.SameScope(r) || !vitals.Matches(r.Situation,open) ||
                !r.MeetsThreat(false,threat) || !r.MeetsInventory(inventory)) continue;
            if (r.Priority<=0) continue;
            if (chosen==null || r.Priority>chosen.Priority) chosen=r;
        }
        return chosen!=null && chosen.AllowsStock(3) && !chosen.GroupUsed(usedGroups) ? chosen : Blocked;
    }

    // Null means no rule and allows built-in behavior. A configured scope with
    // no matching condition must instead suppress all automatic uses.
    public static readonly ItemRule Blocked = new(0,0,1,200,0,3,ItemTrigger.Never,0);

    public ItemRule SelectInScope(ItemRule scope, bool boss, bool combat, bool hoard, bool passageOpen,
        FloorEffectIds effects, int? enemies = null, Func<int>? countEnemies = null, RangedThreat threat = default, Func<int,int>? inventory = null, RunVitals vitals = default)
    {
        ItemRule? winner = null, fallback = null;
        foreach (var rule in Rules)
        {
            if (!scope.SameScope(rule) || rule.Priority <= 0 || rule.Trigger is ItemTrigger.Never or ItemTrigger.GoldOverflow) continue;
            if (!vitals.Matches(rule.Situation,passageOpen) || !rule.MeetsThreat(boss,threat) || !rule.MeetsInventory(inventory)) continue;
            if (rule.Trigger == ItemTrigger.Default)
            {
                if (fallback == null || rule.Priority > fallback.Priority) fallback = rule;
                continue;
            }
            if (winner != null && winner.Priority >= rule.Priority) continue;
            if (rule.NeedsAggro()) enemies ??= countEnemies?.Invoke() ?? 0;
            if (rule.Triggered(boss,combat,hoard,enemies ?? 0,passageOpen,effects,threat,vitals)) winner = rule;
        }
        // Stock is intentionally checked only after selection. A lower tier
        // must never consume items reserved by the winning rule.
        return winner ?? fallback ?? Blocked;
    }

    public static int ModeKey(FarmingMode mode, bool team, bool rush) =>
        rush && !team ? 6 : team ? mode switch { FarmingMode.Hoard => 7, FarmingMode.DeepProgression => 8,
            FarmingMode.SpeedLeveling => 9, _ => (int)mode + 1 } : (int)mode + 1;

    public bool Excluded(string? name, uint nameId, bool builtIn)
    {
        if (string.IsNullOrWhiteSpace(Avoid) && string.IsNullOrWhiteSpace(Allow)) return builtIn;
        bool Match(string names)
        {
            foreach (var word in names.AsSpan().SplitAny(",，、;；\n"))
            {
                var key = names.AsSpan()[word].Trim();
                if (key.IsEmpty) continue;
                if (key.Equals(name.AsSpan(), StringComparison.OrdinalIgnoreCase) ||
                    (nameId != 0 && uint.TryParse(key, out var id) && id == nameId)) return true;
            }
            return false;
        }
        return Match(Avoid) || (builtIn && !Match(Allow));
    }

    private static readonly JsonSerializerOptions Strict = new() {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, MaxDepth = 6,
        RespectRequiredConstructorParameters = true
    };
    public static string Export(StrategyPreset preset) => JsonSerializer.Serialize(preset, Strict);
    public static bool Valid(ItemRule r) => r != null && r.Dungeon is >= 0 and <= 4 && r.Mode is >= 0 and <= AllClimbs
        && r.First >= 1 && r.Last >= r.First && r.Last <= (r.Dungeon is 0 or 1 ? 200 : 100)
        && ValidSlot(r.Dungeon,r.Slot) && r.Reserve is >= 0 and <= 3 && Enum.IsDefined(r.Trigger)
        && r.Priority is >= 0 and <= 9 && Enum.IsDefined(r.Situation)
        && (r.Storms == null || r.Dungeon == 3 && r.Slot == 12 && r.Storms.Valid() &&
            r.Trigger is not (ItemTrigger.Default or ItemTrigger.Never))
        && (r.Trigger!=ItemTrigger.GoldOverflow || GoldBuff(r.Dungeon,r.Slot) && r.Mode is not (2 or 3))
        && (r.Trigger!=ItemTrigger.AtCapacity || CapacitySupported(r.Dungeon,r.Slot) &&
            (r.Dungeon!=3 || r.Slot!=12 || r.Storms is { MinimumAggro: >=1 }))
        && !(r.Situation==RunGate.PassageClosed && r.Trigger==ItemTrigger.PassageOpen)
        && r.UseGroup is >= 0 and <= 9 && (r.Stock == null || r.Stock.Valid(r.Dungeon,r.Slot))
        && (r.Threat == null || r.Threat.Valid(r.Trigger))
        && (r.WhenOwned == null || r.WhenOwned.Valid(r.Dungeon,r.Slot))
        && (r.Trigger == ItemTrigger.Combination ? r.Combination?.Valid(r.Dungeon) == true : r.Combination == null);

    // Do not auto-transform or remove floor effects solely to free inventory.
    public static bool CapacitySupported(int area,int slot) =>
        slot is 2 or 3 or 14 || slot==11 && area is 2 or 3 or 4 ||
        area==2 && slot==15 || area==3 && slot==12 ||
        IsStone(slot) && ValidSlot(area,slot);

    public static int ShareVersion(ItemRule[] rules) =>
        rules.Any(r => r.Trigger == ItemTrigger.GoldOverflow) ? 9 :
        rules.Any(r => r.Mode == AllClimbs || r.Trigger == ItemTrigger.AtCapacity) ? 8 :
        rules.Any(r => r.Storms != null) ? 7 :
        rules.Any(r => r.Situation != RunGate.None) ? 6 :
        rules.Any(r => r.Stock != null || r.UseGroup != 0 || r.Threat is { MinimumNearby: > 0 }) ? 5 :
        rules.Any(r => r.Threat != null) ? 4 :
        rules.Any(r => r.WhenOwned != null) ? 3 :
        rules.Any(r => r.Trigger == ItemTrigger.Combination) ||
        rules.DistinctBy(r => (r.Dungeon,r.Mode,r.First,r.Last,r.Slot)).Count() != rules.Length ? 2 : 1;

    public const int LatestVersion = 9;
    public const int MaxEnemyText = 1600;
    public const int MaxShareCharacters = 131072;

    private static bool ValidList(string? value) => value is { Length: <= MaxEnemyText } &&
        !value.Any(char.IsControl);

    private static bool ValidProfile(StrategyPreset p) =>
        (!p.HasProfile() || p.Version >= 8) &&
        (p.Enemies == null || ValidList(p.Enemies.Allow) && ValidList(p.Enemies.Avoid)) &&
        (p.Recovery == null || p.Recovery.GenericItemId > 0 &&
            GenericRecoveryPotionCatalog.NormalizeGenericRecoveryPotionItemId(p.Recovery.GenericItemId) == p.Recovery.GenericItemId) &&
        (p.Ratings == null || p.Ratings is { Survival: >=1 and <=5, Speed: >=1 and <=5, Savings: >=1 and <=5 });

    public const int MaxSaved = 40;
    public const int MaxDescription = 240;
    public const int MaxName = 32;
    public static bool Valid(StrategyPreset? p) => p is { Version: >=1 and <=LatestVersion, DungeonHp: >= 1 and <= 100, GeneralHp: >= 1 and <= 100,
        Name.Length: > 0 and <= MaxName, Rules.Length: <= 128 } &&
        (p.Description == null || p.Version>=6 && p.Description.Length<=MaxDescription &&
            !p.Description.Any(c=>char.IsControl(c) && c!='\n' && c!='\r' && c!='\t')) &&
        p.Name.Trim() == p.Name && !p.Name.Any(char.IsControl)
        && !p.Name.Contains("##") && ValidProfile(p) && p.Rules.All(Valid)
        && ShareVersion(p.Rules) <= p.Version
        && p.Rules.DistinctBy(r => (r.Dungeon,r.Mode,r.First,r.Last,r.Slot,r.Trigger,r.Combination,r.Threat,r.Stock,r.Situation,r.Storms?.MinimumAggro ?? 0)).Count() == p.Rules.Length;

    public bool SaveRule(ItemRule draft, ItemRule? editing)
    {
        if (!Valid(draft)) return false;
        int index = editing == null ? -1 : Rules.FindIndex(r => ReferenceEquals(r,editing));
        if (editing != null ? index < 0 : Rules.Count >= 128) return false;
        for (int i=0; i<Rules.Count; i++)
        {
            var r = Rules[i];
            if (i != index && draft.SameScope(r) && draft.Trigger == r.Trigger && draft.Combination == r.Combination && draft.Threat == r.Threat && draft.Stock == r.Stock && draft.Situation == r.Situation
                && (draft.Storms?.MinimumAggro ?? 0) == (r.Storms?.MinimumAggro ?? 0))
                return false;
        }
        if (index < 0) Rules.Add(draft);
        else Rules[index] = draft;
        return true;
    }

    public static bool TryReadPreset(string? text, out StrategyPreset? result)
    {
        result=null;
        if (text is not { Length: > 0 and <= MaxShareCharacters }) return false;
        try
        {
            text=text.TrimStart('\uFEFF');
            StrictJsonCompat.RejectDuplicateProperties(text);
            var preset = JsonSerializer.Deserialize<StrategyPreset>(text, Strict);
            if (!Valid(preset) || (text.Length > 65536 && preset!.Version < 8)) return false;
            result=preset;
            return true;
        }
        catch (JsonException) { return false; }
    }

    public bool Import(string? text) => TryReadPreset(text,out var preset) && Store(preset!);

    public bool Store(StrategyPreset preset, StrategyPreset? replacing=null, PresetPage? page=null)
    {
        if (page!=null && !UserPages.Contains(page)) return false;
        int index=replacing==null ? -1 : Saved.FindIndex(x=>ReferenceEquals(x,replacing));
        if (!Valid(preset) || (replacing==null ? Saved.Count>=MaxSaved : index<0) ||
            Saved.Any(x=>!ReferenceEquals(x,replacing) && string.Equals(x.Name,preset.Name,StringComparison.OrdinalIgnoreCase)))
            return false;
        var copy=preset with { Rules=preset.Rules.ToArray() };
        if (index<0) Saved.Add(copy);
        else
        {
            page ??= PageOf(replacing!);
            Detach(replacing!.Name);
            Saved[index]=copy;
        }
        if (page!=null) Move(copy,page);
        return true;
    }

    public bool MatchesCurrent(FsdSettings settings, StrategyPreset preset) =>
        Smart == preset.Smart && settings.RecoveryPotionHpThresholdPercent == preset.DungeonHp &&
        settings.GenericRecoveryPotionHpThresholdPercent == preset.GeneralHp &&
        (preset.Enemies is not { } lists || Allow == lists.Allow && Avoid == lists.Avoid) &&
        (preset.Recovery is not { } recovery || settings.AutoUseRecoveryPotion == recovery.UseDungeon &&
            settings.AutoUseGenericRecoveryPotion == recovery.UseGeneric &&
            settings.GenericRecoveryPotionItemId == recovery.GenericItemId) &&
        Rules.SequenceEqual(preset.Rules);

    // Count winning scopes including explicit disables; eligibility (combat,
    // stock, floor conditions) is evaluated independently at dispatch time.
    public int ScopedRuleCount(uint dungeon,int mode,int floor)
    {
        if (Smart) return 0;
        int count=0;
        foreach (var r in Rules)
        {
            if (r.Trigger==ItemTrigger.GoldOverflow && DeepDungeonFloorClassifier.Classify(dungeon,floor)!=DeepDungeonFloorKind.Mob) continue;
            var winner=FindScope(dungeon,mode,floor,(uint)r.Slot,r.Trigger==ItemTrigger.GoldOverflow,out _);
            if (winner!=null && r.SameScope(winner)) count++;
        }
        return count;
    }

    public static bool Apply(FsdSettings settings, StrategyPreset preset)
    {
        if (!Valid(preset)) return false;
        settings.Strategies.Rules = new(preset.Rules);
        settings.Strategies.Smart = preset.Smart;
        settings.RecoveryPotionHpThresholdPercent = preset.DungeonHp;
        settings.GenericRecoveryPotionHpThresholdPercent = preset.GeneralHp;
        if(preset.Enemies is { } lists)
        {
            settings.Strategies.Allow=lists.Allow;
            settings.Strategies.Avoid=lists.Avoid;
        }
        if(preset.Recovery is { } potions)
        {
            settings.AutoUseRecoveryPotion=potions.UseDungeon;
            settings.AutoUseGenericRecoveryPotion=potions.UseGeneric;
            settings.GenericRecoveryPotionItemId=potions.GenericItemId;
        }
        return true;
    }

    public static StrategyPreset Capture(FsdSettings settings, string name, string? description,
        PresetRatings? ratings=null, bool includeEnemies=true, bool includeRecovery=true)
    {
        var b=settings.Strategies;
        return new StrategyPreset(LatestVersion,name,settings.RecoveryPotionHpThresholdPercent,
            settings.GenericRecoveryPotionHpThresholdPercent,b.Smart,b.Rules.ToArray())
        {
            Enemies=includeEnemies ? new(b.Allow,b.Avoid) : null,
            Recovery=includeRecovery ? new(settings.AutoUseRecoveryPotion,settings.AutoUseGenericRecoveryPotion,
                settings.GenericRecoveryPotionItemId) : null,
            Ratings=ratings
        }.WithDetails(name,description);
    }

    // An I/O failure must not leave the live run with half of a new profile.
    public static bool ApplyAndSave(FsdSettings settings, StrategyPreset preset)
    {
        var book=settings.Strategies;
        var oldRules=book.Rules;
        var oldLists=(book.Allow,book.Avoid,book.Smart);
        var oldRecovery=(settings.AutoUseRecoveryPotion,settings.AutoUseGenericRecoveryPotion,
            settings.GenericRecoveryPotionItemId,settings.RecoveryPotionHpThresholdPercent,
            settings.GenericRecoveryPotionHpThresholdPercent);
        if(!Apply(settings,preset))return false;
        try { settings.Save();return true; }
        catch
        {
            book.Rules=oldRules;
            (book.Allow,book.Avoid,book.Smart)=oldLists;
            (settings.AutoUseRecoveryPotion,settings.AutoUseGenericRecoveryPotion,settings.GenericRecoveryPotionItemId,
                settings.RecoveryPotionHpThresholdPercent,settings.GenericRecoveryPotionHpThresholdPercent)=oldRecovery;
            throw;
        }
    }

}
