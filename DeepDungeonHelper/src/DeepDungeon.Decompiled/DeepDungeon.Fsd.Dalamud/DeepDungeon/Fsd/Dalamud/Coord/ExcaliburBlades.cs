#nullable enable
using System;
using BossMod;
using BossMod.Endwalker.DeepDungeon.EurekaOrthos.DD99Excalibur;

namespace DeepDungeon.Fsd.Dalamud.Coord;

// CN and Global ship a binary MechanicRuntime. Replace only its Steelstrike
// component, at phase entry, before the original can index an empty sword list.
// Lifetime follows the boss phase, including a new pull after a wipe.
internal sealed class ExcaliburBlades(DD99Excalibur module) : BossComponent(module)
{
    private readonly BladeWave _wave = new(module.Center);

    internal static object? Snapshot(BossModule? active)
    {
        if (active is DD99Excalibur boss)
            foreach (var c in boss.Components)
                if (c is ExcaliburBlades blades) return blades._wave.Diagnostic();
        return null;
    }

    internal static void Install(BossModule? active)
    {
        if (active is not DD99Excalibur boss) return;
        var components = boss.Components;
        for (int i = 0; i < components.Count; i++)
        {
            if (components[i] is ExcaliburBlades) return;
            var type = components[i].GetType();
            if (type.Name != "Steelstrike" || type.Namespace != typeof(DD99Excalibur).Namespace) continue;
            var blades = new ExcaliburBlades(boss);
            components[i] = blades;
            // Phase activation can coincide with the first cast.
            if (boss.PrimaryActor.CastInfo is { EventHappened: false } cast && cast.IsSpell())
                blades.OnCastStarted(boss.PrimaryActor, cast);
            return;
        }
    }

    public override void OnCastStarted(Actor caster, ActorCastInfo spell) =>
        _wave.Start(spell.Action.ID, spell.Rotation, Module.CastFinishAt(spell), caster.Position);

    public override void OnCastFinished(Actor caster, ActorCastInfo spell)
    {
        // A cast packet correction is reported as a finish followed by a start.
        // Do not cancel all the swords on a single early packet.
        if (spell.EventHappened || spell.RemainingTime <= 0.35f) _wave.Finish(spell.Action.ID);
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        if (_wave.Returning)
        {
            // Status updates can arrive before Paradoxum or in a different order than the swords.
            foreach (var sword in Module.WorldState.Actors)
                if (sword.OID == 0x3CFD && !sword.IsDestroyed && sword.FindStatus(2552u) is { } status)
                    _wave.ObserveSword(sword.Position, status.Extra);
        }
        _wave.Add(hints, actor.FindStatus(3410u).HasValue, actor.FindStatus(3411u).HasValue);
    }
}

internal sealed class BladeWave(WPos center)
{
    private Angle[] _angles = [];
    private ShapeDistance[] _lines = [];
    private DateTime _at;
    private bool _opening = true, _actual;
    private int _fire, _ice, _confirmed;
    private uint _forge;
    private ShapeDistance? _shape;
    private int _shapeMask;
    internal bool Returning { get; private set; }

    internal object? Diagnostic() => !Returning ? null : new
    {
        forge = _forge, activation = _at, live = _actual, fireMask = _fire, iceMask = _ice,
        confirmedMask = _confirmed, requiredMask = _shapeMask, count = _angles.Length,
        firstAngle = _angles.Length > 0 ? _angles[0].Rad : (float?)null
    };

    internal void Start(uint action, Angle rotation, DateTime finish, WPos? casterPosition = null)
    {
        switch (action)
        {
            case 31333: // Caliburni. First volley faces forward, later volleys are 120 degrees apart.
                _angles = new Angle[_opening ? 10 : 15];
                for (int i = 0; i < _angles.Length; i++)
                    _angles[i] = rotation + (_opening ? -45 + i * 10 : -20 + i % 5 * 10 + i / 5 * 120).Degrees();
                _fire = _ice = _confirmed = 0;
                _forge = 0;
                Prepare(false, finish);
                break;
            case 32701 or 31353 when _angles.Length != 0:
                // Advance only when the blades return, never on a repeated cast update.
                _opening = false;
                // Thermal Divide is immediately followed by the opening return.
                // The elemental return comes after Paradoxum AND a forge. F99
                // replay: +13.36s from Paradoxum, +6.22s from Frostforge.
                // Aim early until we have the real 2s sword casts.
                if (!Returning) Prepare(true, finish.AddMilliseconds(action == 32701 ? 3400 : 12500));
                break;
            case 31329 or 31330:
                _forge = action;
                if (Returning && !_actual) _at = finish.AddSeconds(5.5);
                break;
            case 31334 when !Returning:
            case 31335 or 31336 or 31337 when Returning:
                // Actual charge casts supersede the forecast. Retain the earliest impact.
                if (!_actual || finish < _at) _at = finish;
                _actual = true;
                if (Returning)
                {
                    int extra = action switch { 31336 => 0x219, 31337 => 0x21A, _ => 0 };
                    // Charge rotations may be shared/default. Associate the actual
                    // spell with its own launch point, including neutral blades.
                    if (casterPosition is { } at) ObserveSword(at, extra, confirmed: true);
                    else Observe(rotation, extra, confirmed: true);
                }
                break;
        }
    }

    private void Prepare(bool returning, DateTime at)
    {
        Returning = returning;
        _actual = false;
        _at = at;
        _shape = null;
        _shapeMask = 0;
        _lines = new ShapeDistance[_angles.Length];
        for (int i = 0; i < _angles.Length; i++)
            _lines[i] = new SDRect(center, _angles[i], 20, returning ? 20 : 0, 2);
    }

    internal void Finish(uint action)
    {
        if (action == 31334 && !Returning) _lines = [];
        if (action is 31335 or 31336 or 31337 && Returning)
        {
            _lines = [];
            _angles = [];
            _forge = 0;
            Returning = false;
        }
    }

    internal void ObserveSword(WPos position, int extra, bool confirmed = false)
    {
        var delta = position - center;
        // Live launches are at r=19.8m. A sword still at the centre or already
        // travelling must not reassign the element on another diameter.
        if (delta.LengthSq() is >= 256f and <= 576f)
            Observe(Angle.FromDirection(delta), extra, confirmed);
    }

    internal void Observe(Angle rotation, int extra, bool confirmed = false)
    {
        if (!Returning || (extra is not (0x219 or 0x21A) && !(confirmed && extra == 0))) return;
        // Returning blades span a diameter. Facing may reverse; compare axes modulo pi.
        for (int i = 0; i < _angles.Length; i++)
        {
            if (!(MathF.Abs(MathF.IEEERemainder(rotation.Rad - _angles[i].Rad, MathF.PI)) <= 3 * Angle.DegToRad)) continue;
            int bit = 1 << i;
            if (confirmed)
            {
                _confirmed |= bit;
                _fire &= ~bit;
                _ice &= ~bit;
            }
            else if ((_confirmed & bit) != 0) return;
            if (extra == 0x219) _fire |= bit;
            else if (extra == 0x21A) _ice |= bit;
            break;
        }
    }

    internal void Add(AIHints hints, bool fire, bool ice)
    {
        if (_lines.Length == 0) return;
        int desired = !Returning || fire == ice ? 0 :
            fire && _forge == 31329 ? _ice & ~_fire :
            ice && _forge == 31330 ? _fire & ~_ice : 0;
        if (_shape == null || _shapeMask != desired)
        {
            _shapeMask = desired;
            _shape = desired == 0 ? new SDUnion(_lines) : new OneBlade(_lines, desired);
        }
        hints.AddForbiddenZone(_shape, _at, singleImpact: true);
    }

    // Positive only inside exactly one confirmed opposite blade and outside every
    // other blade. Keep the planner margin on both boundaries. No ordering at +/-pi.
    private sealed class OneBlade(ShapeDistance[] lines, int desired) : ShapeDistance
    {
        public override float Distance(in WPos p)
        {
            float nearest = float.PositiveInfinity, others = float.PositiveInfinity;
            for (int i = 0; i < lines.Length; i++)
            {
                float d = lines[i].Distance(p);
                if ((desired & (1 << i)) != 0 && d < nearest)
                {
                    others = MathF.Min(others, nearest);
                    nearest = d;
                }
                else others = MathF.Min(others, d);
            }
            return MathF.Min(-nearest, others);
        }
    }
}
