using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public class StartupReviewTests
{
    [Theory]
    [InlineData("true",true)]
    [InlineData("false",false)]
    [InlineData("null",null)]
    [InlineData("1",null)]
    [InlineData("\"true\"",null)]
    [InlineData("{}",null)]
    public void Review_only_trusts_exact_ae_setting(string value,bool? expected)
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var folder = Path.Combine(temp.FullName,"DeepDungeonHelper");
            var config = Path.Combine(temp.FullName,"AEAssist4.json");
            bool? Read() => FsdEngine.ReadSavedProactive(FsdRotationProvider.AEAssist4,folder);
            Assert.Null(Read());
            File.WriteAllText(config,"{\"ProactiveAttackEnabled\":true}");
            Assert.Null(Read());
            File.WriteAllText(config,"{\"CombatRoutine\":{\"ProactiveAttackEnabled\":"+value+"}}");
            Assert.Equal(expected,Read());
            foreach (var provider in Enum.GetValues<FsdRotationProvider>())
                if (provider != FsdRotationProvider.AEAssist4) Assert.Null(FsdEngine.ReadSavedProactive(provider,folder));
            File.WriteAllText(config,"{\"CombatRoutine\":");
            Assert.Null(Read());
        }
        finally { temp.Delete(true); }
    }
}
