#nullable enable
using System.Collections.Generic;
using System.Linq;

namespace DeepDungeon.Fsd.Runtime;

// Templates are generated from ordinary editable rules. No special treatment
// based on a preset name: renamed copies and clipboard imports behave identically.
public enum PresetFeature { Timing, Rescue, Burst, Loot, Magicite }

// Display metadata only. The share format serializes Template alone.
public sealed record PresetStyle(StrategyPreset Template,int Area,int IconArea,int IconSlot,
    int Survival,int Speed,int Savings,bool Loot=false)
{
    public PresetFeature Feature { get; init; }
    public string Trait => Feature switch
    {
        PresetFeature.Timing => DdhLanguage.Text("动态控时","Time control"),
        PresetFeature.Rescue => DdhLanguage.Text("残血自救","Low-HP rescue"),
        PresetFeature.Burst => DdhLanguage.Text("极限输出","Max damage"),
        PresetFeature.Loot => DdhLanguage.Text("收益优先","Loot first"),
        _ => DdhLanguage.Text("魔石清场","Magicite clear")
    };

    public string Scope => Loot ? DdhLanguage.Text("四宫 · 挖宝 / 练级","All · Hoard / leveling") :
        Area == 2 ? DdhLanguage.Text("天宫 · 登顶","Heaven · Climb") : DdhLanguage.Text("四宫 · 登顶","All · Climb");
}

public static class PresetCatalog
{
    public static PresetStyle[] Create()
    {
        static string T(string zh,string en) => DdhLanguage.Text(zh,en);
        return [
            new(Make(T("时间管理大师","Against the Clock"),
                T("时间宽裕就囤货，快超时就放开手脚。按本组剩余时间与预计用时的差值调整攻击强化和妖宫加速。富余 15 分钟留 2 个，5–15 分钟留 1 个，不足 5 分钟不再保留。时间不够时普通层提前使用，计时未知时留 1 个。首领层优先使用。\n金箱溢出时刷新攻防和妖宫加速。","Save supplies when ahead. Keep two Strength and PT Haste with 15+ minutes to spare, one with 5–15 or no timer, none below 5. If behind, use them before combat. Spend on boss floors.\nGold overflow: Strength, Steel, PT Haste."),
                Clock),0,4,11,5,1,5) { Feature=PresetFeature.Timing },
            new(Make(T("残血战神","Last Stand"),
                T("血线越低，越舍得用。普通层战斗中血量降到 60% 时尝试补防御，保留 1 个。降到 40% 且自动恢复药都用不了时可用最后一个，并尝试天宫石化、妖宫宿命或 U 宫大漩涡。大漩涡仍需自身仇恨怪至少 3 只。\n金箱溢出时可提前补防御。","At 60% HP in combat, use Steel while keeping one. At 40% with no ready auto-potion, spend the last one and try Petrification, Poisonfruit or Storms. Storms still needs three enemies on you.\nGold overflow can refresh Steel."),
                LastStand,85,70),0,1,3,3,2,4) { Feature=PresetFeature.Rescue },
            new(Make(T("玻璃大炮","Glass Cannon"),
                T("适合地下偏移跑图。进战优先强化攻击，妖宫同时用加速。普通层防御留给即将主动攻击或已经惹上的远程怪。首领层开放攻防。近战或地面跑图需谨慎。\n金箱溢出时刷新攻防和妖宫加速。","For below-floor runs. Spend Strength and PT Haste in combat. On normal floors Steel is for ranged enemies you are about to pull or already fighting. Use both buffs on bosses. Risky at ground level.\nGold overflow: Strength, Steel, PT Haste."),
                Cannon),0,1,2,2,5,1) { Feature=PresetFeature.Burst },
            new(Make(T("赌狗永不为奴","One More Coffer"),
                T("赌的是下一只箱子。挖宝或练级优先增加下一层宝箱，普通层开门前用提高掉落。禁用减少敌人，不改变敌人。不开启额外宝箱选项，想摸哪些箱子请在「寻宝」页选择。\n金箱溢出时刷新攻防。","For hoards and leveling. Prioritize more coffers next floor and Fortune before passage opens on normal floors. No Flight or Alteration. Choose the coffer types yourself under Loot.\nGold overflow: Strength and Steel."),
                Loot,45,75,true),0,1,4,3,2,2,true) { Feature=PresetFeature.Loot },
            new(Make(T("召唤师体验卡","Let the Primals Handle It"),
                T("天宫限定。普通层从 71 层起魔石总数至少 2 枚就积极清场，91 层起不再保留。奥丁留给 90 层温罗，没有奥丁就尝试普通魔石。石化敌人和魔石同层互斥。\n金箱溢出时刷新攻防。","Heaven-on-High. From floor 71, use normal magicite when carrying at least two stones. Spend freely from 91. Save Odin for Onra on 90. Use a normal stone if needed. Petrification and magicite share a group.\nGold overflow: Strength and Steel."),
                Summon),2,2,104,4,4,3) { Feature=PresetFeature.Magicite }
        ];
    }

    private static StrategyPreset Make(string name,string description,System.Action<List<ItemRule>> create,
        int dungeonHp=75,int generalHp=50,bool loot=false)
    {
        var rules = new List<ItemRule>();
        create(rules);
        int[] modes=loot ? [1,7,5,9] : [4,6,8];
        var all=modes.SelectMany(m=>rules.Select(r=>r with {Mode=m})).ToArray();
        return new StrategyPreset(System.Math.Max(6,StrategyBook.ShareVersion(all)),name,dungeonHp,generalHp,false,all) { Description=description };
    }

    private static ItemRule R(int slot,ItemTrigger trigger,int priority=5,int keep=0,int area=0,
        int first=1,int last=199,RunGate gate=RunGate.None,int group=0) =>
        new(area,0,first,area>1 ? System.Math.Min(last,99) : last,slot,keep,trigger,priority)
        { Situation=gate,UseGroup=group };

    private static void Refresh(List<ItemRule> list,int area,params int[] slots)
    {
        foreach (int slot in slots)
            list.Add(R(slot,ItemTrigger.GoldOverflow,5,keep:2,area:area));
    }

    private static void Cleanse(List<ItemRule> list)
    {
        // Avoid using the last Serenity for harmless penalties while underground.
        foreach(var kind in new[]{ThreatKind.Unavoidable,ThreatKind.Nearby})
        {
            var threat = new ThreatFilter(kind,false);
            list.Add(R(10,ItemTrigger.ItemPenalty,9) with { Threat=threat });
            list.Add(R(10,ItemTrigger.Combination,7,1) with
            {
                Threat=threat,Combination=new(CombinationMode.Any,
                    FloorMask.Gloom|FloorMask.HpPenalty|FloorMask.AbilityPenalty,FloorMask.ItemPenalty|FloorMask.Haste,1)
            });
        }
    }

    private static void Clock(List<ItemRule> list)
    {
        foreach (var (slot,area) in new[]{(2,0),(11,4)})
        {
            list.Add(R(slot,ItemTrigger.Boss,9,area:area));
            list.Add(R(slot,ItemTrigger.Combat,7,2,area,gate:RunGate.Ahead15));
            list.Add(R(slot,ItemTrigger.Combat,7,1,area,gate:RunGate.Ahead5));
            list.Add(R(slot,ItemTrigger.Combat,7,0,area,gate:RunGate.Last5));
            list.Add(R(slot,ItemTrigger.Floor,7,0,area,gate:RunGate.Behind));
            list.Add(R(slot,ItemTrigger.Combat,1,1,area)); // no timer
        }
        list.Add(R(3,ItemTrigger.Boss,7));
        list.Add(R(3,ItemTrigger.Combat,5,1));
        list.Add(R(102,ItemTrigger.Floor,7,area:3,gate:RunGate.Behind));
        list.Add(R(102,ItemTrigger.Boss,5,area:3));
        list.Add(R(102,ItemTrigger.Floor,9,area:4,gate:RunGate.Behind,group:1));
        list.Add(R(101,ItemTrigger.Emergency,7,area:4,group:1));
        list.Add(R(103,ItemTrigger.Boss,7,1,4));
        list.Add(R(103,ItemTrigger.Boss,9,0,4,99,99));
        Cleanse(list);
        Refresh(list,0,2,3);
        Refresh(list,4,11);
    }

    private static void LastStand(List<ItemRule> list)
    {
        list.Add(R(3,ItemTrigger.Boss,9));
        list.Add(R(3,ItemTrigger.Combat,9,gate:RunGate.Critical));
        list.Add(R(3,ItemTrigger.Combat,7,1,gate:RunGate.Hp60));
        list.Add(R(14,ItemTrigger.Boss,9));
        list.Add(R(14,ItemTrigger.Combat,9,gate:RunGate.Hp60));
        list.Add(R(14,ItemTrigger.Default,5,1));
        list.Add(R(12,ItemTrigger.Emergency,9,area:3,gate:RunGate.Critical));
        list.Add(R(12,ItemTrigger.Emergency,7,1,3));
        list.Add(R(15,ItemTrigger.Floor,9,area:2,gate:RunGate.Critical,group:1));
        foreach (var id in new[]{101,102,103,104})
        {
            list.Add(R(id,ItemTrigger.Floor,7,id==104?1:0,2,gate:RunGate.Critical,group:1));
            list.Add(R(id,ItemTrigger.Boss,id==104?9:5,area:2,first:90,last:90,group:1));
        }
        list.Add(R(101,ItemTrigger.Floor,9,area:4,gate:RunGate.Critical,group:1));
        list.Add(R(102,ItemTrigger.Emergency,7,area:4,gate:RunGate.Critical,group:1));
        list.Add(R(103,ItemTrigger.Boss,9,1,4));
        list.Add(R(103,ItemTrigger.Boss,9,0,4,99,99));
        Cleanse(list);
        Refresh(list,0,3);
    }

    private static void Cannon(List<ItemRule> list)
    {
        list.Add(R(2,ItemTrigger.Combat,9));
        list.Add(R(2,ItemTrigger.Boss,9));
        list.Add(R(11,ItemTrigger.Combat,9,area:4));
        list.Add(R(11,ItemTrigger.Boss,9,area:4));
        list.Add(R(3,ItemTrigger.Boss,9));
        list.Add(R(3,ItemTrigger.Floor,7) with {Threat=new(ThreatKind.Unavoidable,false)});
        list.Add(R(102,ItemTrigger.Floor,7,area:3));
        list.Add(R(102,ItemTrigger.Boss,7,area:3));
        list.Add(R(103,ItemTrigger.Boss,5,1,3));
        list.Add(R(103,ItemTrigger.Boss,9,0,3,99,99));
        list.Add(R(101,ItemTrigger.Boss,5,1,3) with {WhenOwned=new(103,0)});
        list.Add(R(101,ItemTrigger.Boss,7,0,3,99,99) with {WhenOwned=new(103,3)});
        Cleanse(list);
        list.Add(R(10,ItemTrigger.DamagePenalty,7) with {Threat=new(ThreatKind.Unavoidable,false)});
        Refresh(list,0,2,3);
        Refresh(list,4,11);
    }

    private static void Loot(List<ItemRule> list)
    {
        list.Add(R(4,ItemTrigger.Floor,9));
        list.Add(R(8,ItemTrigger.Floor,7,gate:RunGate.PassageClosed));
        list.Add(R(5,ItemTrigger.Never,0));
        list.Add(R(2,ItemTrigger.Combat,5));
        list.Add(R(3,ItemTrigger.Combat,5) with { Threat=new(ThreatKind.Engaged,false) });
        list.Add(R(3,ItemTrigger.Boss,7));
        list.Add(R(10,ItemTrigger.ItemPenalty,9));
        list.Add(R(10,ItemTrigger.Gloom,7,1) with { Threat=new(ThreatKind.Nearby,false) });
        Refresh(list,0,2,3);
    }

    private static void Summon(List<ItemRule> list)
    {
        // A single party-wide clear per floor, including overcap paths.
        list.Add(R(104,ItemTrigger.Boss,9,1,2,1,89,group:1));
        list.Add(R(104,ItemTrigger.Boss,9,0,2,90,90,group:1));
        list.Add(R(104,ItemTrigger.Floor,7,0,2,91,99,RunGate.PassageClosed,1));
        foreach (int id in new[]{101,102,103})
        {
            list.Add(R(id,ItemTrigger.Emergency,7,area:2,last:70,gate:RunGate.PassageClosed,group:1));
            list.Add(R(id,ItemTrigger.Floor,9,0,2,71,89,RunGate.PassageClosed,1) with {Stock=new(100,2,3)});
            list.Add(R(id,ItemTrigger.Boss,7,0,2,90,90,group:1) with { Stock=new(104,0,0) });
            list.Add(R(id,ItemTrigger.Floor,9,0,2,91,99,RunGate.PassageClosed,1));
        }
        list.Add(R(15,ItemTrigger.Emergency,5,0,2,1,90,RunGate.PassageClosed,1));
        list.Add(R(15,ItemTrigger.Floor,5,0,2,91,99,RunGate.PassageClosed,1));
        list.Add(R(10,ItemTrigger.MagicitePenalty,9,0,2,71,99) with {Stock=new(100,1,3)});
        list.Add(R(10,ItemTrigger.ItemPenalty,7,0,2,71,99) with {Threat=new(ThreatKind.Nearby,false)});
        foreach(int slot in new[]{2,3})
            list.Add(R(slot,ItemTrigger.Boss,7,0,2,90,90) with {Stock=new(104,0,0)});
        // Preserve default timing outside the level 90 Odin fallback.
        foreach(int slot in new[]{2,3}) list.Add(R(slot,ItemTrigger.Default,area:2));
        Refresh(list,2,2,3);
    }
}
