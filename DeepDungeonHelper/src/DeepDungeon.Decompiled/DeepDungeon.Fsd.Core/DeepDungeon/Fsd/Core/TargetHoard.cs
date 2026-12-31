#nullable enable
using System;
using System.Collections.Generic;

namespace DeepDungeon.Fsd.Core;

// Only tiered, unappraised sacks. Rare drops and ordinary chests never advance a target.
public sealed record HoardBand(uint Dungeon, uint Item, int First, int Last, string Zh, string En)
{
    private static readonly IReadOnlyList<HoardBand>[] ByArea =
    [
        Array.Empty<HoardBand>(),
        [new(1,16170,1,50,"铜饰宝藏","Bronze-trimmed Sack"),
         new(1,16171,51,100,"铁饰宝藏","Iron-trimmed Sack"),
         new(1,16172,101,150,"银饰宝藏","Silver-trimmed Sack"),
         new(1,16173,151,200,"金饰宝藏","Gold-trimmed Sack")],
        [new(2,23223,1,30,"白银宝藏","Silver-haloed Sack"),
         new(2,23224,31,70,"黄金宝藏","Gold-haloed Sack"),
         new(2,23225,71,100,"白金宝藏","Platinum-haloed Sack")],
        [new(3,38945,1,30,"银辉宝藏","Bronze-tinged Sack"),
         new(3,38946,31,70,"金辉宝藏","Silver-tinged Sack"),
         new(3,38947,71,100,"铂辉宝藏","Gold-tinged Sack")],
        [new(4,47104,1,30,"银光宝藏","Sack of Silvered Light"),
         new(4,47105,31,70,"金光宝藏","Sack of Gilded Light"),
         new(4,47106,71,100,"铂光宝藏","Sack of Platinum Light")]
    ];

    public static IReadOnlyList<HoardBand> For(uint dungeon) => ByArea[dungeon is >=1 and <=4 ? dungeon : 0];
    public static HoardBand? Find(uint dungeon, uint item)
    {
        foreach (var band in For(dungeon)) if (band.Item==item) return band;
        return null;
    }

    public static int Bit(int entry) => entry is >=1 and <=71 && entry%10==1 ? 1 << (entry/10) : 0;
    public int EntryMask
    {
        get
        {
            int mask=0;
            foreach (int e in SpeedLevelingPolicy.GetEntryFloors(Dungeon))
                if (e+9<=Last) mask|=Bit(e);
            return mask;
        }
    }
    public int Highest(int available) => Pick(EntryMask,available);
    public static int Pick(int allowed,int available)
    {
        int mask=available & allowed;
        for (int i=71;i>=1;i-=10) if ((mask & Bit(i))!=0) return i;
        return 0;
    }

    public bool ValidSet(int entry) => entry>=1 && entry%10==1 && entry+9L<=Last;
    public bool Collects(int entry) => ValidSet(entry) && entry>=First;
    public int FirstEntry => Highest(EntryMask);
}

// Positive quantity takes precedence over loop count. With both at zero, repeat indefinitely.
public sealed record TargetHoard(uint Item, int Quantity, int Rounds)
{
    public const int Max=99999;
    public bool Valid(uint area) => HoardBand.Find(area,Item)!=null && Quantity is >=0 and <=Max &&
        Rounds is >=0 and <=Max && (Quantity==0 || Rounds==0);

    public static FarmingSessionDecision Decide(FarmingPlan plan, in FarmingAttemptResult result)
    {
        int entry=result.EntryFloor;
        var band=HoardBand.Find(plan.DungeonId,plan.Target?.Item??0);
        if (plan.Mode!=FarmingMode.Hoard || plan.SaveUse!=SaveUse.Create || band==null ||
            plan.Target?.Valid(plan.DungeonId)!=true || plan.IsSavedClimb || plan.EmergencyTakeover ||
            !band.ValidSet(entry) || result.Aborted || result.DutyFailed || !result.DutyCompleted ||
            result.InactivityExpelled || plan.StopAfterFloor.HasValue || plan.HoldAfterClear || plan.HoldOnFailure)
            return new(false,entry,false,false,"定向挖宝未确认正常通关，停止并保留存档。");
        if (entry+9==band.Last) return new(true,band.FirstEntry,true,false,"");
        return new(false,entry+10,false,false,"");
    }

    public static bool ValidCompletionRow(FarmingPlan plan,IReadOnlyList<SaveSlotSnapshot> rows,int slot,int entry)
    {
        if (slot is <0 or >1 || rows.Count!=2 || rows[0].Index!=0 || rows[1].Index!=1 ||
            plan.Mode!=FarmingMode.Hoard || plan.EmergencyTakeover || plan.Target?.Valid(plan.DungeonId)!=true ||
            plan.TargetBand is not { } band || !band.ValidSet(entry) || entry+9!=band.Last || plan.SaveUse!=SaveUse.Create) return false;
        var row=rows[slot];
        if (row.Empty || string.IsNullOrWhiteSpace(row.Progress) || string.IsNullOrWhiteSpace(row.RowFingerprint)) return false;
        return band.Last==plan.MaxFloor ? row.StartFloor==band.Last : row.StartFloor==band.Last+1 && row.Enterable;
    }

}
