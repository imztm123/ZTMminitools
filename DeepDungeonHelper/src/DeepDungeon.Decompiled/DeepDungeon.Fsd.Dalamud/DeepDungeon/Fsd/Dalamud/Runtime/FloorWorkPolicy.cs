namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal readonly record struct FloorWorkPolicy(bool SearchHoard, bool DiscoveryOnly, bool HarvestChests, bool OpenGold, bool OpenSilver, bool OpenBronze, bool AllowBandedOnHarvest = true);
