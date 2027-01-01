#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;
using BossMod;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

// Only immutable snapshot data and value copies cross from sampling into navigation.
internal sealed class BossCastWindows
{
    internal sealed record Frame(EncounterPlanningSnapshot Snapshot,int Generation,uint Action,ulong Target,
        DateTime End,float PlayerCast,Vector2[] Allies,Vector2[] Twisters,bool Resolved);
    internal bool CheckStationaryLanding { get; set; }
    internal Frame? Current { get; private set; }
    private int _generation;
    private ulong _received;
    private uint _receipt;
    private DateTime _receivedAt;
    private readonly List<Vector2> _actors=new();
    private readonly List<Vector2> _party=new();
    internal static bool Matches(uint dungeon,int floor,EncounterPlanningSnapshot? s) =>
        s is {BossDead:false,EncounterId:not 0,UsesDutyTerrain:false} &&
        ((dungeon==4 && floor==30 && s.Territory==1283 && s.BossOID==0x4609) ||
         (dungeon==4 && floor==90 && s.Territory==1289 && s.BossOID==18677) ||
         (dungeon==3 && floor==40 && s.Territory==1102 && s.BossOID==15645));

    internal void Reset()
    {
        Current=null;
        _receipt=0;
        _received=0;
    }

    internal void Effect(ulong actor,uint action,DateTime at)
    {
        if (action is not (44266 or 31468 or 31471) ||
            Current is not { } f || actor!=f.Snapshot.EncounterId || action!=f.Action) return;
        (_received,_receipt,_receivedAt)=(actor,action,at);
        if (action==44266) Current=null;
    }

    internal void Capture(WorldState world, EncounterPlanningSnapshot? snapshot,uint dungeon,byte floor)
    {
        if (!Matches(dungeon,floor,snapshot) || world.CurrentZone!=snapshot!.Territory ||
            world.Party.Player() is not { InCombat:true,IsDead:false } self ||
            world.Actors.Find(snapshot.EncounterId) is not {IsDestroyed:false,IsDead:false} boss ||
            boss.OID!=snapshot.BossOID)
        {
            Reset();
            return;
        }
        var cast=boss.CastInfo;
        float playerCast=self.CastInfo is { EventHappened:false } p ? Math.Max(0,p.RemainingTime) : 0;
        _actors.Clear();
        _party.Clear();
        if (dungeon==4 && floor==30)
        {
            if (snapshot.ChasingHazards.Length!=0) CollectAllies(world);
            ObserveChase(snapshot,self.InstanceID,playerCast,_party.ToArray());
            return;
        }
        if (dungeon==3 && (Current!=null || cast?.Action.ID is 31468 or 31471))
        {
            foreach(var a in world.Actors)
                if (a.OID==0x1E8910 && !a.IsDestroyed && a.EventState!=7)
                {
                    Vector2 point=new(a.Position.X,a.Position.Z);
                    if (!_actors.Contains(point)) _actors.Add(point);
                }
            CollectAllies(world);
        }
        Observe(snapshot,cast is {EventHappened:false} ? cast.Action.ID : 0,
            cast?.TargetID??0,cast?.RemainingTime??0,playerCast,_party.ToArray(),_actors.ToArray());
    }

    private void CollectAllies(WorldState world)
    {
        for(int i=1;i<4;i++)
            if (world.Party[i] is { IsDead:false,IsDestroyed:false } member)
                _party.Add(new(member.Position.X,member.Position.Z));
    }

    internal void ObserveChase(EncounterPlanningSnapshot s,ulong player,float playerCast,Vector2[] allies)
    {
        if (!Pt30ChaseRoute.Read(s,player,out var chase))
        {
            Current=null;
            return;
        }
        if (Current is not { } last || last.Snapshot.EncounterId!=s.EncounterId ||
            last.Target!=player || (s.CapturedAt-last.Snapshot.CapturedAt).TotalSeconds is <0 or >.5 ||
            !Pt30ChaseRoute.Read(last.Snapshot,player,out var before) || chase.Remaining>before.Remaining ||
            (chase.Remaining==before.Remaining && Math.Abs((chase.NextActivation-before.NextActivation).TotalSeconds)>.5))
            ++_generation;
        Current=new(s,_generation,chase.Remaining==8?Pt30ChaseRoute.First:Pt30ChaseRoute.Repeat,
            player,chase.NextActivation.AddSeconds((chase.Remaining-1)*chase.Interval),playerCast,allies,[],false);
    }

    internal void Observe(EncounterPlanningSnapshot s,uint action,ulong target,float remaining,
        float playerCast,Vector2[] allies,Vector2[] twisters)
    {
        var now=s.CapturedAt;
        var last=Current;
        if (last!=null && (last.Snapshot.EncounterId!=s.EncounterId || last.Snapshot.Territory!=s.Territory ||
            now<last.Snapshot.CapturedAt || (now-last.Snapshot.CapturedAt).TotalSeconds>.5)) last=null;
        Current=null;
        if (s.BossDead || !float.IsFinite(remaining+playerCast)) return;
        bool receipt=_received==s.EncounterId && _receipt!=0 && now>=_receivedAt &&
            (now-_receivedAt).TotalSeconds<1.5;
        if (action==0 || (receipt && action==_receipt && remaining<1))
        {
            // The object list and persistent circles can lag the cast. Never turn
            // a damage event, a cancelled cast or a stale target into a new tell.
            if (last is {Action:31468 or 31471} && (now-last.End).TotalSeconds is >= -0.18 and <= 1.20)
                Current=last with {Snapshot=s,PlayerCast=playerCast,Allies=allies,Twisters=twisters,Resolved=true};
            return;
        }
        if (!(s.Territory==1289 && action==44266 || s.Territory==1102 && action is 31468 or 31471) ||
            remaining is < -0.5f or > 10f) return;
        var end=now.AddSeconds(remaining);
        bool same=last!=null && last.Action==action && last.Target==target &&
            Math.Abs((end-last.End).TotalSeconds)<.65;
        if (remaining<=.01f)
        {
            if (last==null || last.Action!=action || last.Target!=target ||
                (now-last.End).TotalSeconds is < -.2 or > 1.2) return;
            end=last.End;
            same=true;
        }
        if (!same) ++_generation;
        Current=new(s,_generation,action,target,end,playerCast,allies,twisters,false);
    }

    internal static bool CanMove(Frame f,NavigationObservation o,float speed) => CanMove(f.Snapshot,o,speed);

    internal static bool CanMove(EncounterPlanningSnapshot s,NavigationObservation o,float speed)
    {
        var age=(o.At-s.CapturedAt).TotalSeconds;
        return age is >= -.01 and <= .25 && !s.BossDead && s.EncounterId!=0 && !s.UsesDutyTerrain &&
            float.IsFinite(o.Position.LengthSquared()+o.Velocity.LengthSquared()) && speed is >0 and <50 &&
            !float.IsNaN(o.Motion.Acceleration) && (!o.Motion.HasInertia || o.Motion.Acceleration>0) &&
            !o.MovementLocked && !o.ForcedMovement && !o.PendingDisplacement && !o.Displacement.HasValue &&
            !s.Displacement.HasValue && s.Hints?.PendingKnockback!=true && s.Hints?.HoldMovement(o.At)!=true &&
            s.Hints?.RequireMovement(o.At)!=true && s.Hints?.ForcedMovement==null && !(s.Hints?.StackGoals.Length>0) &&
            s.Arena.Contains(new WPos(o.Position.X,o.Position.Y)-s.ArenaCenter);
    }
}
