#nullable enable
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using BossMod;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime;

namespace FsdInteractionChecks;

// Snapshot of the release immediately before profile B. The records are a
// minimum, not a ceiling: new dungeons may register additional encounters.
public sealed class MechanicProfileTests
{
    private const string Prefix="BossModReborn.Pathfinding.ObstacleMaps.";
    private static readonly Assembly Runtime=typeof(BossModuleRegistry).Assembly;

    private static IEnumerable<string[]> Entries(string kind)
    {
        using var reader=new StreamReader(typeof(MechanicProfileTests).Assembly.GetManifestResourceStream("DDH.MechanicBaseline")!);
        while (reader.ReadLine() is { } line)
        {
            var parts=line.Split('|');
            if(parts[0]==kind) yield return parts;
        }
    }

    [Fact]
    public void All_original_boss_ids_still_have_their_exact_factory_states_and_enum_bindings()
    {
        var expected=Entries("boss").ToArray();
        Assert.True(expected.Length>=49); // 48 regular bosses plus the special battle.
        foreach(var parts in expected)
        {
            var oid=uint.Parse(parts[1],NumberStyles.HexNumber,CultureInfo.InvariantCulture);
            var info=BossModuleRegistry.FindByOID(oid);
            Assert.NotNull(info);
            Assert.NotNull(info.ModuleFactory);
            Assert.Equal(parts[2],info.GroupID.ToString(CultureInfo.InvariantCulture));
            Assert.Equal(parts[3],info.ModuleType.FullName);
            Assert.Equal(parts[4],info.StatesType.FullName);
            Assert.Equal(parts[5],info.Maturity.ToString());
            Type?[] enums=[info.ObjectIDType,info.ActionIDType,info.StatusIDType,info.IconIDType,info.TetherIDType];
            Assert.Equal(parts.Skip(6),enums.Select(t=>t?.FullName??""));
        }
    }

    [Fact]
    public void Every_supported_zone_keeps_its_factory_maps_and_catalog_mapping()
    {
        var registry=(Dictionary<uint,ZoneModuleRegistry.Info>)typeof(ZoneModuleRegistry)
            .GetField("_modulesByCFC",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null)!;
        var maps=new BossMod.Pathfinding.ObstacleMapDatabase();
        using(var index=Runtime.GetManifestResourceStream(Prefix+"maplist.json")) maps.Load(index!);
        using var rules=JsonDocument.Parse(typeof(MechanicProfileTests).Assembly.GetManifestResourceStream("DDH.MechanicPolicy")!);
        var protectedAreas=rules.RootElement.GetProperty("KeepTerritories").EnumerateArray().Select(x=>x.GetUInt32()).ToHashSet();
        foreach(var dungeon in DungeonCatalog.All)
            foreach(var area in dungeon.TerritoryFloorRanges.Keys) Assert.Contains(area,protectedAreas);
        var expected=Entries("zone").ToArray();
        Assert.True(expected.Length>=50);
        foreach(var parts in expected)
        {
            uint area=uint.Parse(parts[1]),cfc=uint.Parse(parts[2]);
            Assert.True(registry.TryGetValue(cfc,out var item));
            Assert.NotNull(item.Factory);
            Assert.Equal(parts[3],item.ModuleType.FullName);
            Assert.True(item.Desc.Maturity>=BossModuleInfo.Maturity.WIP);
            Assert.True(maps.Entries.TryGetValue((area<<16)|cfc,out var entries));
            Assert.True(entries.Count>=int.Parse(parts[4]));
            foreach(var entry in entries)
            {
                using var stream=Runtime.GetManifestResourceStream(Prefix+entry.Filename);
                Assert.NotNull(stream);
                _=new BossMod.Bitmap(stream);
            }
        }
        Assert.Contains(Prefix+"607.218.1.bmp",Runtime.GetManifestResourceNames());
        Assert.Contains(Prefix+"607.218.2.bmp",Runtime.GetManifestResourceNames());
    }

    [Theory]
    [InlineData("MasterPlayer.MechanicRuntime.EncounterHintPlanner")]
    [InlineData("MasterPlayer.MechanicRuntime.EncounterDutyAdapters")]
    [InlineData("MasterPlayer.MechanicRuntime.MechanicSession")]
    [InlineData("MasterPlayer.MechanicRuntime.MechanicWorldFeed")]
    [InlineData("MasterPlayer.MechanicRuntime.Pt20HintAdapter")]
    [InlineData("DeepDungeon.MechanicPlanning.AutomaticPlanner" + "\u0060" + "1")]
    [InlineData("BossMod.Autorotation.RotationModuleManager")]
    [InlineData("BossMod.Endwalker.Trial.T02Hydaelyn.T02Hydaelyn")]
    [InlineData("BossMod.Stormblood.Dungeon.D09DrownedCityOfSkalla.D092TheOldOne.SID")]
    [InlineData("BossMod.Shadowbringers.Ultimate.TEA.TEAConfig")]
    [InlineData("BossMod.Endwalker.Ultimate.TOP.AID")]
    [InlineData("BossMod.Shadowbringers.Alliance.A33RedGirl.SID")]
    public void Shared_runtime_contract_kept(string name) => Assert.NotNull(Runtime.GetType(name));

    [Fact]
    public void Selected_profile_and_tw_diagnostic_describe_the_runtime_actually_loaded()
    {
        var calcs=Runtime.GetManifestResourceNames();
        const string unrelated=Prefix+"1010.812.1.bmp";
#if DDH_FULL_RUNTIME
        Assert.Contains(unrelated,calcs);
        Assert.True(BossModuleRegistry.RegisteredModules.Count>=1000);
#else
        Assert.DoesNotContain(unrelated,calcs);
        Assert.DoesNotContain(BossModuleRegistry.RegisteredModules.Values,
            x=>x.ModuleType.Namespace=="BossMod.Endwalker.Ultimate.TOP");
#endif
#if DDH_TW
        var meta=typeof(RunHost).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(x=>x.Key=="TwMechanic");
        if (meta!=null)
            Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Runtime.Location))),meta.Value);
#endif
    }
}
