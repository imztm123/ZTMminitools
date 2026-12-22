namespace DeepDungeon.Fsd.Core;

public static class FloorTerrainProfile
{
	public const float BakedBodyRadius = 0.5f;

	public static int LayoutIndex(byte initializationType)
	{
		return initializationType switch
		{
			1 => 0, 
			2 => 1, 
			5 => 2, 
			_ => -1, 
		};
	}
}
