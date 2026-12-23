// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Reflection;

namespace NewFolder3;

internal static class ProductIdentity
{
	public const string DisplayName = "深宫引路人";
	public const string InternalName = "DeepDungeonHelper";
	public const string Command = "/ddh";
	public const string HostIdentity = InternalName + ".Plugin";

	public static string? ReleaseDate
	{
		get
		{
			try
			{
				foreach (object attribute in typeof(ProductIdentity).Assembly.GetCustomAttributes(typeof(AssemblyMetadataAttribute), false))
				{
					if (attribute is AssemblyMetadataAttribute metadata
						&& string.Equals(metadata.Key, "ReleaseDate", StringComparison.Ordinal)
						&& !string.IsNullOrWhiteSpace(metadata.Value))
					{
						return metadata.Value.Trim();
					}
				}
			}
			catch
			{
			}
			return null;
		}
	}
}