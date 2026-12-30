#nullable enable
using System;
using System.Collections.Generic;
using Dalamud.Game.Text;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Runtime;
using Lumina.Excel.Sheets;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;

// Evidence is local to one automatic entry. A clock, a territory change or an
// unclassified exit alone never constitutes permission to discard a save.
internal sealed class DutyTimeoutObservation
{
    internal readonly record struct Definition(uint Territory, uint Duty, string Name,
        int LimitMinutes, string FirstTemplate, string SecondTemplate)
    {
        internal bool Matches(string text)
        {
            if (string.IsNullOrWhiteSpace(Name) || string.IsNullOrWhiteSpace(text) || text.Length > 512)
                return false;
            int index = text.IndexOf(Name, StringComparison.OrdinalIgnoreCase);
            if (index < 0) return false;
            // Plain text omits the duty-title macro from the game's LogMessage
            // rows. Remove only the current duty's title from the original chat line.
            var template = text.Remove(index, Name.Length);
            return !string.IsNullOrWhiteSpace(template) &&
                (template == FirstTemplate || template == SecondTemplate);
        }
    }

    private readonly Definition _duty;
    private readonly long _entered;
    private readonly (ulong Actor, uint Job) _owner;
    private readonly int _slot, _entryFloor;
    private readonly uint _dungeon;

    internal bool Confirmed { get; private set; }
    internal uint ConditionId => _duty.Duty;
    internal int LimitMinutes => _duty.LimitMinutes;

    internal DutyTimeoutObservation(Definition duty, long entered, (ulong Actor, uint Job) owner,
        uint dungeon, int slot, int entryFloor)
    {
        _duty = duty;
        _entered = entered;
        _owner = owner;
        _dungeon = dungeon;
        _slot = slot;
        _entryFloor = entryFloor;
    }

    internal static bool Eligible(FarmingPlan plan, int slot, bool automaticEntry) =>
        automaticEntry && slot is 0 or 1 && plan.SaveUse == SaveUse.Create &&
        !plan.EmergencyTakeover && !plan.IsTeam && !plan.HoldOnFailure &&
        plan.Mode is FarmingMode.DeepProgression or FarmingMode.SpeedLeveling or FarmingMode.Hoard &&
        EurekaOrthosPolicy.AllowsSaveDeletion(plan.DungeonId);

    internal static DutyTimeoutObservation? Begin(FarmingSession session, int entryFloor, bool automaticEntry)
    {
        if (!Eligible(session.Plan, session.OwnedSlot, automaticEntry)) return null;
        try
        {
            uint zone = Service.ClientState.TerritoryType;
            var owner = CreatedSaveProof.Current();
            if (owner.Actor == 0 || owner.Job == 0 || !InBand(session.Plan.DungeonId,entryFloor,entryFloor,zone))
                return null;
            // Some deep dungeon territories have no reverse CFC link, so resolve
            // the unique duty by territory instead of relying on that optional link.
            var manager = Service.DataManager;
            ContentFinderCondition? duty = null;
            foreach (var row in manager.GetExcelSheet<ContentFinderCondition>())
            {
                if (row.TerritoryType.RowId != zone || row.ContentType.RowId != 21) continue;
                if (duty != null) return null;
                duty = row;
            }
            if (duty is not { } cfc || cfc.ContentLinkType != 1) return null;
            var instance = manager.GetExcelSheet<InstanceContent>().GetRowOrDefault(cfc.Content.RowId);
            if (instance is not { TimeLimitmin: > 0 } content) return null;
            var log = manager.GetExcelSheet<LogMessage>();
            var definition = new Definition(zone, cfc.RowId, cfc.Name.ToString(), content.TimeLimitmin,
                log.GetRowOrDefault(1533)?.Text.ToString() ?? "",
                log.GetRowOrDefault(2609)?.Text.ToString() ?? "");
            if (string.IsNullOrWhiteSpace(definition.Name) ||
                (string.IsNullOrWhiteSpace(definition.FirstTemplate) && string.IsNullOrWhiteSpace(definition.SecondTemplate)))
                return null;
            return new(definition, Environment.TickCount64, owner, session.Plan.DungeonId, session.OwnedSlot, entryFloor);
        }
        catch (Exception ex)
        {
            Service.Log.Warning($"[Farming] Duty timeout evidence unavailable ({ex.GetType().Name}). Unknown exits retain the save.");
            return null;
        }
    }

    private static bool InBand(uint dungeon, int entry, int floor, uint territory) =>
        entry > 0 && entry % 10 == 1 && floor >= entry && floor < entry + 10 &&
        DeepDungeonFloorClassifier.Classify(dungeon, floor) is (DeepDungeonFloorKind.Mob or DeepDungeonFloorKind.Boss) &&
        DungeonCatalog.TryGetByTerritoryId(territory, out var data) && data.DutyDungeonId == dungeon &&
        data.TerritoryFloorRanges.TryGetValue(territory, out var band) &&
        entry == band.startFloor && floor <= band.endFloor;

    internal bool SameOwner(uint dungeon, int slot, int entry, (ulong Actor,uint Job) who) =>
        _owner.Actor != 0 && _owner.Job != 0 && who == _owner && dungeon == _dungeon &&
        _slot is 0 or 1 && slot == _slot && entry == _entryFloor;

    internal bool MatchesCleanup(uint dungeon, int slot, int entry, (ulong Actor,uint Job) who,
        IReadOnlyList<SaveSlotSnapshot> slots)
    {
        if (!Confirmed || !SameOwner(dungeon,slot,entry,who) || slots.Count != 2 ||
            slots[0].Index != 0 || slots[1].Index != 1) return false;
        // Successful completion may advance a slot to the next group. A timeout cannot.
        var row = slots[slot];
        return !row.Empty && !string.IsNullOrWhiteSpace(row.Progress) &&
            row.StartFloor >= entry && row.StartFloor < entry + 10;
    }

    // The game starts its limit before DDH sees a usable floor. This tolerance
    // alone cannot trigger recovery: the original duty-end line is required.
    internal bool InTimeWindow(long now) => !Confirmed && _duty.Duty != 0 && _duty.LimitMinutes > 0 &&
        now >= _entered && now - _entered >= _duty.LimitMinutes * 60000L - 60000L;

    internal bool Observe(XivChatType channel, bool emptySender, string text, long now, uint territory,
        uint dungeon, int floor, int slot, (ulong Actor,uint Job) who)
    {
        // Allow for the short load before DDH sees the entry floor. Never use
        // GetTimeRemaining()==0: some clients report zero from the first frame.
        if (!InTimeWindow(now) || channel != XivChatType.SystemMessage || !emptySender ||
            territory != _duty.Territory || !InBand(dungeon,_entryFloor,floor,territory) ||
            !SameOwner(dungeon,slot,_entryFloor,who) || !_duty.Matches(text)) return false;
        Confirmed = true;
        return true;
    }
}
