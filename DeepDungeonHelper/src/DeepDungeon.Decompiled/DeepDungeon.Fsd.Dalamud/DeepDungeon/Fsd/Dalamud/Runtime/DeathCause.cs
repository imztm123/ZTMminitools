#nullable enable
using System;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal sealed record DeathCause(string Monster, string Skill, uint ActionId, long At)
{
    internal static string Line(DeathCause? cause) => cause == null
        ? L10n.Text("死因：未捕获到击杀来源，可能为坠落或环境伤害。\n", "Cause: source not captured (possible fall or environmental damage).\n")
        : L10n.Text($"死因：被{cause.Monster}的「{cause.Skill}」击杀\n",
            $"Cause: killed by {cause.Monster} with {cause.Skill}.\n");
}

// Correlate only direct, target-side damage with a lethal HP edge. Store IDs,
// never actor display names, player identities or chat text.
internal readonly record struct DamageHit(uint Monster, uint Skill, long At, int Damage);

internal sealed class DeathEvidence
{
    private uint _hp, _player;
    private DamageHit _last;
    private long _total, _first;
    private const int MaxAge = 2000;
    internal void Reset() { _hp = _player = 0; ClearHits(); }
    private void ClearHits() { _last = default; _total = _first = 0; }

    internal static int Damage(ulong effect)
    {
        byte flags = (byte)(effect >> 40);
        if ((byte)effect is not (3 or 5 or 6) || (flags & 0x80) != 0) return 0;
        return (int)(effect >> 48) + ((flags & 0x40) == 0 ? 0 : (int)((effect >> 32) & 255) << 16);
    }

    internal void Hit(uint player, bool hostile, uint nameId, uint action, int damage, long now)
    {
        if (_hp == 0 || _player != player || player == 0 || damage <= 0 || now < _last.At) return;
        if (_total == 0 || now - _first > MaxAge) { _first=now; _total=0; }
        _total += damage;
        _last = new(hostile ? nameId : 0, action, now, damage);
    }

    internal DamageHit? Observe(uint player, uint hp, bool dead, long now)
    {
        if (_player != player) Reset();
        bool lethal = dead && _hp > 0 && _last.Monster != 0 && _last.Skill != 0 &&
            now >= _last.At && now - _first <= MaxAge && _total >= _hp && _total - _last.Damage < _hp;
        DamageHit? result = lethal ? _last : null;
        if (dead || hp != _hp || now - _first > MaxAge) ClearHits();
        _player = player;
        _hp = dead ? 0 : hp;
        return result;
    }

    internal static DeathCause? Resolve(DamageHit? hit, Func<uint,string?> monster, Func<uint,string?> skill)
    {
        if (hit is not { } h) return null;
        try
        {
            var name = monster(h.Monster)?.Trim();
            var action = skill(h.Skill)?.Trim();
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(action)) return null;
            return new(name, action, h.Skill, h.At);
        }
        catch { return null; }
    }
}
