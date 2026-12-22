using System.IO;

namespace DeepDungeon.Fsd.Dalamud.Map;

internal static class FloorMapSource
{
	internal static ILiveFloorMaps? Live { get; } = null;

	internal static bool UsesBuiltIn { get; private set; } = Live == null;

	internal static ILiveFloorMaps? ActiveLive
	{
		get
		{
			if (!UsesBuiltIn)
			{
				return Live;
			}
			return null;
		}
	}

	internal static void Select(bool builtIn)
	{
		bool flag = (Live == null) | builtIn;
		if (UsesBuiltIn != flag)
		{
			UsesBuiltIn = flag;
			FloorMap.Reset();
		}
	}

	internal static Stream OpenBuiltIn(FloorMapKey key)
	{
		return typeof(FloorMap).Assembly.GetManifestResourceStream($"Fsd.FloorMaps.{key}.map.gz") ?? throw new InvalidDataException("缺少此版型的内建底图。");
	}
}
