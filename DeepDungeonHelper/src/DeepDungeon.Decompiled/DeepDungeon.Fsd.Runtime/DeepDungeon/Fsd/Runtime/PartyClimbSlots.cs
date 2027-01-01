#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Runtime;

// One bit per ten-floor set. Slot numbers and fingerprints stay on this client.
internal readonly record struct PartyClimbSlots(int Floors,int Ambiguous)
{
    internal int Highest => Floors==0 ? 0 : 1+10*BitOperations.Log2((uint)Floors);
    internal static int Bit(int entry) => entry is >=1 and <=191 && entry%10==1 ? 1<<((entry-1)/10) : 0;

    internal PartyClimbSlots Intersect(PartyClimbSlots other)
    {
        int common=Floors & other.Floors;
        return new(common,(Ambiguous|other.Ambiguous)&common);
    }

    internal static PartyClimbSlots Choices(IReadOnlyList<SaveSlotSnapshot> rows,int max,int floor,int slot)
    {
        if (rows.Count!=2 || rows[0].Index!=0 || rows[1].Index!=1 ||
            slot is < -1 or >1 || max is not (100 or 200) ||
            (floor!=0 && (Bit(floor)==0 || floor>=max))) return default;
        int mask=0, duplicates=0;
        foreach (var row in rows)
        {
            if (slot>=0 && row.Index!=slot || row.Empty || row.StartFloor>=max ||
                floor!=0 && row.StartFloor!=floor || !row.Enterable || string.IsNullOrWhiteSpace(row.Progress)) continue;
            int bit=Bit(row.StartFloor);
            duplicates|=mask&bit;
            mask|=bit;
        }
        return new(mask,duplicates);
    }

    internal bool TrySelect(out int entry,out string error)
    {
        entry=Highest;
        error=entry==0 ? L10n.Text("没有全队共同可用的存档层段，请核对进度和职业。已保留存档。",
            "No common save floor. Check progress and jobs. Saves kept.") :
            (Ambiguous&Bit(entry))!=0 ? L10n.Text($"第 {entry} 层存在同层双档。请有双档的队员指定槽位后全队重试。",
            $"Two saves start at F{entry}. Choose the intended slot and restart the party check.") : "";
        return error.Length==0;
    }

    internal string Encode()=>FormattableString.Invariant($"{Floors:X5}.{Ambiguous:X5}");

    internal static bool Read(string s,int max,out PartyClimbSlots slots)
    {
        slots=default;
        if (max is not (100 or 200) || s.Length!=11 || s[5]!='.' ||
            !int.TryParse(s.AsSpan(0,5),NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out int mask) ||
            !int.TryParse(s.AsSpan(6),NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out int amb) ||
            mask<=0 || mask>=1<<(max/10) || (amb&~mask)!=0 ||
            BitOperations.PopCount((uint)mask)+BitOperations.PopCount((uint)amb)>2) return false;
        slots=new(mask,amb);
        return slots.Encode()==s;
    }
}
