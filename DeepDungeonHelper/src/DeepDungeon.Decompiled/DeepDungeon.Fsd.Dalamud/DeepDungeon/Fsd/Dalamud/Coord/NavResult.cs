using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal readonly record struct NavResult(NavOutcome Outcome, NavigationRegionExhaustion? Exhaustion = null);
