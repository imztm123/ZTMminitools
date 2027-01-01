#nullable enable
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

// A capacity opportunity is a single spare charge on an unfinished mob floor.
// It is never authority to open a chest or bypass an item rule.
internal static class ClimbCapacity
{
    internal static bool Eligible(uint area, int floor, bool open, int count) =>
        count == 3 && !open && area is >=1 and <=4 && floor > 0 &&
        DeepDungeonFloorClassifier.Classify(area,floor)==DeepDungeonFloorKind.Mob;

    internal static bool Fresh(uint area,int slot,bool active,bool spent,bool cleared,bool usedIncense) =>
        !active && !spent && !(area==2 && (slot==15 || StrategyBook.IsStone(slot)) && cleared) &&
        !(area==4 && slot is 101 or 102 && usedIncense);

    internal static bool FullGold(uint area,int floor,uint slot,int count,bool open,
        bool active,bool spent,bool cleared,bool smartClimb,bool explicitlyFull) =>
        (smartClimb || explicitlyFull) && Eligible(area,floor,open,count) &&
        (slot==11 && area is 2 or 3 or 4 || slot==15 && area==2) &&
        Fresh(area,(int)slot,active,spent,cleared,false);

    internal static int RaisingKeep(int normal,uint dungeon,int floor,bool opened,int stock) =>
        normal==3 && Eligible(dungeon,floor,opened,stock) ? 2 : normal;

    // Spend Poisonfruit only when all three are present. The other two
    // charges still cover a jump and the last boss.
    internal static bool MixedIncense(int poisonfruit, int mazeroot, int barkbalm) =>
        poisonfruit == 1 && mazeroot == 1 && barkbalm == 1;

    internal static bool SevereDebuffs(SmartItemPolicy p) =>
        p.Climb && !p.Boss && p.Threat.NearbyCount >= 2 && p.Effects.Danger == 1 &&
        p.Effects.Status is 2 or 5 && (p.Tier == 0 || p.Dungeon == 3 && p.Tier == 1);


    internal static bool CanRefresh(uint area,int floor,uint slot,FarmingMode mode,FixedPartyOptions party,
        int stock,bool usable,byte ban,int reserve) =>
        area is >=1 and <=4 && floor>0 && StrategyBook.GoldBuff((int)area,(int)slot) &&
        DeepDungeonFloorClassifier.Classify(area,floor)==DeepDungeonFloorKind.Mob &&
        stock==3 && usable && reserve is >=0 and <3 &&
        FixedPartyItemPolicy.AllowsAutomaticFloorItems(party) &&
        FarmingItemPolicy.For(mode).AllowsCombatBuff(stock,false,overcapRelief:true) &&
        DeepDungeonFloorItemUsePolicy.CanUsePomanders(ban);

}
