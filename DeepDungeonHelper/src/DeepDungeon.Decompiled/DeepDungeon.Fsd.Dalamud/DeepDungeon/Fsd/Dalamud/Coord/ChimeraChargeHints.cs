#nullable enable
using System;
using System.Collections.Generic;
using BossMod;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

// Keep inferred attacks separate from native hints. A generic damage prediction
// (for example a raidwide) never implies that the player should run away.
internal sealed class ChimeraChargeHints
{
    private const uint Cold = 31855, Thunder = 31856;
    private ulong _boss;
    private uint _charge;
    private DateTime _land, _first, _second;
    private bool _landed, _voiceOneDone, _modelSeen, _targeted;

    internal void Reset()
    {
        _boss = 0;
        _charge = 0;
        _land = _first = _second = default;
        _landed = _voiceOneDone = _modelSeen = _targeted = false;
    }

    private void Land(DateTime now)
    {
        _landed = true;
        _land = now;
        _first = now.AddSeconds(2.4);
        _second = now.AddSeconds(5.5);
    }

    // MechanicSession dispatches these on the world update thread, before Capture.
    internal void Effect(ulong caster, uint oid, uint action, DateTime now)
    {
        // When the cast snapshot was skipped, the real charge effect still
        // identifies the order and the landing time. Ignore helpers here.
        if (oid == 15772 && caster != 0 && action is Cold or Thunder &&
            (_boss != caster || _charge != action || now > _land.AddSeconds(7)))
        {
            Reset();
            _boss = caster;
            _charge = action;
            Land(now);
            return;
        }
        if (_charge == 0 || (caster != _boss && oid != 9020)) return;
        if (action == _charge && caster == _boss && !_voiceOneDone)
        {
            if (!_modelSeen) Land(now);
            return;
        }
        if (action is not (31853 or 31854 or 32806 or 32807)) return;
        bool ram = action is 31854 or 32807;
        if (ram == (_charge == Cold))
        {
            if (_voiceOneDone) return;
            _landed = _voiceOneDone = true;
            _second = now.AddSeconds(3.1);
        }
        else Reset();
    }

    internal EncounterPlanningSnapshot Adapt(EncounterPlanningSnapshot s, Actor boss, Actor player, AIHints hints, bool solo)
    {
        var cast = boss.CastInfo;
        bool tether = (boss.Tether.ID is 1 or 57 && boss.Tether.Target == player.InstanceID) ||
                      (player.Tether.ID is 1 or 57 && player.Tether.Target == boss.InstanceID);
        uint action = cast is { EventHappened:false } ? cast.Action.ID : 0;
        return Update(s,action,cast?.RemainingTime ?? 0,cast?.TargetID ?? 0,player.InstanceID,
            hints.PredictedDamage,tether,solo,boss.ModelState.ModelState);
    }

    internal EncounterPlanningSnapshot Update(EncounterPlanningSnapshot s, uint cast, float remaining,
        ulong target, ulong player, List<AIHints.DamagePrediction> damage, bool tether=false, bool solo=false,
        byte model=0)
    {
        if (s.EncounterId != _boss || s.BossDead) Reset();
        if (s.BossDead) return s;
        var now = s.CapturedAt;
        remaining = float.IsFinite(remaining) ? Math.Clamp(remaining,0,10) : 0;
        var finish = now.AddSeconds(remaining);
        if (s is not { Territory:1103, BossOID:15772 }) return s;
        var center = new WPos(s.BossPosition.X,s.BossPosition.Z);
        if (cast is Cold or Thunder && !_landed)
        {
            if (_charge != cast) Reset();
            _boss = s.EncounterId;
            _charge = cast;
            _land = finish;
            bool explicitTarget = target != 0 && target != 0xE0000000 && target != _boss;
            if (explicitTarget) _targeted = target == player;
            else
            {
                _targeted |= tether || solo;
                foreach (var d in damage)
                    if (d.Players[0] && Math.Abs((d.Activation-finish).TotalSeconds) <= 1)
                        _targeted = true;
            }
            // The tether requires 15m. Give the planner a little margin and
            // let it choose a reachable side when retreating radially hits the wall.
            return _targeted ? Add(s,new SDCircle(center,15.6f),finish) : s;
        }
        if (_charge == 0) return s;
        if (cast != 0 && cast != _charge || now < _land.AddSeconds(-0.65) || now > _land.AddSeconds(7))
        {
            Reset();
            return s;
        }
        // A missing cast flag in the last few frames is not a landing.
        // Keep the stretch until the scheduled impact or actual effect/model.
        if (!_landed && now < _land && model != (_charge == Cold ? 4 : 5))
            return _targeted ? Add(s,new SDCircle(center,15.6f),_land) : s;
        if (!_landed) Land(_land);
        if (!_modelSeen && !_voiceOneDone && model == (_charge == Cold ? 4 : 5))
        {
            _modelSeen = true;
            Land(now);
        }
        if (now > _second.AddSeconds(0.35)) { Reset(); return s; }
        // The bundled component may advertise only the second shape following
        // a model change. Replace just this pair; preserve orbs and all unrelated hazards.
        var list = new List<EncounterHazard>(s.Hazards.Length+2);
        foreach (var h in s.Hazards)
        {
            if (h.Shape is SDCircle circle && Math.Abs(circle.Radius-9)<0.05f &&
                (circle.Center-center).LengthSq()<1f) continue;
            if (h.Shape is SDDonut ring && Math.Abs(ring.Distance(center)-8)<0.1f) continue;
            list.Add(h);
        }
        void Voice(bool ram, DateTime at)
        {
            ShapeDistance zone = ram ? new SDCircle(center,9.5f) : new SDDonut(center,7.5f,40);
            list.Add(new(zone, at < now ? now : at, EncounterHazardKind.Impact, _boss));
        }
        if (!_voiceOneDone && now <= _first.AddSeconds(0.15)) Voice(_charge==Cold,_first);
        Voice(_charge==Thunder,_second);
        list.Sort((x,y)=>x.Activation.CompareTo(y.Activation));
        return s with { Hazards=list.ToArray() };
    }

    private static EncounterPlanningSnapshot Add(EncounterPlanningSnapshot s, ShapeDistance shape, DateTime at)
    {
        var hazards = new EncounterHazard[s.Hazards.Length+1];
        s.Hazards.CopyTo(hazards,0);
        hazards[^1] = new(shape,at,EncounterHazardKind.Impact,s.EncounterId);
        Array.Sort(hazards,(a,b)=>a.Activation.CompareTo(b.Activation));
        return s with { Hazards=hazards };
    }
}
