#nullable enable
using System.Numerics;
using BossMod;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Coord;
using MasterPlayer.MechanicRuntime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class Eo40TwisterRouteTests
{
    private static readonly DateTime Zero=DateTime.UnixEpoch.AddHours(1);
    // The last four columns are recorded ms relative to the estimated client cast end.
    private sealed record Sample(string Label,uint Action,Vector2 Start,Vector2 Later,Vector2 Boss,
        Vector2? Wind,int Hint,int Move,int Motion,int Entity);
    private static readonly Sample[] Cases=[
        new("A1",31468,new(-598.728f,-283.042f),new(-599.5f,-285f),new(-599.176f,-291.55414f),null,103,112,210,505),
        new("A2",31468,new(-596.5f,-297f),new(-597.915f,-298.415f),new(-600f,-300.0077f),null,134,141,242,716),
        new("A3",31471,new(-581f,-298f),new(-582.5f,-299.5f),new(-586f,-322f),new(-583.52026f,-303.02893f),88,96,191,501),
        new("A4",31468,new(-584f,-301f),new(-585.5f,-302.5f),new(-592.49255f,-300.49597f),null,52,61,156,501),
        new("A5",31468,new(-600.5f,-299.5f),new(-602f,-301f),new(-600f,-300.0077f),null,72,80,179,624),
        new("B1",31468,new(-598.728f,-283.042f),new(-599.5f,-285f),new(-599.176f,-291.55414f),null,120,127,223,690),
        new("B2",31468,new(-596.892f,-296.635f),new(-598.5f,-298f),new(-600f,-300.0077f),null,73,79,179,658),
        new("B3",31471,new(-609.5f,-286f),new(-611f,-287.5f),new(-622f,-314f),new(-602.50244f,-284.50446f),111,118,215,480),
        new("B4",31468,new(-612.5f,-289f),new(-614f,-290.5f),new(-606.13416f,-294.63647f),null,123,129,224,509)
    ];
    private static readonly WPos Center=new(-600,-300);
    private static readonly ArenaBoundsCircle Arena=new(20);
    private static EncounterPlanningSnapshot Scene(Sample c,double t,Vector2? prediction=null,Vector2? actual=null)
    {
        var h=new List<EncounterHazard>();
        if (c.Wind is { } w)
        {
            // The source log lacks the rectangle heading. The centre-directed
            // reconstruction is checked against its recorded signed clearance.
            var b=new WPos(c.Boss.X,c.Boss.Y);
            var rect=new SDRect(b,(Center-b).Normalized(),50,0,7.5f);
            Assert.InRange(rect.Distance(new WPos(c.Start.X,c.Start.Y)),9.3f,9.8f);
            if (t<.24)h.Add(new(rect,Zero.AddSeconds(.16),EncounterHazardKind.Persistent));
            if (t<0)h.Add(new(new SDCircle(new(w.X,w.Y),5),Zero,EncounterHazardKind.Impact));
        }
        if (prediction is { } p)
            h.Add(new(new SDCircle(new(p.X,p.Y),1.5f),Zero.AddSeconds(.7),EncounterHazardKind.Persistent));
        if (actual is { } a)
        {
            var z=new EncounterHazard(new SDCircle(new(a.X,a.Y),1.5f),default,EncounterHazardKind.Persistent);
            h.Add(z);h.Add(z);
        }
        return new(1102,101,15645,Zero.AddSeconds(t),new(c.Boss.X,0,c.Boss.Y),6,c.Action!=31471,false,
            Center,Arena,h.ToArray(),[],[],[]);
    }

    [Fact]
    public void All_nine_original_windows_first_moved_after_client_zero()
    {
        Assert.Equal(9,Cases.Length);
        foreach (var c in Cases)
        {
            Assert.InRange(c.Hint,52,134);
            Assert.True(c.Move>c.Hint && c.Motion>c.Move && c.Motion<c.Entity);
            Assert.InRange(Vector2.Distance(c.Start,c.Later),1.99f,2.13f);
            Assert.DoesNotContain(Scene(c,-.35).Hazards,h=>h.Shape is SDCircle {Radius:1.5f});
        }
    }

    private static BossCastWindows.Frame Frame(EncounterPlanningSnapshot s,uint action,int generation=1) =>
        new(s,generation,action,101,Zero,0,[],[],false);

    private static readonly NavigationCommand Wait=new(NavigationCommandKind.Wait,default);


    private static string Play(Sample c,float speed,float fps,double delay,bool currentDrop,bool ramp)
    {
        var guard=new Eo40TwisterRoute();
        var clock=new BossCastWindows();
        Vector2 pos=c.Start, velocity=default;
        Vector2? predicted=null,placed=null;
        double first=99,advanced=99;
        float atZero=0,minClear=100,settled=100,edge=100;
        int turns=0;
        var motion=ramp?new NavigationMotion(30):NavigationMotion.Instant;
        Vector2? previous=null;
        for (int frame=0;frame<=fps*2.5f;frame++)
        {
            double t=frame/fps-1.4;
            bool appeared=t>=c.Entity/1000d;
            if (predicted==null && t>=c.Hint/1000d) predicted=pos;
            if (placed==null && t>=.25) placed=currentDrop?pos:c.Later;
            var scene=Scene(c,t,appeared?null:predicted,appeared?placed:null);
            float remaining=(float)-t;
            clock.Observe(scene,t<0?c.Action:0,101,remaining,c.Label=="A5" && t<0?.14f:0,
                [],appeared?[placed!.Value,placed.Value]:[]);
            var now=Zero.AddSeconds(t);
            var obs=new NavigationObservation(pos,velocity,now,motion);
            float observedSpeed=ramp && velocity==default?6:speed;
            var cmd=clock.Current is { } cast?guard.Select(cast,obs,1,observedSpeed,null,Wait,Math.Max(.10,delay)):null;
            if (cmd is {Kind:NavigationCommandKind.Move} walking)
            {
                Assert.Null(walking.Correction);
                first=Math.Min(first,t);
                if (t>=first+delay-1e-6)
                {
                    var dir=Vector2.Normalize(walking.Target-pos);
                    if (previous.HasValue)
                    {
                        Assert.True(Vector2.Dot(previous.Value,dir)>=-.001f,$"reversal {c.Label} t={t}");
                        if (Vector2.Dot(previous.Value,dir)<.95f)turns++;
                    }
                    previous=dir;
                    pos+=motion.Advance(ref velocity,dir*speed,1d/fps);
                    if (Vector2.Distance(pos,c.Start)>=.25f) advanced=Math.Min(t,advanced);
                }
            }
            else velocity=default;
            if (t<=0) atZero=Vector2.Distance(c.Start,pos);
            if (appeared)
            {
                minClear=Math.Min(minClear,Vector2.Distance(placed!.Value,pos)-1.5f);
                if (t>=c.Entity/1000d+.15) settled=Math.Min(settled,Vector2.Distance(placed.Value,pos)-1.5f);
            }
            edge=Math.Min(edge,20-Vector2.Distance(pos,new(-600,-300)));
            foreach(var h in scene.Hazards)
                if (h.Shape is not SDCircle {Radius:1.5f})
                    Assert.True(h.Shape.Distance(new WPos(pos.X,pos.Y))>=.59f,$"{c.Label} crossed {h.Shape}");
        }
        string stats=FormattableString.Invariant($"{c.Label},{speed},{fps},{delay},{currentDrop},{ramp},{first:F3},{advanced:F3},{atZero:F3},{minClear:F3},{edge:F3},{turns}");
        Assert.True(first<0 && advanced<0 && atZero>1.9f && edge>.5f,stats);
        // The synthetic late-drop case has as little as .23s between the
        // moving player's drop and appearance. Require continuous egress and
        // full clearance within .15s. Recorded drops must pass immediately.
        Assert.True(minClear>(currentDrop?0:.35f) && settled>.60f,stats);
        return stats;
    }

    [Theory]
    [InlineData(6,60,.1,false,false)]
    [InlineData(7.8f,60,.1,false,false)]
    [InlineData(13.8f,60,.1,false,false)]
    [InlineData(18.6f,60,.1,false,false)]
    [InlineData(6,30,.1,true,false)]
    [InlineData(13.8f,30,.14,true,true)]
    [InlineData(18.6f,24,.12,true,true)]
    public void Nine_windows_start_early_and_continue_past_the_actual_circle(float speed,int fps,
        double latency,bool currentDrop,bool ramp)
    {
        var lines=Cases.Select(c=>Play(c,speed,fps,latency,currentDrop,ramp)).ToArray();
        if (Environment.GetEnvironmentVariable("DDH_BOSS_REPLAY") is string path && Directory.Exists(path))
            File.WriteAllLines(Path.Combine(path,$"eo40-{speed}-{fps}.csv"),lines);
    }

    [Fact]
    public void Cancels_wrong_encounter_pending_push_manual_input_and_late_entities_never_initiate_movement()
    {
        var guard=new Eo40TwisterRoute();
        var c=Cases[0];
        var s=Scene(c,-.3);
        var first=Frame(s,31468);
        var o=new NavigationObservation(c.Start,default,s.CapturedAt,NavigationMotion.Instant);
        foreach (var bad in new[]{s with {BossDead=true},s with {Territory=1101},s with {BossOID=15772},
            s with {Knockbacks=[default]}})
            Assert.Null(guard.Select(Frame(bad,31468),o,1,6,null,Wait));
        foreach (var bad in new[]{o with {MovementLocked=true},o with {ForcedMovement=true},
            o with {PendingDisplacement=true},o with {At=Zero.AddSeconds(.3)}})
            Assert.Null(guard.Select(first,bad,1,6,null,Wait));
        Assert.Null(guard.Select(first with {Action=31470},o,1,6,null,Wait));
        Assert.Null(guard.Select(first with {Action=31471},o,1,6,null,Wait));
        Assert.Null(guard.Select(first with {End=Zero.AddSeconds(-2)},o,1,6,null,Wait));
        Assert.Null(guard.Select(first with {Allies=[c.Start]},o,1,6,null,Wait));
        var clock=new BossCastWindows();
        clock.Observe(s,31468,1,3,0,[],[]);
        int generation=clock.Current!.Generation;
        clock.Observe(s,0,1,0,0,[],[]);
        Assert.Null(clock.Current);
        clock.Observe(s,31470,1,3,0,[],[]);
        Assert.Null(clock.Current);
        clock.Observe(s,31468,1,.3f,0,[],[]);
        Assert.True(generation<clock.Current!.Generation);
        clock.Observe(s with {CapturedAt=Zero},0,0,0,0,[],[]);
        Assert.True(clock.Current!.Resolved);
        clock.Observe(s with {CapturedAt=Zero.AddSeconds(1.4)},0,0,0,0,[],[]);
        Assert.Null(clock.Current);
    }

    [Fact]
    public void Preserve_safe_motion_but_extend_a_short_move_and_respect_other_players()
    {
        var c=Cases[1];
        var p=c.Start;
        var s=Scene(c,-.35);
        var o=new NavigationObservation(p,Vector2.UnitX*6,s.CapturedAt,NavigationMotion.Instant);
        var f=Frame(s,31468);
        var plan=new Eo40TwisterRoute();
        var longMove=new NavigationCommand(NavigationCommandKind.Move,p+Vector2.UnitX*10);
        Assert.Null(plan.Select(f,o,1,6,null,longMove));
        Assert.Equal("normal-moving",plan.Reason);
        var shortMove=new NavigationCommand(NavigationCommandKind.Move,p+Vector2.UnitX*1.5f);
        var extended=plan.Select(f,o,1,6,null,shortMove);
        Assert.True(extended is {Kind:NavigationCommandKind.Move} && extended.Value.Target.X>p.X+4);
        var teammate=p+new Vector2(4,0);
        var adjusted=plan.Select(f with {Allies=[teammate]},o,1,6,null,shortMove);
        Assert.NotNull(adjusted);
        Assert.True(Math.Abs(adjusted.Value.Target.Y-p.Y)>2);
    }


    [Fact]
    public void Manual_only_allows_a_fresh_live_twister_and_cannot_interfere_with_casting()
    {
        var c=Cases[0];
        var s=Scene(c,-.35) with { Hints=new EncounterHintState([],default,AIHints.SpecialMode.Normal,
            default,default,false,5,0,0,0,0,false,default) };
        var p=new Vector3(c.Start.X,0,c.Start.Y);
        var f=Frame(s,c.Action) with { PlayerCast=1.4f };
        bool Dodge(BossCastWindows.Frame? w,bool blocked=false) =>
            ManualBossMovement.ShouldDodge(s,true,blocked,1102,s.CapturedAt,p,w);
        Assert.False(s.RequiresTimedPlanning);
        Assert.False(Dodge(null));
        Assert.True(Dodge(f));
        Assert.False(Dodge(f,true));
        Assert.False(Dodge(f with { Action=31470 }));
        Assert.False(Dodge(f with { End=Zero.AddSeconds(2) }));
        Assert.False(Dodge(f with { Snapshot=s with { EncounterId=11 } }));
        // No changes to cast policy, action permissions or queues.
        var plan=new Eo40TwisterRoute();
        var o=new NavigationObservation(c.Start,default,s.CapturedAt,NavigationMotion.Instant);
        foreach(float cast in new[]{0f,.12f,1.4f})
        {
            var cmd=plan.Select(f with {PlayerCast=cast},o,1,6,null,Wait);
            Assert.True(cmd is {Kind:NavigationCommandKind.Move,Correction:null});
            Assert.False(s.Hints!.ForceCancelCast);
        }
    }

    [Fact]
    public void No_direction_is_forced_through_walls_knockbacks_or_conflicting_mechanics()
    {
        var c=Cases[0];
        var baseScene=Scene(c,-.3);
        var s=baseScene with {Hazards=[new(new SDCircle(Center,40),Zero,EncounterHazardKind.Impact)]};
        var o=new NavigationObservation(c.Start,default,s.CapturedAt,NavigationMotion.Instant);
        var plan=new Eo40TwisterRoute();
        Assert.Null(plan.Select(Frame(s,31468),o,1,6,null,Wait));
        Assert.Equal("no-safe-corridor",plan.Reason);
        Assert.Null(plan.Select(Frame(baseScene,31468),o,1,6,null,Wait,.35));
        var clock=new BossCastWindows();
        clock.Observe(s,31468,10,.3f,.2f,[],[]);
        int first=clock.Current!.Generation;
        clock.Observe(s,31468,11,.25f,.2f,[],[]);
        Assert.True(clock.Current!.Generation>first);
        clock.Reset();
        Assert.Null(clock.Current);
    }


    [Fact]
    public void A_stalled_cast_is_not_counted_as_displacement_and_late_input_can_still_move()
    {
        var plan=new Eo40TwisterRoute();
        var c=Cases[4];
        Vector2 pos=c.Start;
        int moves=0;
        // No observed displacement while a cast occupies the first .25 s.
        for(int i=0;i<36;i++)
        {
            var s=Scene(c,-.55+i/60d);
            var obs=new NavigationObservation(pos,default,s.CapturedAt,NavigationMotion.Instant);
            var cmd=plan.Select(Frame(s,31468) with {PlayerCast=i<15?.7f:.12f},obs,1,13.8f,null,Wait);
            if (cmd is not {Kind:NavigationCommandKind.Move} walk) continue;
            if (i<15) { Assert.Equal(c.Start,pos); continue; }
            pos+=Vector2.Normalize(walk.Target-pos)*(13.8f/60);
            moves++;
        }
        Assert.True(moves>9 && Vector2.Distance(c.Start,pos)>2.1f);
    }

}
