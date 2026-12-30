#nullable enable
using System.IO.Compression;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using BossMod;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using MasterPlayer.MechanicRuntime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class UpperFloorSafetyTests
{
    private sealed class Grid : INavigationGrid
    {
        public int Width => 256;
        public int Height => 256;
        public (int x,int y) WorldToGrid(Vector3 p) => ((int)(p.X*2+128),(int)(p.Z*2+128));
        public Vector3 GridToWorld(int x,int y) => new((x-128)*0.5f+0.25f,0,(y-128)*0.5f+0.25f);
        public bool IsFree(int x,int y) => x>=0 && x<Width && y>=0 && y<Height;
        public bool CanStand(Vector3 p) => Math.Abs(p.X)<64 && Math.Abs(p.Z)<64;
        public bool CanTraverse(Vector3 from,Vector3 to) => CanStand(from)&&CanStand(to);
    }

    private readonly WorldState _world = (WorldState)RuntimeHelpers.GetUninitializedObject(typeof(WorldState));
    private readonly Actor _player = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
    private readonly AIHints _hints = new();
    private readonly UpperFloorHazards _adapter = new();
    private readonly DateTime _now = new(2026,12,30,0,10,0,DateTimeKind.Utc);

    private Actor Spawn(uint dungeon, int floor, ushort zone, uint name, uint id, float seconds)
    {
        typeof(WorldState).GetField("Actors")!.SetValue(_world,new ActorState());
        _world.Frame.Timestamp = _now;
        _world.CurrentZone = zone;
        _adapter.Begin(zone,dungeon,(byte)floor);
        var a = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
        a.InstanceID = 101;
        a.NameID = name;
        a.Type = ActorType.Enemy;
        a.PosRot = new(0,0,0,0);
        a.HitboxRadius = 2;
        a.CastInfo = new ActorCastInfo { Action = new(BossMod.ActionType.Spell,id), TotalTime = seconds-.3f };
        _world.Actors.Actors.Add(a.InstanceID,a);
        return a;
    }

    [Theory]
    [InlineData(1,137,601,5404,6372,23,2.5f,false,6f)]
    [InlineData(1,184,606,5470,7079,12,4.5f,true,6f)]
    [InlineData(1,198,607,5415,7082,9,2.5f,true,6f)]
    [InlineData(2,87,775,7374,12462,12,4,true,6f)]
    [InlineData(2,74,784,7357,12220,56,3,false,6f)]
    [InlineData(2,77,784,7359,12225,28,4,false,6f)]
    [InlineData(2,78,784,7360,12227,36,5,false,6f)]
    [InlineData(2,88,775,7373,12458,39,1,false,18.6f)]
    [InlineData(2,95,785,7389,12298,36,6,false,6f)]
    [InlineData(3,53,1104,12180,32496,3,4,false,6f)]
    [InlineData(3,75,1106,12209,33194,25,5,false,6f)]
    [InlineData(3,77,1106,12203,32680,44,2,false,18.6f)]
    [InlineData(4,53,1286,14173,44729,13,4,true,6f)]
    [InlineData(4,57,1286,14168,42144,26,5,false,6f)]
    [InlineData(4,64,1287,14181,42512,13,10,false,6f)]
    [InlineData(4,72,1288,14195,42771,6,5,false,6f)]
    [InlineData(4,94,1290,14219,44350,4,5,false,6f)]
    public void Actual_local_planner_escapes_before_the_hit(int dungeon,int floor,int zone,int name,int action,
        float start,float seconds,bool ring,float speed)
    {
        var a = Spawn((uint)dungeon,floor,(ushort)zone,(uint)name,(uint)action,seconds);
        a.IsDead = UpperFloorHazards.PostDeath((ushort)zone,(uint)name,(uint)action);
        _player.PosRot = new(start,0,0,0);
        bool wide = _adapter.Inject(_hints,_world,_player,()=>speed);
        _adapter.Inject(_hints,_world,_player,()=>speed);
        var s = EoHighFloorHints.Capture((ushort)zone,_now,_player.Position,_hints,wide,_world)!;
        var hazard = Assert.Single(s.Hazards);
        Assert.Equal(a.InstanceID,hazard.SourceId);
        Assert.True(hazard.Shape.Contains(_player.Position));
        var q = new NavigationRequest(_now,new(start,0),new(start,0),25f,speed,new Grid(),s);
        if (ring)
        {
            var attack = AttackRegionGoal.Create((_,p)=>p,(p,t,r,_)=>Vector3.Distance(p,t)<=r);
            attack.Observe(42,Vector3.Zero,23,25);
            q = q with { Region = attack, Goal = Vector2.Zero };
        }
        var planner = new NavigationPlanner();
        var end = q.Position;
        for (int i=0; i<48 && hazard.Shape.Contains(new(end.X,end.Y)); ++i)
        {
            var route = planner.Plan(q,default);
            Assert.True(route.Points.Length>0,route.Reason);
            foreach (var point in route.Points)
            {
                q = q with { Now = q.Now.AddSeconds(Vector2.Distance(end,point.Position)/q.Speed) };
                end = point.Position;
            }
            q = q with { Position=end };
        }
        Assert.False(hazard.Shape.Contains(new(end.X,end.Y)),end.ToString());
        Assert.True(q.Now <= hazard.Activation,q.Now.Subtract(_now).ToString());
        if (ring) Assert.True(end.Length() < 8);
        _hints.Clear();
        a.CastInfo=null;
        Assert.False(_adapter.Inject(_hints,_world,_player,()=>speed));
        Assert.Empty(_hints.ForbiddenZones);
    }

    [Fact]
    public void Real_aoes_survive_an_unreachable_blast_and_verified_cover()
    {
        var a=Spawn(3,77,1106,12203,32680,2);
        _player.PosRot=new(8,0,0,0);
        var existing=new SDCircle(_player.Position,4);
        _hints.AddForbiddenZone(existing,_now.AddSeconds(1),50,singleImpact:true);
        Assert.False(_adapter.Inject(_hints,_world,_player,()=>6));
        Assert.Same(existing,Assert.Single(_hints.ForbiddenZones).shapeDistance);
        _player.PosRot=new(48,0,0,0);
        Assert.False(_adapter.Inject(_hints,_world,_player,()=>18.6f,(_,_)=>true));
        Assert.Single(_hints.ForbiddenZones);
        Assert.True(_adapter.Inject(_hints,_world,_player,()=>18.6f,(_,_)=>false));
        Assert.Equal(2,_hints.ForbiddenZones.Count);
        Assert.True(_hints.ForbiddenZones[1].shapeDistance.Contains(new(51,0)));
        Assert.False(_hints.ForbiddenZones[1].shapeDistance.Contains(new(53,0)));
        a.IsDead=true;
        _hints.Clear();
        Assert.False(_adapter.Inject(_hints,_world,_player,()=>6));
        Assert.Empty(_hints.ForbiddenZones);
        Assert.False(UpperFloorHazards.Reachable(40,25,6,2));
        Assert.True(UpperFloorHazards.Reachable(40,25,18.6f,2));
    }

    [Fact]
    public void PT_cones_lines_and_mortal_gaze_are_not_interchangeable()
    {
        var a=Spawn(4,68,1287,14186,44746,3);
        _adapter.Inject(_hints,_world,_player,()=>6);
        var cone = Assert.Single(_hints.ForbiddenZones).shapeDistance;
        Assert.True(cone.Contains(new(0,7)));
        Assert.False(cone.Contains(new(7,0)));
        Assert.False(cone.Contains(new(0,-5)));
        Assert.Empty(_hints.ForbiddenDirections);
        _hints.Clear();
        a=Spawn(4,98,1290,14221,44354,3);
        _adapter.Inject(_hints,_world,_player,()=>6);
        var line=Assert.Single(_hints.ForbiddenZones).shapeDistance;
        Assert.True(line.Contains(new(3,52)));
        Assert.False(line.Contains(new(5,10)));
        _hints.Clear();
        a.CastInfo!.Action=new(BossMod.ActionType.Spell,44355);
        _adapter.Inject(_hints,_world,_player,()=>6);
        Assert.Empty(_hints.ForbiddenZones);
    }

    [Fact]
    public void A_partial_donut_retains_the_rear_opening_without_losing_the_other_circle()
    {
        Spawn(4,57,1286,14167,42091,4);
        _hints.AddForbiddenZone(new SDDonut(default,3,30),_now.AddSeconds(4),singleImpact:true);
        _hints.AddForbiddenZone(new SDDonut(new(20,0),3,30),_now.AddSeconds(4),singleImpact:true);
        _adapter.Inject(_hints,_world,_player,()=>6);
        Assert.Equal(2,_hints.ForbiddenZones.Count);
        var sector=Assert.Single(_hints.ForbiddenZones,x=>x.Source==101).shapeDistance;
        Assert.False(sector.Contains(new(0,-15)));
        Assert.True(sector.Contains(new(0,15)));
    }

    [Theory]
    [InlineData(42578,42749,14193,1288,73,1)]
    [InlineData(42748,42746,14193,1288,74,1)]
    [InlineData(42516,42517,14182,1287,61,1)]
    [InlineData(42214,42215,14178,1287,64,1)]
    [InlineData(42216,42217,14178,1287,64,1)]
    [InlineData(44759,44760,14198,1288,75,3)]
    public void Second_wave_requires_a_receipt_and_clears_on_last_distinct_hit(
        int first,int follow,int name,int zone,int floor,int count)
    {
        var a=Spawn(4,floor,(ushort)zone,(uint)name,(uint)first,4);
        _adapter.Inject(_hints,_world,_player,()=>6);
        Assert.Empty(_hints.ForbiddenZones);
        a.CastInfo=null;
        _adapter.Effect(a,(uint)first,3,_now,default,false);
        for(int i=0;i<count;++i)
        {
            _hints.Clear();
            _adapter.Inject(_hints,_world,_player,()=>6);
            var zone2=Assert.Single(_hints.ForbiddenZones);
            if (first is 42578 or 42748)
                Assert.Equal(first==42748,zone2.shapeDistance.Contains(new(1,1)));
            _adapter.Effect(a,(uint)follow,(uint)i+4,_now.AddMilliseconds(100+i*50),default,false);
            _adapter.Effect(a,(uint)follow,(uint)i+4,_now.AddMilliseconds(100+i*50),default,false);
        }
        _hints.Clear();
        _adapter.Inject(_hints,_world,_player,()=>6);
        Assert.Empty(_hints.ForbiddenZones);
        _adapter.Effect(a,(uint)first,11,_now,default,false);
        _world.Frame.Timestamp=_now.AddSeconds(6);
        _adapter.Inject(_hints,_world,_player,()=>6);
        Assert.Empty(_hints.ForbiddenZones);
    }

    [Fact]
    public void Only_verified_cast_bindings_on_ordinary_floors_are_active()
    {
        var a=Spawn(3,73,1106,12203,32680,2);
        foreach (var x in new (uint Dungeon,byte Floor,ushort Zone)[]{ (3,80,1106),(2,74,1106),(3,84,1106),(3,73,1107),(3,99,1108),(4,1,1333) })
        {
            _adapter.Begin(x.Zone,x.Dungeon,x.Floor);
            Assert.False(_adapter.Inject(_hints,_world,_player,()=>6));
            Assert.Empty(_hints.ForbiddenZones);
        }
        a.NameID=12202;
        _adapter.Begin(1106,3,73);
        _adapter.Inject(_hints,_world,_player,()=>6);
        Assert.Empty(_hints.ForbiddenZones);
        Assert.False(EoHighFloorHints.Applies(1106,3,73,false));
        Assert.False(EoHighFloorHints.Applies(1290,4,98,false));
    }

    [Fact]
    public void Deepeye_uses_spacing_not_a_synthetic_cast_or_perpetual_kiting()
    {
        var t=RangedSpacing.Profile(3,84,12210,2,1);
        Assert.Equal(32738u,t.Action);
        Assert.Equal(8,t.Radius);
        Assert.Null(EoHighFloorHints.Shape(32738,default,default));
        Assert.Equal(default,RangedSpacing.Profile(3,84,12218,2,1));
        Assert.Equal(default,RangedSpacing.Profile(3,90,12210,2,1));
        Assert.Equal(default,RangedSpacing.Profile(4,84,12210,2,1));
        Assert.Null(RangedSpacing.Choose(new(0,0,4),default,8,5,x=>x));
        Assert.Null(RangedSpacing.Choose(new(0,0,9.2f),default,8,15,x=>x));
        Assert.Null(RangedSpacing.Choose(new(0,0,3),default,8,15,x=>null));
        Assert.Null(RangedSpacing.Choose(new(0,0,3),default,8,15,x=>x+new Vector3(0,4,0)));
        var stand=RangedSpacing.Choose(new(0,0,4),default,8,15,x=>x);
        Assert.InRange(stand!.Value.Length(),9.99f,10.01f);
        var detour=RangedSpacing.Choose(new(0,0,3),default,8,15,x=>x.X>2?x:null);
        Assert.True(detour?.X>2 && detour?.Z>=3);
        Assert.False(RangedSpacing.ClearOfNewPulls(default,new(0,0,9),new(2,0,6)));
        Assert.True(RangedSpacing.ClearOfNewPulls(default,new(0,0,9),new(0,0,-3)));
        var s=new RangedSpacing();
        Assert.True(s.Begin(2,false,_now));
        Assert.False(s.Begin(2,false,_now.AddSeconds(4)));
        Assert.True(s.Begin(2,true,_now.AddSeconds(5)));
        Assert.False(s.Begin(2,true,_now.AddSeconds(6)));
        Assert.False(s.Begin(2,true,_now.AddSeconds(7)));
    }

    [Fact]
    public void Real_log_export_contains_both_gaze_and_instant_coverage_without_player_names()
    {
        var a=Spawn(3,84,1107,12210,32737,1);
        var gaze=new DeepDungeonGaze();
        gaze.Update(_world,3,84,false,new(0,-4),0,_now,_hints,_now);
        gaze.Trace(_now,[],null);
        _adapter.Effect(a,32738,11,_now,new(0,-4),true);
        var dir=Directory.CreateTempSubdirectory("ddh-gaze-");
        try
        {
            using var run=new DeepDungeonRunRecorder("DeepDungeonIdle-ddrun","test",dir.FullName);
            while(gaze.TryReadTrace(out var g)) run.Record("dungeon-gaze",new { mode="test", detail=g });
            while(_adapter.TryReadTrace(out var h)) run.Record("floor-cast-safety",h);
            var zip=DeepDungeonRunLogExporter.Export(dir.FullName,dir.FullName,"test",DateTime.UtcNow,Path.GetFileName(run.FilePath));
            using var archive=ZipFile.OpenRead(zip);
            using var reader=new StreamReader(Assert.Single(archive.Entries,e=>e.Name.EndsWith(".jsonl")).Open());
            string data=reader.ReadToEnd();
            Assert.Contains("dungeon-gaze",data);
            Assert.Contains("floor-cast-safety",data);
            Assert.Contains("32738",data);
            Assert.DoesNotContain("playerName",data,StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (dir.Parent?.FullName==new DirectoryInfo(Path.GetTempPath()).FullName.TrimEnd(Path.DirectorySeparatorChar) &&
                dir.Name.StartsWith("ddh-gaze-")) dir.Delete(true);
        }
    }

    [Fact]
    public unsafe void Only_verified_runtime_layout_and_correct_local_character_can_match()
    {
#if DDH_TW
        Assert.False(GazeMotionCompat.Available);
#else
        Assert.True(GazeMotionCompat.Available);
        FFXIVClientStructs.FFXIV.Client.Game.Character.Character character = default;
        var addr = (nint)(&character);
        Assert.Null(GazeMotionCompat.Read(addr));
        character.MoveController.OwnerObject=(FFXIVClientStructs.FFXIV.Client.Game.Character.BattleChara*)addr;
        var storage = new Span<byte>((void*)addr,sizeof(FFXIVClientStructs.FFXIV.Client.Game.Character.Character));
        BitConverter.TryWriteBytes(storage[0x3c0..],1.25f);
        var before=storage.ToArray();
        Assert.Equal(1.25f,GazeMotionCompat.Read(addr));
        Assert.False(GazeMotionCompat.Correct(addr,1.24f,2f));
        Assert.False(GazeMotionCompat.Correct(addr,1.25f,float.NaN));
        Assert.True(GazeMotionCompat.Correct(addr,1.25f,2f));
        Assert.Equal(2f,GazeMotionCompat.Read(addr));
        BitConverter.TryWriteBytes(storage[0x3c0..],1.25f);
        Assert.True(storage.SequenceEqual(before));
        storage[0x3f0]=2;
        Assert.False(GazeMotionCompat.Correct(addr,1.25f,2f));
#endif
    }

    [Theory]
    [InlineData(3,54,1104,12180,32496)]
    [InlineData(3,96,1108,12223,32874)]
    [InlineData(4,73,1288,14195,42771)]
    [InlineData(4,98,1290,14219,44350)]
    public void Death_cast_survives_loss_of_targetability_but_not_despawn(int d,int floor,int zone,int name,int id)
    {
        var actor=Spawn((uint)d,floor,(ushort)zone,(uint)name,(uint)id,4);
        actor.IsDead=true;
        actor.IsAlly=true; // the game's target category is no longer Enemy
        actor.IsTargetable=false;
        void Inject()
        {
            _hints.Clear();
            if (zone==1108) EoHighFloorHints.Inject(_hints,_world);
            _adapter.Inject(_hints,_world,_player,()=>6);
        }
        Inject();
        Assert.Single(_hints.ForbiddenZones);
        actor.NameID++;
        Inject();
        Assert.Empty(_hints.ForbiddenZones);
        --actor.NameID;
        actor.IsDestroyed=true;
        Inject();
        Assert.Empty(_hints.ForbiddenZones);
    }

    [Theory]
    [InlineData(57,1104,12179,32491,32494)]
    [InlineData(57,1104,12179,32492,32493)]
    [InlineData(72,1106,12202,33193,32654)]
    [InlineData(76,1106,12203,33195,32680)]
    [InlineData(85,1107,12215,32748,32749)]
    public void Orthos_followups_wait_for_first_hit_and_do_not_double_count_the_same_cast(
        int floor,int zone,int name,int first,int second)
    {
        var actor=Spawn(3,floor,(ushort)zone,(uint)name,(uint)first,3);
        _adapter.Effect(actor,(uint)first,41,_now,default,false);
        _adapter.Inject(_hints,_world,_player,()=>6);
        Assert.Empty(_hints.ForbiddenZones);
        actor.CastInfo=null;
        _adapter.Inject(_hints,_world,_player,()=>6);
        var danger=Assert.Single(_hints.ForbiddenZones);
        Assert.False(danger.SingleImpact);
        if (first==32491)
        {
            Assert.True(danger.shapeDistance.Contains(new(0,-5)));
            Assert.False(danger.shapeDistance.Contains(new(0,5)));
        }
        _hints.Clear();
        _adapter.Effect(actor,(uint)second,42,_now.AddMilliseconds(500),default,false);
        _adapter.Inject(_hints,_world,_player,()=>6);
        Assert.Empty(_hints.ForbiddenZones);
    }

    [Fact]
    public void Optional_probe_failure_preserves_prior_hints_and_is_reported_only_once()
    {
        Spawn(3,76,1106,12203,32680,2);
        var first=new SDCircle(default,6);
        _hints.AddForbiddenZone(first,_now.AddSeconds(1),11,singleImpact:true);
        int reads=0;
        float Unavailable(){ ++reads; throw new InvalidOperationException("motion provider"); }
        for(int i=0;i<5;i++) Assert.False(_adapter.Inject(_hints,_world,_player,Unavailable));
        Assert.Equal(1,reads);
        Assert.Same(first,Assert.Single(_hints.ForbiddenZones).shapeDistance);
        Assert.True(_adapter.TryReadTrace(out var log));
        Assert.Contains("supplement-failed",JsonSerializer.Serialize(log));
        Assert.False(_adapter.TryReadTrace(out _));
        _adapter.Begin(1106,3,77);
        _player.PosRot = new(41,0,0,0);
        Assert.True(_adapter.Inject(_hints,_world,_player,()=>15));
    }
}
