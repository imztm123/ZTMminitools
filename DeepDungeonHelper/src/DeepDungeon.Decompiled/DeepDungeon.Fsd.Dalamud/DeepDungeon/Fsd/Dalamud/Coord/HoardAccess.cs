#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal readonly record struct HoardThreat(ulong Id, Vector3 Position, uint Hp, bool Blocks, bool Eligible, bool Dangerous, bool Mimic=false);
internal readonly record struct HoardStand(ulong Target, Vector3 Point, float Height, bool Lift);

// Exactly one room observation at a time. The production implementation reads
// actors on the framework thread; the log replay uses the same selection code.
internal interface IHoardField
{
    bool Observe(Vector3 player, Vector3 chest, ulong locked);
    List<HoardThreat> Enemies { get; }
    float Range { get; }
    float Height { get; }
    bool Ground(Vector3 player, Vector3 seed, out Vector3 point);
    bool Clear(Vector3 point, Vector3 target, float height);
    bool CastingOn(ulong target) => false;
    bool Lift(float height);
    void Release();
}

internal static class HoardAccess
{
    internal const float MaxExcursion=18f;
    private const float StandOff=11f;
    private const float Spacing=6.5f;

    internal static float Distance2(Vector3 a, Vector3 b)
    {
        float dx=a.X-b.X, dz=a.Z-b.Z;
        return dx*dx+dz*dz;
    }

    internal const int ChestSeeds=64;

    // Retain the original two rings, cover the radial gaps and stagger the
    // outermost samples. Only the winning point is ever sent to navigation.
    internal static Vector3 Seed(Vector3 chest,float standingRadius,int index)
    {
        var (start,count,factor,shift)=index switch
        {
            <12 => (0,12,.48f,0f),
            <24 => (12,12,.92f,.5f),
            <32 => (24,8,.24f,.5f),
            <48 => (32,16,.71f,.25f),
            _ => (48,16,.98f,.75f)
        };
        float angle=(index-start+shift)*(MathF.Tau/count);
        float r=factor*standingRadius;
        return chest+new Vector3(MathF.Cos(angle)*r,0,MathF.Sin(angle)*r);
    }

    internal static float StandCost(Vector3 player,Vector3 point,Vector3 chest,bool clearance,List<Vector3> threats)
    {
        float close=64;
        foreach(var p in threats) close=Math.Min(close,Distance2(p,point));
        return MathF.Sqrt(Distance2(point,player))+.3f*MathF.Sqrt(Distance2(point,chest))
            +(clearance?0:1.5f)+(8-MathF.Sqrt(close))*.45f;
    }

    internal static bool TrapFree(FloorObjectEvidenceSnapshot? evidence,Vector3 player,Vector3 point)
    {
        if(evidence is not { Available:true }) return false;
        var delta=new Vector2(point.X-player.X,point.Z-player.Z);
        float length=delta.LengthSquared();
        if(!float.IsFinite(length)) return false;
        foreach(var trap in evidence.SightTrapIndicators)
        {
            var relative=new Vector2(trap.Position.X-player.X,trap.Position.Z-player.Z);
            var t=length>0 ? Math.Clamp(Vector2.Dot(relative,delta)/length,0,1):0;
            if(!float.IsFinite(relative.LengthSquared()) || (relative-t*delta).LengthSquared()<=1.6f*1.6f)
                return false;
        }
        return true;
    }

    internal static bool ProtectedArea(List<HoardThreat> mobs,Vector3 player,Vector3 chest)
    {
        foreach(var m in mobs)
        {
            if (m.Mimic && FlexibleDynamicOffsetPolicy.MimicThreatens(player,chest,m.Position)) return true;
            if (m.Dangerous && (m.Blocks || Distance2(m.Position,player)<=18*18 ||
                Distance2(m.Position,chest)<=18*18)) return true;
        }
        return false;
    }

    // An enemy near the coffer can be a reason to clear it. That never grants
    // permission to surface at the coffer. Test the actual firing position.
    internal static bool Isolated(List<HoardThreat> mobs,HoardThreat target,Vector3 stand,bool lifting)
    {
        if (!target.Blocks || !target.Eligible || target.Dangerous || target.Mimic || target.Id==0 || target.Hp==0 ||
            !float.IsFinite(stand.LengthSquared()+target.Position.LengthSquared())) return false;
        if (lifting && Distance2(stand,target.Position)<StandOff*StandOff) return false;
        foreach(var other in mobs)
        {
            if (other.Id==target.Id) continue;
            float safety=other.Mimic ? FlexibleDynamicOffsetPolicy.MimicSafetyRadiusMeters : other.Dangerous?20: lifting?17:10;
            if (!float.IsFinite(other.Position.LengthSquared()) ||
                Distance2(other.Position,stand)<=safety*safety ||
                Distance2(other.Position,target.Position)<Spacing*Spacing) return false;
        }
        return true;
    }

    // Probe without changing the applied offset. A second clear sample is
    // required at the chosen height, and the real actor is checked on arrival.
    internal static float? ProbeHeight(IHoardField field,Vector3 point,Vector3 target,float baseline)
    {
        if (!float.IsFinite(baseline) || baseline is >=0 or < -15 || field.Range<12 ||
            !field.Clear(point,target,0)) return null;
        const float step=CombatOffsetRaisePolicy.ScanStep;
        for(int i=1;i<=76;i++)
        {
            float h=Math.Min(0,baseline+step*i);
            if (field.Clear(point,target,h))
            {
                float stable=Math.Min(0,h+CombatOffsetRaisePolicy.SafetyMargin);
                if (field.Clear(point,target,stable)) return stable;
            }
            if (h==0) break;
        }
        return null;
    }

    private readonly record struct Option(HoardThreat Enemy,Vector3 Stand,float Cost);

    internal static HoardStand? Plan(IHoardField field,Vector3 player,Vector3 chest)
    {
        var enemies=field.Enemies;
        float range=field.Range, offset=field.Height;
        if (!float.IsFinite(range+offset+chest.LengthSquared()+player.LengthSquared()) ||
            range<=0 || offset>=0 || ProtectedArea(enemies,player,chest)) return null;
        int blockers=0;
        foreach(var m in enemies) if(m.Blocks) blockers++;
        // A crowded room is not a pull queue. A return after other work is safer.
        if (blockers is 0 or >4) return null;
        Span<Option> shortlist=stackalloc Option[4];
        int count=0;
        HoardStand? result=null;
        float best=float.PositiveInfinity;
        foreach(var m in enemies)
        {
            if (!m.Blocks || !m.Eligible || m.Dangerous) continue;
            float start=MathF.Atan2(player.Z-m.Position.Z,player.X-m.Position.X);
            // Include the actual position and short lateral steps, then sample
            // two stand-off rings inside the current job's real attack range.
            for(int i=-1;i<32;++i)
            {
                Vector3 p=player;
                if(i>=0)
                {
                    bool near=i<8;
                    float angle=start+(near?i*MathF.Tau/8:((i-8)%12+(i>=20?.5f:0))*MathF.Tau/12);
                    float r=near?2.5f:Math.Min(range-1f,i<20?12.5f:18.5f);
                    if (r<=0) continue;
                    var seed=(near?player:m.Position)+new Vector3(MathF.Cos(angle)*r,0,MathF.Sin(angle)*r);
                    if (Distance2(seed,chest)>MaxExcursion*MaxExcursion || !field.Ground(player,seed,out p)) continue;
                }
                else if (!field.Ground(player,player,out _)) continue;
                if (Distance2(p,chest)>MaxExcursion*MaxExcursion ||
                    Distance2(p,m.Position)>range*range || !Isolated(enemies,m,p,false)) continue;
                float cost=MathF.Sqrt(Distance2(p,player))+.15f*MathF.Sqrt(Distance2(m.Position,chest));
                if (cost<best && field.Clear(p,m.Position,offset))
                {
                    best=cost;
                    result=new HoardStand(m.Id,p,offset,false);
                    if(i<0 && blockers==1) return result;
                }
                if (result.HasValue || range<12 || !Isolated(enemies,m,p,true) ||
                    !field.Clear(p,m.Position,0)) continue;
                int index=count;
                while(index>0 && cost<shortlist[index-1].Cost) --index;
                if(index>=shortlist.Length) continue;
                for(int j=Math.Min(count,shortlist.Length-1);j>index;j--)shortlist[j]=shortlist[j-1];
                shortlist[index]=new Option(m,p,cost);
                count=Math.Min(count+1,shortlist.Length);
            }
        }
        if(result.HasValue)return result;
        for(int i=0;i<count;i++)
        {
            var option=shortlist[i];
            if(ProbeHeight(field,option.Stand,option.Enemy.Position,offset) is not float h) continue;
            float cost=option.Cost+(h-offset)*3;
            if(cost>=best)continue;
            result=new HoardStand(option.Enemy.Id,option.Stand,h,true);
            best=cost;
        }
        return result;
    }
}

internal enum HoardStep { Wait, Move, Fire, Return, Defer }

// One operation can commit only one neutral target at a time. It is never
// legal to move the character to a different stand while a lift is live.
internal sealed class HoardPull : IDisposable
{
    private readonly IHoardField _field;
    private readonly Vector3 _chest;
    private readonly DateTime _start;
    private DateTime _readyAt,_firingAt;
    private readonly HoardStand _plan;
    private readonly Vector3 _enemyStart;
    private readonly uint _hp;
    private readonly float _baseline;
    private bool _raised,_closed;
    internal bool Raised=>_raised;
    internal ulong Target=>_plan.Target;
    internal Vector3 Destination=>_plan.Point;
    internal Vector3 TargetPosition { get; private set; }
    internal float Requested=>_plan.Height;
    internal string Reason { get; private set; }="start";

    internal HoardPull(IHoardField field,Vector3 chest,HoardStand plan,DateTime now)
    {
        _field=field;
        _chest=chest;
        _start=now;
        _plan=plan;
        _baseline=field.Height;
        foreach(var mob in field.Enemies)
            if(mob.Id==plan.Target) { _hp=mob.Hp; _enemyStart=mob.Position; break; }
    }

    private HoardStep Stop(string reason,HoardStep next=HoardStep.Defer)
    {
        Reason=reason;
        Dispose();
        return next;
    }

    internal HoardStep Step(Vector3 player, DateTime now,bool chestSafe)
    {
        if (_closed || now<_start || now-_start>TimeSpan.FromSeconds(9)) return Stop("stand-timeout");
        if (chestSafe) return Stop("gate-cleared",HoardStep.Return);
        if (!_field.Observe(player,_chest,Target)) return Stop("interrupted");
        var enemies=_field.Enemies;
        HoardThreat target=default;
        foreach (var item in enemies) if (item.Id==Target) { target=item; break; }
        if(target.Id==0 || target.Hp==0 || target.Hp<_hp || !target.Blocks)
            return Stop("target-changed",HoardStep.Return);
        TargetPosition=target.Position;
        if (!float.IsFinite(_field.Height+player.LengthSquared()) ||
            HoardAccess.Distance2(target.Position,_enemyStart)>1f ||
            HoardAccess.ProtectedArea(enemies,player,_chest) ||
            !HoardAccess.Isolated(enemies,target,Destination,_plan.Lift)) return Stop("unsafe");
        if (!_raised && MathF.Abs(_field.Height-_baseline)>.05f) return Stop("offset-changed");
        if(HoardAccess.Distance2(player,Destination)>.35f*.35f)
        {
            if (_raised || _firingAt!=default ||
                !_field.Ground(player,Destination,out var ground) || Vector3.DistanceSquared(ground,Destination)>.25f)
                return Stop("stand-lost");
            _readyAt=default;
            return HoardStep.Move;
        }
        if (MathF.Abs(player.Y-Destination.Y)>.65f ||
            !_field.Ground(player,player,out _) || !HoardAccess.Isolated(enemies,target,player,_plan.Lift))
            return Stop("unsafe-at-stand");
        if (_readyAt==default) _readyAt=now;
        if (_plan.Lift && !_raised)
        {
            // Require a second observation after arrival before changing height.
            if ((now-_readyAt).TotalMilliseconds<180) return HoardStep.Wait;
            if (!_field.Clear(player,target.Position,_plan.Height) ||
                !_field.Lift(_plan.Height)) return Stop("lift-refused");
            _raised=true;
            _readyAt=now;
            return HoardStep.Wait;
        }
        if (_raised && ((now-_readyAt).TotalMilliseconds<120 ||
            MathF.Abs(_field.Height-_plan.Height)>.06f))
            return (now-_readyAt).TotalMilliseconds>600 ? Stop("lift-unconfirmed") : HoardStep.Wait;
        if (!_field.Clear(player,target.Position,_field.Height)) return Stop("sight-lost");
        if (_firingAt==default) _firingAt=now;
        // Only a real cast on this target may finish its first spell.
        // Keep rechecking the room and never extend the operation deadline.
        double elapsed=(now-_firingAt).TotalSeconds;
        if (elapsed>=4.5 || elapsed>=2.5 && !_field.CastingOn(Target)) return Stop("no-contact");
        return HoardStep.Fire;
    }

    public void Dispose()
    {
        _closed=true;
        if (_raised) { _raised=false; _field.Release(); }
    }
}
