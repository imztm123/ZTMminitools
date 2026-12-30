#nullable enable
using System.Reflection;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Runtime;
using NewFolder3;
using Xunit;

namespace FsdInteractionChecks;

public sealed class LegacyConfigurationTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ddh-migration-");
    private readonly IDalamudPluginInterface _plugin = DispatchProxy.Create<IDalamudPluginInterface, Host>();
    private readonly IPluginLog _log = DispatchProxy.Create<IPluginLog, Host>();
    private Host Store => (Host)_plugin;
    private Host Log => (Host)_log;
    private string Legacy => Path.Combine(_folder.FullName,"NewFolder3.json");

    public LegacyConfigurationTests() => Store.File = new FileInfo(Path.Combine(_folder.FullName,"DeepDungeonHelper.json"));

    public class Host : DispatchProxy
    {
        public FileInfo File = null!;
        public Configuration? Current;
        public Exception? Failure;
        public int Saves, Reads;
        public readonly List<string> Warnings = new();
        public int Imports;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method?.Name)
            {
                case "get_ConfigFile": return File;
                case "GetPluginConfig": ++Reads; return Current;
                case "SavePluginConfig":
                    ++Saves;
                    if (Failure != null) throw Failure;
                    Current = (Configuration)args![0]!;
                    System.IO.File.WriteAllText(File.FullName,"saved");
                    return null;
                case "Warning":
                    Warnings.Add(string.Join(" ",args!.SelectMany(a=>a is object[] parameters ? parameters : new[]{a})));
                    return null;
                case "Information": ++Imports; return null;
                default: throw new NotSupportedException(method?.Name);
            }
        }
    }

    private Configuration Load(out bool pending) => ConfigurationUpgrade.Load(_plugin,_log,out pending);

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"Fsd":null}""")]
    [InlineData("""{"fsd":{}}""")]
    [InlineData("""{"Fsd":"test"}""")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("")]
    [InlineData("{broken")]
    [InlineData("""{"Fsd":{"Farming":null}}""")]
    [InlineData("""{"Fsd":{"Rotation":null}}""")]
    [InlineData("""{"Fsd":{"AutoSprintCustomSkipStatusIds":{"$values":"bad"}}}""")]
    [InlineData("""{"AutoYAxisAdjustment":true,"Fsd":{"AutoSprint":true,"RecoveryPotionHpThresholdPercent":101}}""")]
    [InlineData("""{"Fsd":{"NecromancerFsdLoopCount":0}}""")]
    [InlineData("""{"Fsd":{"Farming":{"Mode":900}}}""")]
    [InlineData("""{"Fsd":{"RecoveryPotionHpThresholdPercent":"a-secret-marker"}}""")]
    public void Invalid_legacy_loads_clean_usable_defaults_without_writing_either_file(string contents)
    {
        File.WriteAllText(Legacy,contents);
        var original=File.ReadAllBytes(Legacy);
        var config=Load(out bool pending);
        Assert.True(pending);
        Assert.NotNull(config.Notifications);
        Assert.False(config.AutoYAxisAdjustment);
        Assert.False(config.Fsd.AutoSprint);
        Assert.Equal(new FsdSettings().RecoveryPotionHpThresholdPercent,config.Fsd.RecoveryPotionHpThresholdPercent);
        FsdSettingsValidator.ValidateOrThrow(config.Fsd);
        Assert.Equal(0,Store.Saves);
        Assert.Equal(0,Store.Reads);
        Assert.Equal(0,Log.Imports);
        Assert.DoesNotContain("a-secret-marker",Assert.Single(Log.Warnings));
        Assert.False(File.Exists(Store.File.FullName));
        Assert.Equal(original,File.ReadAllBytes(Legacy));
        // Ordinary edits must still save through the attached host.
        config.Save(config.Fsd);
        Assert.Same(config,Store.Current);
        Assert.Equal(original,File.ReadAllBytes(Legacy));
    }

    [Fact]
    public void Valid_legacy_retains_lists_settings_and_notifications_and_migrates_only_once()
    {
        var json="""
            {
              "$type":"NewFolder3.Configuration, NewFolder3",
              "AutoYAxisAdjustment":true,
              "Fsd":{
                "$type":"Old.MissingSettings, NoSuchAssembly",
                "Farming":{"DungeonId":3},
                "AutoSprint":true,
                "AutoSprintCustomSkipStatusIds":{"$type":"System.Collections.Generic.List","$values":[87654,87655]},
                "RecoveryPotionHpThresholdPercent":71
              },
              "Notifications":{"PlaySound":true}
            }
            """;
        File.WriteAllText(Legacy,json);
        var cfg=Load(out bool pending);
        Assert.False(pending);
        Assert.True(cfg.AutoYAxisAdjustment);
        Assert.Equal(0, cfg.ScreenshotKey);
        Assert.Equal(0, cfg.ScreenshotModifiers);
        Assert.True(cfg.Fsd.AutoSprint);
        Assert.Equal(3u,cfg.Fsd.Farming.DungeonId);
        Assert.Equal(71,cfg.Fsd.RecoveryPotionHpThresholdPercent);
        Assert.Equal(new uint[]{87654,87655},cfg.Fsd.AutoSprintCustomSkipStatusIds);
        Assert.True(cfg.Notifications.PlaySound);
        Assert.Equal(json,File.ReadAllText(Legacy));
        Assert.Same(cfg,Store.Current);
        Assert.Same(cfg,Load(out pending));
        Assert.False(pending);
        Assert.Equal(1,Store.Reads);
        Assert.Equal(1,Store.Saves);
        Assert.Equal(1,Log.Imports);
        Assert.Empty(Log.Warnings);
    }

    [Fact]
    public void Locked_legacy_can_migrate_normally_after_unlock()
    {
        const string json="""{"Fsd":{"AutoSprint":true},"Notifications":null}""";
        File.WriteAllText(Legacy,json);
        using (File.Open(Legacy,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
        {
            Assert.False(Load(out bool failed).Fsd.AutoSprint);
            Assert.True(failed);
            Assert.Contains("read",Assert.Single(Log.Warnings));
        }
        Assert.Equal(0,Store.Saves);
        var config=Load(out bool pending);
        Assert.False(pending);
        Assert.NotNull(config.Notifications);
        Assert.True(config.Fsd.AutoSprint);
        Assert.Equal(1,Store.Saves);
        Assert.Equal(json,File.ReadAllText(Legacy));
    }

    [Fact]
    public void Save_failure_preserves_legacy_no_false_success_or_retry_with_defaults()
    {
        const string json="""{"Fsd":{"AutoSprint":true}}""";
        File.WriteAllText(Legacy,json);
        Store.Failure=new IOException("private-file-path");
        var cfg=Load(out bool pending);
        Assert.True(pending);
        Assert.False(cfg.Fsd.AutoSprint);
        Assert.Equal(1,Store.Saves);
        Assert.Equal(0,Log.Imports);
        var warning=Assert.Single(Log.Warnings);
        Assert.Contains("save",warning);
        Assert.DoesNotContain("private-file-path",warning);
        Assert.Equal(json,File.ReadAllText(Legacy));
    }

    [Fact]
    public void Fresh_install_is_silent_and_does_not_write()
    {
        var config=Load(out bool pending);
        Assert.False(pending);
        Assert.Empty(Log.Warnings);
        Assert.Equal(0,Log.Imports);
        Assert.Equal(0,Store.Saves);
        Assert.NotNull(config.Notifications);
        FsdSettingsValidator.ValidateOrThrow(config.Fsd);
    }

    [Fact]
    public void Existing_config_always_wins_and_an_unreadable_current_file_is_not_reset()
    {
        File.WriteAllText(Legacy,"{}");
        File.WriteAllText(Store.File.FullName,"existing");
        Store.Current=new Configuration();
        Assert.Same(Store.Current,Load(out bool pending));
        Assert.False(pending);
        Store.Current=null;
        Assert.Throws<InvalidDataException>(()=>Load(out _));
        Assert.Equal("existing",File.ReadAllText(Store.File.FullName));
        Assert.Equal(0,Store.Saves);
        Assert.Empty(Log.Warnings);
    }

    [Theory]
    [InlineData(UiLanguage.Simplified,"默认设置","已保留")]
    [InlineData(UiLanguage.Traditional,"預設值","已保留")]
    [InlineData(UiLanguage.English,"default settings","unchanged")]
    public void Notice_identifies_file_and_recovery(UiLanguage language,string defaults,string retained)
    {
        string notice=ConfigurationUpgrade.FallbackNotice(language);
        Assert.Contains("NewFolder3.json",notice);
        Assert.Contains(defaults,notice);
        Assert.Contains(retained,notice);
    }

    public void Dispose()
    {
        File.Delete(Legacy);
        File.Delete(Store.File.FullName);
        _folder.Delete();
    }
}
