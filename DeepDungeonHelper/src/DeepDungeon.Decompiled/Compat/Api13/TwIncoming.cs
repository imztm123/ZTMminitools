#nullable enable
using System;

namespace DeepDungeon.Fsd.Dalamud.Movement;

// API 13 telemetry only. Keep a short, bounded, timestamped history of the
// actual radial vector. Do not infer attack timing from sampled HP or casts.
internal readonly record struct OrbitPoint(long At,ulong Target,float Distance,float Bearing,
    float Facing,float Sign,float Requested,bool Locked,bool Moving,bool Controlled);
internal readonly record struct OrbitBand(long AgeMs,long SpanMs,float Low,float High,
    float TurnPerSecond,float LastPhase,float Requested,bool Locked,bool Moving,int Misses);

internal sealed class OrbitHistory
{
    private readonly OrbitPoint[] _samples=new OrbitPoint[384];
    private int _write,_count;
    private readonly object _sync=new();

    internal void Clear()
    {
        lock(_sync) { _count=0; _write=0; }
    }

    internal void Add(in OrbitPoint p)
    {
        lock (_sync)
        {
            if (_count>0)
            {
                var last=_samples[(_write+_samples.Length-1)%_samples.Length];
                if (last.Target!=p.Target || last.Sign!=p.Sign || p.At<last.At || p.At-last.At>=125) _count=0;
            }
            _samples[_write]=p;
            _write=(_write+1)%_samples.Length;
            if(_count<_samples.Length) ++_count;
        }
    }

    internal OrbitBand? Read(ulong source,long at,int window)
    {
        lock (_sync)
        {
            OrbitPoint first=default,last=default;
            int n=0,miss=0;
            bool locked=false,moving=false;
            float min=float.MaxValue,max=0,turn=0;
            for(int i=1;i<=_count;i++)
            {
                ref readonly var p=ref _samples[(_write+_samples.Length-i)%_samples.Length];
                if (at<p.At) continue;
                if (at-p.At>window || p.Target!=source) break;
                if (n++==0) last=p;
                else turn+=p.Sign*MathF.IEEERemainder(first.Bearing-p.Bearing,MathF.Tau);
                first=p;
                if(!p.Controlled) ++miss;
                locked|=p.Locked;
                moving|=p.Moving;
                min=Math.Min(min,p.Distance); max=Math.Max(max,p.Distance);
            }
            long span=last.At-first.At;
            if(n<2 || at-last.At>125 || span<40 || !float.IsFinite(min+max+turn+last.Facing+last.Requested)) return null;
            var phase=(last.Sign*(last.Bearing-last.Facing)*180/MathF.PI%360+360)%360;
            return new OrbitBand(at-last.At,span,min,max,turn*180000/(MathF.PI*span),phase,last.Requested,locked,moving,miss);
        }
    }
}
