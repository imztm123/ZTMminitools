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
}
#endif
