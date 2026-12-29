#nullable enable
using System;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

// One live floor, no references to the game or the saved rule book.
internal readonly record struct SmartItemPolicy(
    uint Dungeon, int Floor, FarmingMode Mode, FloorEffectIds Effects,
    RangedThreat Threat, int SecondsLeft, int HpPercent, bool RecoveryReady,
    bool PartyThreat = false)
{
    internal bool Climb => Mode == FarmingMode.DeepProgression;
    internal bool Boss => DeepDungeonFloorClassifier.Classify(Dungeon,Floor) == DeepDungeonFloorKind.Boss;
    internal int Tier => Floor >= (Dungeon == 1 ? 191 : 91) ? 3 :
        Floor >= (Dungeon == 1 ? 171 : 81) ? 2 : Floor >= (Dungeon == 1 ? 151 : 71) ? 1 : 0;
    internal bool LowHp => HpPercent is > 0 and <= 45 && !RecoveryReady;
    internal bool Exposed => Threat.Nearby || Threat.Engaged || Threat.Pull || PartyThreat;
    internal bool AtRisk => Exposed || !Threat.Underground;
    internal bool Urgent => LowHp && AtRisk;
    internal bool Dangerous => (Effects.Active() & (FloorMask.ItemPenalty | FloorMask.HpPenalty |
        FloorMask.DamagePenalty | FloorMask.AbilityPenalty | FloorMask.Gloom | FloorMask.RegenPenalty)) != 0;

    // Budget only the remainder of the current ten-floor duty, including the
    // current floor. No time estimate can unlock the last boss reserve early.
    internal int BudgetSeconds
    {
        get
        {
            if (Floor < 1 || Floor > 200) return 0;
            int total=0;
            for (int i=Floor;i<=(Floor+9)/10*10;i++)
                total += DeepDungeonFloorClassifier.Classify(Dungeon,i) switch
                {
                    DeepDungeonFloorKind.Mob => 150,
                    DeepDungeonFloorKind.Boss => 240,
                    DeepDungeonFloorKind.Result => 45,
                    _ => 0
                };
            return total;
        }
    }

    internal bool TimeTight => SecondsLeft > 0 && SecondsLeft <= BudgetSeconds;

    internal static bool HasNextMob(uint area,int floor,FarmingMode? mode) =>
        mode is not (FarmingMode.Aetherpool or FarmingMode.HoardDiscovery) &&
        DeepDungeonFloorClassifier.Classify(area,floor+1) == DeepDungeonFloorKind.Mob;

    internal int Reserve(int slot)
    {
        if (!Climb) return 0;
        if (slot == 14)
        {
            if (Dungeon == 1)
                return Floor switch { <=150 => 3, <=170 => 2, 180 or >=190 => 0, _ => 1 };
            if (Dungeon == 2) return Floor switch { <=70 => 3, <=80 => 2, <=90 => 1, _ => 0 };
            return Floor <= 80 ? 3 : Floor <= 90 ? 1 : 0;
        }
        if (slot is 2 or 3 || (slot == 11 && Dungeon == 4))
            return Dungeon switch
            {
                // When time allows, carry a pair for the two late Palace bosses.
                1 when Floor < 180 && !Urgent && !TimeTight => 2,
                1 => Floor is 180 or 190 or >=196 ? 0 : 1,
                2 => Floor >= 90 ? 0 : 1,
                _ => Floor >= 99 ? 0 : 1
            };
        if (slot == 15 && Dungeon == 2 && Floor < 96 && !Urgent) return 1;
        if (slot == 12 && Dungeon == 3) return Floor >= 98 || Urgent ? 0 : 1;
        return 0;
    }

    // Three means never spend. A valuable buff is sacrificed for immediate
    // survival, not for an empty special-item bar or a sprint restriction.
    internal int SerenityReserve(int stones, int spendable)
    {
        if (Boss) return 3;
        if (Mode == FarmingMode.HoardDiscovery) return Effects.Ban == 1 ? 0 : 3;
        if (Mode == FarmingMode.Aetherpool) return 3;
        if (Effects.Ban == 1)
        {
            if (!Climb) return 0;
            if (!AtRisk) return 3;
            if (Threat.Engaged || Threat.Pull || PartyThreat || Urgent || Tier >= 2 || !Threat.Underground) return 0;
            return Tier == 1 ? 1 : 2;
        }
        bool sealedResource = Climb && (Dungeon,Effects.Ban) switch
        {
            (2,5) => Tier==3 && stones>0 && WantsMagicite(stones,0),
            (3,6) => Tier==3 && Threat.NearbyCount>=2 && spendable>0,
            (4,7) => Tier>=1 && Threat.NearbyCount>=2 && spendable>0,
            _ => false
        };
        if (sealedResource) return Tier == 3 ? 0 : 1;
        bool severe = Effects.Danger == 1 || Effects.Status is 2 or 5;
        bool slow = Effects.Status is 1 or 3;
        bool regen = Effects.Ban == 4;
        if (!severe && !slow && !regen) return 3;
        if (AtRisk && (Urgent || (Climb && Tier==3 && severe))) return 0;
        if (Climb && (Tier == 0 || Dungeon == 3 && Tier == 1)) return 3;
        if (Effects.Status == 4 && !(severe && AtRisk && (regen || Threat.Engaged || PartyThreat))) return 3;
        if (!AtRisk && !(TimeTight && (slow || Effects.Status==5 || Effects.Danger==1))) return 3;
        if (!Climb) return 0;
        if (Tier == 1) return 2;
        if (Tier == 2) return severe || TimeTight ? 1 : 2;
        return Effects.Status == 6 && !severe ? 1 : 0;
    }

    internal bool Jump => Climb && Dungeon == 4 && !Boss && Tier>=1 && Effects.Ban!=7 &&
        (Dangerous && Threat.NearbyCount>=2 || TimeTight && Floor >= 96 && !Dangerous || Floor==98);

    // Cleansing also removes the bad effects that would trigger a jump.
    // Do not unseal Mazeroot just to leave it unused.
    internal bool JumpAfterCleanse => (this with { Effects = default }).Jump;

    internal int JumpReserve(int cleanses) =>
        Jump && cleanses==0 ? 0 : StoneReserve(2,0);

    internal bool Poisonfruit(int aggro) => Climb && Dungeon==4 && !Boss && Effects.Ban!=7 &&
        (Tier>=2 && aggro>=3 || Tier==3 && Urgent || Floor>=96 && (TimeTight || Exposed || Floor==98));

    internal bool ClearHoH(int stock,int aggro) => Dungeon==2 && !Boss && stock>0 && Effects.Ban!=5 &&
        (Mode==FarmingMode.SpeedLeveling || Climb && WantsMagicite(stock,aggro));

    private bool WantsMagicite(int stock,int aggro) =>
        Floor>=96 || Floor>=91 && (stock>=2 || Dangerous && AtRisk || TimeTight || aggro>=3) ||
        Floor>=81 && (Urgent || aggro>=3 && stock>=2);

    internal bool Petrify(int aggro) => Dungeon==2 && Climb && !Boss && (Floor>=96 || Tier>=1 && aggro>=3 || Urgent);

    internal static byte Magicite(ReadOnlySpan<byte> bar, bool saveOdin, bool boss, Func<byte,bool> blocked)
    {
        int odin=0;
        foreach (var id in bar) if (id==4) odin++;
        if (boss && odin>0 && !blocked(4)) return 4;
        foreach (var id in bar) if (id is >=1 and <=3 && !blocked(id)) return id;
        return odin>(saveOdin ? 1 : 0) && !blocked(4) ? (byte)4 : (byte)0;
    }

    internal int StoneReserve(byte id, int onion) => !Climb ? 0 : (Dungeon,id) switch
    {
        (2,4) when Floor<90 => 1,
        (3,3) when Floor<99 => 1,
        (3,1) when Floor<99 && onion==0 => 1,
        (4,1) when Floor<91 && !Urgent => 1,
        (4,2) when Floor<91 && !Urgent && !(Dangerous && Threat.NearbyCount>=3) => 1,
        (4,3) when Floor<99 => 1,
        _ => 0
    };

    // Orthos shares three inventory spaces. Preserve two items until 91, then
    // the best available summon for 99, even if all three are Doga.
    internal int CompanionReserve => !Climb || Dungeon!=3 ? 0 : Floor<91 ? 2 : Floor<99 ? 1 : 0;

    internal int StoneKeep(byte id,int count,int total,int onion)
    {
        int keep=StoneReserve(id,onion);
        if (CompanionReserve==0) return keep;
        if (count<0 || total<count || total>3) return 3;
        return Math.Max(keep,CompanionReserve-(total-count));
    }

    internal bool CanSummonOnMobFloor(bool combat) =>
        Climb && Dungeon==3 && Floor is >=91 and <=98 && combat && Effects.Ban!=6;

    internal static bool OvercapCanYield(bool pending, bool combat, int aggro, bool critical) =>
        !pending && (combat || aggro>0 || critical);
}
