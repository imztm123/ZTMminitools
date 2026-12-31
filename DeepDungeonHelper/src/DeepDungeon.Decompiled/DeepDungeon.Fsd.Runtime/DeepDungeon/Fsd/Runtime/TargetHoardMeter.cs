#nullable enable
using System;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Runtime;

internal enum SackCheck { Pending, Confirmed, Unsafe }

// Receipt is scoped to exactly one ten-floor set. Acquisition events may be
// late, duplicated or absent. Only the change in this item in loaded bags counts.
internal sealed class TargetHoardMeter
{
    public uint Item { get; private set; }
    public int? Before { get; private set; }
    public int? After { get; private set; }
    public int Observed { get; private set; }
    public int? Delta { get; private set; }
    private long? _waiting, _stable;
    internal bool Bind(uint item,int? stock)
    {
        if (stock is not >=0 || item==0 || Delta!=null) return false;
        if (Before!=null) return Item==item && Before==stock;
        Item=item;
        Before=stock;
        return true;
    }

    internal void Observe(int count) => Observed=Math.Max(Observed,count);

    internal SackCheck Sample(uint item,int? stock,long now)
    {
        if (Before==null || Item!=item) return SackCheck.Unsafe;
        if (Delta.HasValue) return SackCheck.Confirmed;
        _waiting??=now;
        if (now<_waiting || now-_waiting>20000) return SackCheck.Unsafe;
        if (stock is not >=0) { _stable=null; return SackCheck.Pending; }
        if (stock!=After || _stable==null)
        {
            After=stock;
            _stable=now;
            return SackCheck.Pending;
        }
        int diff=stock.Value-Before.Value;
        if (diff<0 || diff<Observed || now-_stable<1200 || diff==0 && now-_waiting<5000)
            return SackCheck.Pending;
        // If an observed pickup count is available, unrelated additions must
        // not satisfy the stop threshold. Wait for a consistent receipt.
        if (Observed>0 && diff!=Observed || diff>99) return SackCheck.Unsafe;
        Delta=diff;
        return SackCheck.Confirmed;
    }
}
