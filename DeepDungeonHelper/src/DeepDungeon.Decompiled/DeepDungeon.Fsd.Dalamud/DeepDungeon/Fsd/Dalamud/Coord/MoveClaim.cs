using System.Numerics;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

public readonly record struct MoveClaim(int Priority, IClaimVerb? Verb, long RevalidateAt = -1L)
{
	public static readonly MoveClaim None = new MoveClaim(int.MaxValue, null, -1L);

	public static MoveClaim Hold(int priority)
	{
		return new MoveClaim(priority, default(HoldVerb), -1L);
	}

	public static MoveClaim To(int priority, Vector3 dest, float radius = 0.1f, NavigationPath? path = null)
	{
		return new MoveClaim(priority, new GoToVerb(dest, radius)
		{
			Path = path
		}, -1L);
	}
}
