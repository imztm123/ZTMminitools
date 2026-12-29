namespace DeepDungeon.Fsd.Dalamud.Runtime;

// Plugin lifetime. Zone changes, duty transitions and run starts never reset this clock.
internal sealed class LocalNoticeClock
{
    internal const long Period = 2 * 60 * 60 * 1000;
    private bool _enabled = true;
    private long _next;
    internal static string Message => L10n.Text(
        "[深宫引路人] 本插件开源免费。欢迎加入 QQ 群 1141438784 交流反馈，或访问 Discord：https://discord.gg/9p9yw6bqPb",
        "[DDH] Deep Dungeon Helper is a free, open-source plugin. Join our QQ group 1141438784 or Discord: https://discord.gg/9p9yw6bqPb");

    internal bool Due(bool enabled, long now)
    {
        if (!_enabled && enabled) _next = now + Period;
        _enabled = enabled;
        return enabled && now >= _next;
    }

    internal bool Take(long now, bool blocked)
    {
        if (!_enabled || blocked || now < _next) return false;
        _next = now + Period;
        return true;
    }
}
