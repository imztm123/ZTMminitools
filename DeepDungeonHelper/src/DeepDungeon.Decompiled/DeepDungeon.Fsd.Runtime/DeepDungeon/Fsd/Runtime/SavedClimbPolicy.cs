#nullable enable
using System.Collections.Generic;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Runtime;

// A saved climb borrows the selected solo mode's strategy for one ascent.
// It never changes the mode's original entrance, repetition or save settings.
internal static class SavedClimbPolicy
{
    internal static bool TryCreate(FsdSettings settings, int startFloor, int slot, in FarmingEntryFacts facts,
        ulong character, uint job, bool inParty, out FarmingSession? session, out string error)
    {
        session = null;
        var farming = settings.Farming;
        uint dungeon = farming.DungeonId;
        if (farming.Mode != FarmingMode.DeepProgression || farming.TeamEnabled || inParty ||
            !EmergencyTakeoverPolicy.IsSupportedDungeon(dungeon))
            error = L10n.Text("请先离队并选择单人登顶模式。", "Leave your party and select a solo climb mode.");
        else if (!facts.Ready || character == 0 || job == 0)
            error = L10n.Text("请等待角色和副本信息加载完成。", "Wait for character and duty information to load.");
        else if (facts.InDuty && (facts.DungeonId != dungeon || facts.Floor < 1 ||
                 facts.Floor > EmergencyTakeoverPolicy.GetMaxFloor(dungeon)))
            error = L10n.Text("所选地宫与当前副本不符，或楼层尚未就绪。", "Select the current dungeon and wait for the floor to load.");
        else if (dungeon is 1 or 2 && !EmergencyTakeoverPolicy.IsRangedPhysicalJob(job))
            error = L10n.Text("死宫／天宫登顶仅支持机工士、吟游诗人、舞者。", "Palace and Heaven climbs require MCH, BRD or DNC.");
        else if (slot is < -1 or > 1)
            error = L10n.Text("请选择自动匹配或存档 1、2。", "Select Auto, Save 1 or Save 2.");
        else
        {
            int first = facts.InDuty ? EmergencyTakeoverPolicy.GetSegmentStartFloor(facts.Floor) : startFloor;
            if (first < 1 || first % 10 != 1 || first > EmergencyTakeoverPolicy.GetMaxFloor(dungeon) - 9)
            {
                error = L10n.Text("请选择存档显示的起始层。", "Choose the starting floor shown on your save.");
                return false;
            }
            var prefs = farming.GetPreferences(settings, farming.Mode);
            bool rush = farming.IsRush(farming.Mode);
            if (!FarmingPlan.TryCreateForRun(farming.Mode, SaveUse.Create, rush ? FarmingPlan.SummitEntry(dungeon) : 1,
                    1, false, prefs.BandedEnabled == true, prefs.OpenGold, prefs.OpenSilver, prefs.OpenBronze,
                    out var basePlan, out error, dungeon, rush))
                return false;
            var plan = basePlan! with
            {
                SaveUse = SaveUse.SavedClimb, StartFloor = first, PalaceSilverConfigured = dungeon == 1
            };
            session = FarmingSession.FromSave(plan, slot, character, facts.InDuty);
            return true;
        }
        return false;
    }

    // Select only from the complete, stable two-row list. An explicit or
    // previously bound slot is authoritative even if the other row matches.
    internal static bool Match(IReadOnlyList<SaveSlotSnapshot> slots, int? expected, int? selected,
        int maxFloor, out int index, out string error)
    {
        index = -1;
        error = L10n.Text("无法确认存档列表或起始层，已停止。", "Could not verify the save list or starting floor.");
        if (slots.Count != 2 || slots[0].Index is not (0 or 1) || slots[1].Index != 1 - slots[0].Index ||
            selected is < 0 or > 1 || expected is not int floor || floor < 1 || floor > maxFloor - 9 || floor % 10 != 1)
            return false;

        foreach (var row in slots)
        {
            if (selected.HasValue && selected != row.Index) continue;
            if (row.Empty || row.StartFloor != floor) continue;
            if (index >= 0)
            {
                error = L10n.Text("两份存档的起始层相同，请指定存档 1 或 2。", "Both saves start on this floor. Choose Save 1 or Save 2.");
                return false;
            }
            index = row.Index;
        }
        if (index < 0)
        {
            error = selected is int i
                ? L10n.Text($"存档 {i + 1} 与第 {floor} 层不符，已停止，未改选其他存档。",
                    $"Save {i + 1} does not start on floor {floor}. No other save was selected.")
                : L10n.Text($"未找到从第 {floor} 层开始的存档。请核对地宫和层数。", $"No save starts on floor {floor}. Check the dungeon and floor.");
            return false;
        }
        var match = slots[0].Index == index ? slots[0] : slots[1];
        if (!match.Enterable || string.IsNullOrWhiteSpace(match.Progress))
        {
            error = L10n.Text($"存档 {index + 1} 无法确认入场，请检查存档状态和职业。", $"Cannot enter Save {index + 1}. Check its status and your job.");
            return false;
        }
        error = string.Empty;
        return true;
    }
    internal static bool TryParty(FsdSettings settings,in FarmingEntryFacts facts,int requested,int slot,
        ulong character,uint job,string key,int index,int count,out FarmingSession? session,out string error)
    {
        session=null;
        var f=settings.Farming;
        var party=f.PartyFor(f.Mode);
        uint area=f.DungeonId;
        int max=area==1 ? 200 : 100;
        bool rush=f.IsRush(f.Mode);
        int entry=facts.InDuty ? EmergencyTakeoverPolicy.GetSegmentStartFloor(facts.Floor) :
            requested==0 ? 1 : requested;
        if (f.Mode!=FarmingMode.DeepProgression || !party.Enabled || !facts.Ready ||
            character==0 || area is <1 or >4 || !TeamPolicy.Ranged(job) ||
            slot is < -1 or >1 || entry<1 || entry>=max || entry%10!=1 ||
            facts.InDuty && (facts.DungeonId!=area || facts.Floor!=requested || requested<1 || requested>=max))
        {
            error=L10n.Text("请核对当前地宫、层段、组队职责和角色状态。","Check the dungeon, floor, party role and character.");
            return false;
        }
        var targets=TeamPolicy.Targets(f.Mode,party.Role);
        var plan=new FarmingPlan(f.Mode,SaveUse.SavedClimb,entry,1,false,targets.Hoard,targets.Gold,targets.Silver,targets.Bronze)
        {
            DungeonId=area,FixedParty=party,SummitRush=rush,TeamRoster=key,MemberIndex=index,MemberCount=count
        };
        if (!plan.ValidSavedClimb())
        {
            error=L10n.Text("固定队信息不完整，未接手。","Incomplete fixed party. Takeover cancelled.");
            return false;
        }
        session=FarmingSession.FromPartySave(plan,requested,slot,character,job,facts.InDuty);
        error="";
        return true;
    }

}
