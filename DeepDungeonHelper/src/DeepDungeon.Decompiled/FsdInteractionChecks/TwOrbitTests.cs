#if DDH_TW
using System.Numerics;
using System.Reflection;
using DeepDungeon.Fsd.Dalamud.Movement;
using Xunit;

namespace FsdInteractionChecks;

public sealed class TwOrbitTests
{
    // Closed-loop tests drive the actual radius curve and movement vector.
    // Heading samples are synthetic: a 1Hz combat snapshot cannot supply
    // the boss rotation that the game sent between frames.
    private static (double Scatter, float Min, float Max, double Entry, float Arc) Simulate(
        int fps, float speed, float sign, bool noisy, bool adjusted)
    {
        using var spin=new SpinningMob();
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var type=typeof(SpinningMob);
        type.GetField("_spinSign",flags)!.SetValue(spin,sign);
        var radius=type.GetMethod("ComputeTargetRadius",flags)!
            .CreateDelegate<Func<Vector2,float,float,float>>(spin);
        var direction=type.GetMethod("ComputeDesiredWorldDirection",flags)!
            .CreateDelegate<Func<Vector2,float,float,float,float,bool,Vector2>>(spin);
        var control=new TwOrbit();
        const float radians=MathF.PI/180;
        Vector2 player=new(0,2.2f);
        var distances=new List<float>();
        double entry=double.PositiveInfinity;
        float t=0,arc=0;
        for(int i=0;i<fps*12;i++)
        {
            float dt=(1+(noisy?0.24f*MathF.Sin(i*0.45f):0))/fps;
            float observed=noisy?MathF.Floor((t-0.06f)*25)/25:t;
            float boss=sign*(240*observed+(noisy?15*MathF.Sin(t*9):0))*radians;
            float bearing=MathF.Atan2(player.X,player.Y);
            float phase=(MathF.IEEERemainder(sign*(bearing-boss)/radians,360)+360)%360;
            float dist=player.Length();
            float raw=radius(player,dist,boss);
            float r=adjusted ? control.Radius(player,dist,phase,raw,1000*dt) : raw;
            var input=direction(player,dist,0,r,sign,true);
            Assert.True(float.IsFinite(input.LengthSquared()));
            if (phase>=185 && phase<=255) entry=Math.Min(entry,t);
            Vector2 next=player+input*speed*dt;
            float delta=sign*MathF.IEEERemainder(MathF.Atan2(next.X,next.Y)-bearing,MathF.Tau);
            Assert.True(delta>0,"direction reversed or stopped");
            arc+=delta;
            if(t>4)distances.Add(dist);
            player=next;
            t+=dt;
        }
        var mean=distances.Average();
        return (Math.Sqrt(distances.Average(x=>(x-mean)*(x-mean))),distances.Min(),distances.Max(),entry,arc);
    }

    [Theory]
    [InlineData(30,6,1)]
    [InlineData(60,6,-1)]
    [InlineData(90,6,1)]
    [InlineData(120,6,-1)]
    [InlineData(72,5,1)]
    [InlineData(144,7.2f,-1)]
    public void Choppy_facing_is_damped_without_delaying_the_rear_arc(int fps,float speed,float sign)
    {
        var old=Simulate(fps,speed,sign,true,false);
        var tw=Simulate(fps,speed,sign,true,true);
        Assert.True(tw.Scatter<old.Scatter*0.70,$"{fps}: {old} -> {tw}");
        Assert.True(tw.Entry<=old.Entry+0.1,$"{old.Entry} -> {tw.Entry}");
        Assert.InRange(tw.Arc/old.Arc,.97f,1.03f);
    }

    [Theory]
    [InlineData(30)]
    [InlineData(60)]
    [InlineData(90)]
    [InlineData(144)]
    public void Healthy_rotation_keeps_the_reference_radius_and_turn_rate(int fps)
    {
        var original=Simulate(fps,6,1,false,false);
        var tw=Simulate(fps,6,1,false,true);
        Assert.InRange(tw.Min,1.38f,1.48f);
        Assert.InRange(tw.Max,1.38f,1.48f);
        Assert.True(tw.Scatter<.02);
        Assert.InRange(tw.Arc/original.Arc,.99f,1.01f);
        Assert.Equal(original.Entry,tw.Entry);
    }

    [Fact]
    public void No_history_is_carried_across_pauses_warps_or_outside_the_orbit()
    {
        var o=new TwOrbit();
        for(int i=0;i<30;i++)o.Radius(new Vector2(.06f*i,0),1.43f,220,1.4f,10);
        Assert.True(o.Tracking);
        Assert.Equal(0.65f,o.Radius(new(1.8f,0),1.43f,160,0.65f,10));
        Assert.False(o.Tracking);
        Assert.Equal(1.9f,o.Radius(new(100,0),1.43f,245,1.9f,10));
        Assert.Equal(0f,o.Speed);
        Assert.Equal(.65f,o.Radius(Vector2.Zero,3,5,.65f,10));
        Assert.Equal(2f,o.Radius(Vector2.Zero,1.43f,250,2f,170));
        Assert.False(o.Tracking);
    }
    [Theory]
    [InlineData(60,1f)]
    [InlineData(120,-1f)]
    [InlineData(200,1f)]
    [InlineData(200,-1f)]
    public void Same_boss_keeps_tangent_after_bursts_casts_and_reacquisition(int fps,float sign)
    {
        using var spin=new SpinningMob();
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var type=typeof(SpinningMob);
        type.GetField("_spinSign",flags)!.SetValue(spin,sign);
        var radius=type.GetMethod("ComputeTargetRadius",flags)!.CreateDelegate<Func<Vector2,float,float,float>>(spin);
        var move=type.GetMethod("ComputeDesiredWorldDirection",flags)!
            .CreateDelegate<Func<Vector2,float,float,float,float,bool,Vector2>>(spin);
        var orbit=new TwOrbit();
        var latched=orbit.Bind(42,sign);
        Vector2 p=new(0,1.45f);
        for(int i=0;i<fps*12;i++)
        {
            // Hold the observed boss heading for 350 ms. Rebind on the
            // other side of the boss after a simulated control interruption.
            var sample=(int)(i/(fps*.35f));
            float angle=sample*1.3f;
            if (i%fps==0) latched=orbit.Bind(42,-sign);
            Assert.Equal(sign,latched);
            float len=p.Length();
            var input=move(p,len,angle,radius(p,len,angle),latched,true);
            Assert.True(Vector2.Dot(input,new Vector2(p.Y,-p.X))*sign>0);
            p+=input*(6f/fps);
        }
        Assert.Equal(-sign,orbit.Bind(43,-sign));
    }
    [Fact]
    public void Potd130_recorded_sign_changes_cannot_reverse_the_same_orbit()
    {
        // Same instance. The old trace has two locks and a later cast of 7141
        // while returning to center. These are sparse recorded headings, not
        // reconstructed intermediate movement or evidence of server suppression.
        (float Distance,float Phase,float Rotation,float Sign)[] trace =
        [
            (1.52384f,230.63663f,3.05518f,1), (1.27126f,330.47467f,-1.12342f,-1),
            (1.53302f,243.05746f,-1.49042f,1), (1.44989f,186.77528f,1.83826f,-1),
            (1.55079f,237.23038f,-.10848f,1), (2.06860f,.44695f,-.93512f,1),
            (7.31990f,.03238f,.40675f,1), (2.34082f,204.05896f,1.85731f,1),
            (4.59976f,79.62894f,.29516f,-1), (2.39466f,.1864f,.00407f,1)
        ];
        var orbit=new TwOrbit();
        using var spin=new SpinningMob();
        var type=typeof(SpinningMob);
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var move=type.GetMethod("ComputeDesiredWorldDirection",flags)!
            .CreateDelegate<Func<Vector2,float,float,float,float,bool,Vector2>>(spin);
        var radius=type.GetMethod("ComputeTargetRadius",flags)!
            .CreateDelegate<Func<Vector2,float,float,float>>(spin);
        foreach (var row in trace)
        {
            var angle=row.Rotation + row.Sign*row.Phase*MathF.PI/180;
            Vector2 pos=new Vector2(MathF.Sin(angle),MathF.Cos(angle))*row.Distance;
            float sign=orbit.Bind(42,row.Sign);
            Assert.Equal(1f,sign);
            var velocity=move(pos,row.Distance,0,radius(pos,row.Distance,row.Rotation),sign,true);
            Assert.True(Vector2.Dot(velocity,new Vector2(pos.Y,-pos.X))>0f);
        }
    }

    [Theory,InlineData(-1f),InlineData(1f)]
    public void Hit_history_uses_only_same_boss_and_pre_hit_motion(float sign)
    {
        var history=new OrbitHistory();
        const ulong boss=1073801895;
        for(int i=0;i<=200;i++)
        {
            float angle=sign*4*MathF.PI/3*i*.01f;
            float distance=i==170?.77f:1.52f;
            var p=new OrbitPoint(i*10,boss,distance,MathF.IEEERemainder(angle,MathF.Tau),
                angle-sign*225*MathF.PI/180,sign,1.52f,false,false,i!=170);
            history.Add(p);
        }
        var band=history.Read(boss,1600,1000);
        Assert.True(band.HasValue);
        Assert.InRange(band.Value.TurnPerSecond,239.9f,240.1f);
        Assert.InRange(band.Value.LastPhase,224.9f,225.1f);
        Assert.Equal(1.52f,band.Value.Low);
        Assert.Equal(0,band.Value.Misses);
        Assert.Equal(.77f,history.Read(boss,1800,300)!.Value.Low);
        Assert.Equal(1,history.Read(boss,1800,300)!.Value.Misses);
        Assert.Null(history.Read(123,1800,1000));
        Assert.Null(history.Read(boss,3000,1000));
        history.Clear();
        Assert.Null(history.Read(boss,1800,1000));
    }

    [Fact]
    public void A_pause_target_change_or_gap_cannot_leak_old_motion_into_a_new_hit()
    {
        var history=new OrbitHistory();
        var p=new OrbitPoint(1000,10,1.5f,0,0,1,1.5f,false,false,true);
        history.Add(p);
        history.Add(p with {At=1060});
        Assert.NotNull(history.Read(10,1060,300));
        history.Add(p with {At=1250});
        Assert.Null(history.Read(10,1250,300));
        history.Add(p with {At=1320,Target=20});
        Assert.Null(history.Read(20,1320,300));
    }
}
#endif
