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

    [Theory]
    [InlineData(false, 31330, 31336)]
    [InlineData(true, 31329, 31337)]
    public void Return_uses_the_actual_launch_diameter_even_if_every_charge_heading_is_zero(
        bool fire, uint forge, uint needed)
    {
        // CN 2026-12-29 18:05:58.259 UTC. All 15 actors from the combat snapshot.
        (uint Id, WPos Position)[] actors = [
            (31337, new(-603.4181f, -319.50867f)),
            (31335, new(-584.86304f, -287.28168f)),
            (31336, new(-619.5316f, -296.5896f)),
            (31337, new(-606.775f, -318.62366f)),
            (31335, new(-582.8794f, -290.0893f)),
            (31336, new(-612.7566f, -284.87073f)),
            (31336, new(-615.198f, -287.31213f)),
            (31337, new(-600f, -319.81384f)),
            (31335, new(-587.3045f, -284.84015f)),
            (31335, new(-581.41455f, -293.23267f)),
            (31335, new(-580.52954f, -296.55914f)),
            (31336, new(-618.616f, -293.26312f)),
            (31337, new(-596.5515f, -319.50867f)),
            (31337, new(-593.225f, -318.62366f)),
            (31336, new(-617.1817f, -290.15033f)),
        ];
        var w = Returning(180,forge);
        foreach (var (id, at) in actors)
            w.ObserveSword(at, id == 31336 ? 0x219 : id == 31337 ? 0x21A : 0);
        var forecast = Hint(w, fire, !fire);
        var oldDeathPoint = new WPos(-600,-284.5f);
        Assert.Equal(!fire,forecast.shapeDistance.Contains(oldDeathPoint));
        var start = new WPos(-592, -286);
        var prestaged = Plan(forecast, start);

        foreach (var (id, at) in actors)
            w.Start(id, default, Now.AddSeconds(2), at);
        var live = Hint(w, fire, !fire);
        Assert.Equal(Now.AddSeconds(2), live.activation);
        Assert.Equal(!fire,live.shapeDistance.Contains(oldDeathPoint));
        Assert.True(live.shapeDistance.Distance(prestaged) >= 0.6f);
        var end = Plan(live,prestaged);
        // Check actual sword positions independently of the forecast masks.
        var contacts = actors.Where(a => new SDRect(Center,Angle.FromDirection(a.Position-Center),20,20,2).Contains(end)).ToArray();
        Assert.Equal(needed, Assert.Single(contacts).Id);
    }

    [Fact]
    public void Forge_has_time_to_preposition_but_must_never_delay_live_charge()
    {
        var w = new BladeWave(Center);
        w.Start(31333, default, Now.AddSeconds(1));
        w.Finish(31334);
        w.Start(32701,default,Now.AddSeconds(6));
        Assert.Equal(Now.AddSeconds(9.4), Hint(w).activation);
        w.Finish(31335);
        w.Start(31333, default, Now.AddSeconds(12));
        w.Finish(31334);
        w.Start(31353, default, Now.AddSeconds(18));
        Assert.InRange(Hint(w).activation,Now.AddSeconds(30),Now.AddSeconds(31));
        w.Start(31330,default,Now.AddSeconds(25.15));
        Assert.InRange(Hint(w).activation,Now.AddSeconds(30),Now.AddSeconds(31.3));
        w.Start(31336,default,Now.AddSeconds(31),Center+new WDir(0,19.8f));
        w.Start(31330,default,Now.AddSeconds(29));
        Assert.Equal(Now.AddSeconds(31),Hint(w,false,true).activation);
    }

    [Fact]
    public void Missing_launch_position_cannot_recolour_a_sword_and_neutral_overrides_stale_element()
    {
        var w = Returning(0,31329);
        var at = Center + new WDir(0,19.8f);
        var point = Center + new WDir(0,17);
        w.ObserveSword(Center,0x21A);
        w.Start(31337,default,Now.AddSeconds(2),Center);
        Assert.True(Hint(w,true).shapeDistance.Contains(point));
        w.ObserveSword(at,0x21A);
        Assert.False(Hint(w,true).shapeDistance.Contains(point));
        w.Start(31335,default,Now.AddSeconds(2),at);
        w.ObserveSword(at,0x21A);
        Assert.True(Hint(w,true).shapeDistance.Contains(point));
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
