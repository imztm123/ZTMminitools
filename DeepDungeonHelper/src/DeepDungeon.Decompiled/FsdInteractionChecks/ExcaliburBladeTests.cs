using System.Numerics;
using System.Runtime.CompilerServices;
using BossMod;
using BossMod.Endwalker.DeepDungeon.EurekaOrthos.DD99Excalibur;
using DeepDungeon.Fsd.Dalamud.Coord;
using MasterPlayer.MechanicRuntime;
using Xunit;

namespace FsdInteractionChecks;

public class ExcaliburBladeTests
{
    private static readonly DateTime Now = DateTime.UnixEpoch;
    private static readonly WPos Center = new(-600, -300);

    private static AIHints.ForbiddenZone Hint(BladeWave wave, bool fire = false, bool ice = false)
    {
        var hints = new AIHints();
        wave.Add(hints, fire, ice);
        var hint = Assert.Single(hints.ForbiddenZones);
        Assert.True(hint.SingleImpact);
        Assert.True(hint.activation > Now);
        return hint;
    }

    [Fact]
    public void New_pull_with_cast_in_progress_installs_once_and_restarts_the_forward_fan()
    {
        BossMod.Service.Config._nodes.TryAdd(typeof(BossModuleConfig), new BossModuleConfig());
        for (int pull = 1; pull <= 2; pull++)
        {
            // Construct only the actor, component list and timing fields. The live
            // WorldState constructor loads game-data sheets unavailable offline.
            var world = (WorldState)RuntimeHelpers.GetUninitializedObject(typeof(WorldState));
            var boss = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
            boss.InstanceID = (ulong)pull;
            boss.OID = 15612;
            boss.Statuses = new ActorStatus[Actor.NumStatuses];
            var module = (DD99Excalibur)RuntimeHelpers.GetUninitializedObject(typeof(DD99Excalibur));
            module.PrimaryActor = boss;
            var original = typeof(DD99Excalibur).Assembly.GetType(typeof(DD99Excalibur).Namespace + ".Steelstrike",true)!;
            typeof(BossModule).GetField("WorldState")!.SetValue(module, world);
            typeof(BossModule).GetField("Arena")!.SetValue(module, new MiniArena(Center,new ArenaBoundsCircle(19.5f)));
            typeof(BossModule).GetField("Components")!.SetValue(module, new List<BossComponent>
                { (BossComponent)RuntimeHelpers.GetUninitializedObject(original) });
            boss.CastInfo = new ActorCastInfo { Action = ActionID.MakeSpell(AID.Caliburni), TotalTime = 5 };
            ExcaliburBlades.Install(module);
            var blades = Assert.Single(module.Components.OfType<ExcaliburBlades>());
            blades.OnCastStarted(boss, boss.CastInfo); // repeated packet must not advance the pattern
            ExcaliburBlades.Install(module);
            Assert.Same(blades, Assert.Single(module.Components.OfType<ExcaliburBlades>()));
            var hints = new AIHints();
            blades.AddAIHints(0, boss, default, hints);
            var zone = Assert.Single(hints.ForbiddenZones);
            Assert.True(zone.SingleImpact);
            Assert.Equal(module.CastFinishAt(boss.CastInfo),zone.activation);
            Assert.True(zone.shapeDistance.Contains(new(-600,-286)));
            Assert.False(zone.shapeDistance.Contains(Center + 120f.Degrees().ToDirection()*14));
        }
    }

    private static BladeWave Returning(float heading, uint forge)
    {
        var wave = new BladeWave(Center);
        wave.Start(31333, default, Now.AddSeconds(5));
        wave.Finish(31334);
        wave.Start(32701,default,Now.AddSeconds(6));
        wave.Finish(31335);
        wave.Start(31333,heading.Degrees(),Now.AddSeconds(5));
        wave.Finish(31334);
        wave.Start(31353,default,Now.AddSeconds(5));
        wave.Start(forge,default,Now.AddSeconds(1));
        return wave;
    }

    [Fact]
    public void Partial_missing_or_duplicate_elements_cannot_crash_or_authorize_an_unknown_sword()
    {
        var w = Returning(0,31329);
        var point = Center + 20f.Degrees().ToDirection()*17;
        Assert.True(Hint(w,true).shapeDistance.Contains(point));
        w.Observe(20f.Degrees(),0);
        Assert.True(Hint(w,true).shapeDistance.Contains(point));
        w.Observe(202f.Degrees(),0x21A);
        w.Observe(202f.Degrees(),0x21A);
        Assert.True(Hint(w,true).shapeDistance.Distance(point) > 0.6f);
        Assert.True(Hint(w,false,true).shapeDistance.Contains(point));
        w.Start(31336, 200f.Degrees(), Now.AddSeconds(2));
        w.Observe(20f.Degrees(),0x21A);
        Assert.True(Hint(w,true).shapeDistance.Contains(point)); // live cast takes precedence
        w.Finish(31337);
        var hints = new AIHints();
        w.Add(hints,true,false);
        Assert.Empty(hints.ForbiddenZones);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(179, false)]
    [InlineData(-179, true)]
    [InlineData(77, false)]
    public void Only_one_opposite_blade_inside_buffered_arena(float heading, bool fire)
    {
        var wave = Returning(heading, fire ? 31329u : 31330u);
        for (int i = -2; i <= 2; i++)
            wave.Observe((heading + i*10 + 2).Degrees(),fire ? 0x21A : 0x219);
        var zone = Hint(wave,fire,!fire);
        Assert.True(zone.shapeDistance.Contains(Center));
        var end = Plan(zone, Center + (heading+60).Degrees().ToDirection()*9);
        Assert.True(zone.shapeDistance.Distance(end) >= 0.6f);
        int hits = 0;
        for (int group = 0; group < 3; group++)
        for (int i = -2; i <= 2; i++)
        {
            var line = new SDRect(Center, (heading + group*120 + i*10).Degrees(),20,20,2);
            if (line.Contains(end)) { ++hits; Assert.Equal(0,group); }
            else Assert.True(line.Distance(end)>=0.6f);
        }
        Assert.Equal(1,hits);
    }

    [Fact]
    public void Actual_ice_cast_with_missing_status_still_produces_a_reachable_single_hit()
    {
        var wave = Returning(0,31329);
        wave.Start(31337, 200f.Degrees(), Now.AddSeconds(2));
        var hint = Hint(wave,true);
        Assert.Equal(Now.AddSeconds(2),hint.activation);
        var end = Plan(hint,Center + 40f.Degrees().ToDirection()*14);
        Assert.True(new SDRect(Center,20f.Degrees(),20,20,2).Contains(end));
    }

    [Theory]
    [InlineData(0,15)]
    [InlineData(45,8)]
    [InlineData(-149,17)]
    public void Opening_planner_exits_forward_swords(float heading, float radius)
    {
        var wave = new BladeWave(Center);
        wave.Start(31333,heading.Degrees(),Now.AddSeconds(5));
        var zone = Hint(wave);
        Assert.Equal(Now.AddSeconds(5),zone.activation);
        var player = Center + heading.Degrees().ToDirection()*radius;
        Assert.True(zone.shapeDistance.Contains(player));
        Assert.False(zone.shapeDistance.Contains(Plan(zone,player)));
        wave.Start(31334,default,Now.AddSeconds(4.9));
        Assert.Equal(Now.AddSeconds(4.9),Hint(wave).activation);
    }

    private static WPos Plan(AIHints.ForbiddenZone zone, WPos player)
    {
        var raw = new EncounterPlanningSnapshot(1108,1,15612,Now,new(-600,0,-300),5,true,false,Center,
            new ArenaBoundsCircle(19.5f),[new(zone.shapeDistance,zone.activation,EncounterHazardKind.Impact)],[],[],[]);
        var s = OrthosArenaGuard.ProtectExcalibur(raw,null);
        Assert.Equal(18.5f,s.Arena.Radius);
        var q = new NavigationRequest(Now, new(player.X,player.Z),new(-600,-300),25,6,null,s);
        var planner = new NavigationPlanner();
        // NavigationSurface revisits the route every 100ms. Simulate only the
        // executed slice, including waits, until the actual hit, not the route tail.
        while (q.Now < zone.activation)
        {
            var route = planner.Plan(q,default);
            var tick = Math.Min(0.1,(zone.activation-q.Now).TotalSeconds);
            var pos = q.Position;
            double t = 0;
            foreach (var step in route.Points)
            {
                if (step.Seconds > tick)
                {
                    pos = Vector2.Lerp(pos,step.Position,(float)((tick-t)/(step.Seconds-t)));
                    break;
                }
                pos = step.Position;
                t = step.Seconds;
            }
            Assert.True(Vector2.Distance(pos,q.Goal)<=18.51f);
            q = q with { Position=pos, Now=q.Now.AddSeconds(tick) };
        }
        var end = new WPos(q.Position.X,q.Position.Y);
        Assert.True(zone.shapeDistance.Distance(end)>=0.6f,$"at impact {end} clearance={zone.shapeDistance.Distance(end)}");
        return end;
    }
}
