#nullable enable
using System;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

// Both renderers receive the same display snapshot. Timers measure observed time on a floor.
internal sealed record FloorPanel(int Floor, int First, string[] Times, string[] Effects, int Active,
    string Respawn, string Traps, string Passage, bool Open, int Aggro)
{
    internal string TimeAt(int index) => $"{First + index:000}   {Times[index]}";
    internal bool IsCurrent(int index) => First + index == Floor;
    internal bool Enabled(int index) => (Active & (1 << index)) != 0;
}

internal sealed class FloorPanelTracker
{
    private readonly long[] _elapsed = new long[10];
    private uint _dungeon;
    private int _floor, _nextEffects, _carried;
    private long _last = -1;
    private static readonly string[] Zh = ["增加宝箱","减少敌人","改变敌人","咒印解除","全景","提高掉落"];
    private static readonly string[] En = ["Affluence","Flight","Alteration","Safety","Sight","Fortune"];

    // Nominal respawn intervals by floorset, cross-checked with NecroLens DeepDungeonContentInfo.
    internal static int Interval(uint area, int floor)
    {
        if (DeepDungeonFloorClassifier.Classify(area,floor) != DeepDungeonFloorKind.Mob) return 0;
        return area switch
        {
            1 => floor switch { <= 10 => 40, >= 151 => 300, >= 101 => 90, >= 91 or >= 41 and <= 50 => 120, _ => 60 },
            2 or 3 or 4 => floor <= 30 ? 60 : 600,
            _ => 0
        };
    }

    internal void Pause() => _last = -1;
    internal void Reset()
    {
        _last = -1;
        _floor = _nextEffects = _carried = 0;
        Array.Clear(_elapsed);
    }

    internal static string Time(long seconds) => $"{seconds/60:00}:{seconds%60:00}";
    internal FloorPanel Sample(uint area, int floor, int progress, int effects, int aggro, long now)
    {
        int first = (floor-1)/10*10+1, index = floor-first;
        if (_dungeon != area || _floor > floor || _floor < first) Reset();
        if (floor != _floor)
        {
            _carried = _floor > 0 && floor == _floor+1 ? _nextEffects : 0;
            _nextEffects = 0;
            _dungeon = area;
            _floor = floor;
            Pause();
        }
        if (_last >= 0) _elapsed[index] += Math.Max(0, now-_last);
        _last = now;
        _nextEffects |= effects & 7;
        int active = _carried | (effects & ~7);
        string[] times = new string[10];
        for (int i=0;i<10;i++) times[i] = i == index || _elapsed[i] > 0 ? Time(_elapsed[i]/1000) : "--:--";
        int interval = Interval(area,floor);
        string remaining = interval == 0 ? "—" : "~"+Time(interval - _elapsed[index]/1000 % interval);
        string trap = interval == 0 ? "—" : (active & 8)!=0 ? L10n.Text("解除","Off") :
            (active & 16)!=0 ? L10n.Text("可见","Visible") : L10n.Text("活跃","Active");
        string passage = interval == 0 ? "—" : progress >= 11 ? L10n.Text("开启","Open") :
            L10n.Text("关闭","Closed") + (progress > 0 ? $" ~{(progress-1)*10}%" : "");
        return new(floor,first,times,L10n.Labels(Zh,En),active,remaining,trap,passage,progress>=11,aggro);
    }
}
