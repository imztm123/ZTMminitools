#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Runtime;

public enum ItemTrigger { Default, Boss, Combat, Emergency, Floor, Hoard, Never, PassageOpen }
public sealed record ItemRule(int Dungeon, int Mode, int First, int Last, int Slot, int Reserve, ItemTrigger Trigger, int Priority)
{
    public bool AllowsStock(int stock) => Priority > 0 && Trigger != ItemTrigger.Never && stock > Reserve;

    public bool Allows(int stock, bool boss, bool combat, bool hoard, int enemies, bool passageOpen = false) =>
        AllowsStock(stock) && Trigger switch
        {
            ItemTrigger.Default => true,
            ItemTrigger.Boss => boss,
            ItemTrigger.Combat => combat,
            ItemTrigger.Emergency => !boss && enemies >= 3,
            ItemTrigger.Floor => !boss,
            ItemTrigger.Hoard => hoard && !boss,
            ItemTrigger.PassageOpen => passageOpen,
            _ => false
        };
}

public sealed record StrategyPreset(int Version, string Name, int DungeonHp, int GeneralHp, bool Smart, ItemRule[] Rules);

public sealed class StrategyBook
{
    // 0..15 remain the original zero-based pomander slots. Magicite uses
    // dungeon-local type ids, never inventory positions or sheet row ids.
    public const int StoneBase = 100;
    public static int StoneTypes(int dungeon) => dungeon switch { 2 => 4, 3 or 4 => 3, _ => 0 };
    public static bool IsStone(int slot) => slot is > StoneBase and <= StoneBase + 4;
    public static bool IsExclusive(int slot) => slot is 11 or 12 or 15 || IsStone(slot);
    public static bool ValidSlot(int dungeon, int slot) =>
        slot is >= 0 and < 16 || (IsStone(slot) && slot - StoneBase <= StoneTypes(dungeon));

    public bool Smart { get; set; } = true;
    public List<ItemRule> Rules { get; set; } = new();
    public List<StrategyPreset> Saved { get; set; } = new();
    public string Allow { get; set; } = "";
    public string Avoid { get; set; } = "";

    // Mode 0 and dungeon 0 mean all. More specific scope wins, then narrower range, then newest.
    public ItemRule? Find(uint dungeon, int mode, int floor, uint slot)
    {
        if (Smart || Rules.Count == 0) return null;
        ItemRule? best = null;
        int score = -1;
        foreach (var r in Rules)
        {
            if (r.Slot != slot || !ValidSlot(r.Dungeon,r.Slot) || floor < r.First || floor > r.Last ||
                (r.Dungeon != 0 && r.Dungeon != dungeon) || (r.Mode != 0 && r.Mode != mode)) continue;
            int next = (r.Dungeon == 0 ? 0 : 400) + (r.Mode == 0 ? 0 : 400) + 200 - (r.Last - r.First);
            if (next >= score) { best = r; score = next; }
        }
        return best;
    }

    public static int ModeKey(FarmingMode mode, bool team, bool rush) =>
        rush ? 6 : team ? mode switch { FarmingMode.Hoard => 7, FarmingMode.DeepProgression => 8,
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
    public static bool Valid(ItemRule r) => r != null && r.Dungeon is >= 0 and <= 4 && r.Mode is >= 0 and <= 9
        && r.First >= 1 && r.Last >= r.First && r.Last <= (r.Dungeon is 0 or 1 ? 200 : 100)
        && ValidSlot(r.Dungeon,r.Slot) && r.Reserve is >= 0 and <= 3 && Enum.IsDefined(r.Trigger)
        && r.Priority is >= 0 and <= 9;
    public static bool Valid(StrategyPreset? p) => p is { Version: 1, DungeonHp: >= 1 and <= 100, GeneralHp: >= 1 and <= 100,
        Name.Length: > 0 and <= 32, Rules.Length: <= 128 } && p.Name.Trim() == p.Name && !p.Name.Any(char.IsControl)
        && !p.Name.Contains("##") && p.Rules.All(Valid)
        && p.Rules.DistinctBy(r => (r.Dungeon,r.Mode,r.First,r.Last,r.Slot)).Count() == p.Rules.Length;

    public bool Import(string? text)
    {
        if (text is not { Length: > 0 and <= 65536 } || Saved.Count >= 40) return false;
        try
        {
            StrictJsonCompat.RejectDuplicateProperties(text);
            var preset = JsonSerializer.Deserialize<StrategyPreset>(text, Strict);
            if (!Valid(preset) || Saved.Any(p => string.Equals(p.Name, preset!.Name, StringComparison.OrdinalIgnoreCase))) return false;
            Saved.Add(preset!);
            return true;
        }
        catch (JsonException) { return false; }
    }
    public static bool Apply(FsdSettings settings, StrategyPreset preset)
    {
        if (!Valid(preset)) return false;
        settings.Strategies.Rules = new(preset.Rules);
        settings.Strategies.Smart = preset.Smart;
        settings.RecoveryPotionHpThresholdPercent = preset.DungeonHp;
        settings.GenericRecoveryPotionHpThresholdPercent = preset.GeneralHp;
        return true;
    }
}
