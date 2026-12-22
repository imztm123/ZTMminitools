namespace DeepDungeon.Fsd.Core;

public sealed class FloorObjectVisibilityTransition
{
	public FloorObjectVisibilityType Type { get; set; }

	public FloorObjectVisibilityTransitionKind Transition { get; set; }

	public uint BaseId { get; set; }

	public ulong GameObjectId { get; set; }

	public string ObjectKind { get; set; } = string.Empty;

	public byte NativeCurrentDistance { get; set; }

	public RawWorldPosition ObjectPosition { get; set; }

	public RawWorldPosition PlayerPosition { get; set; }

	public float DistanceXz { get; set; }

	public float Distance3d { get; set; }

	public int RelativeMilliseconds { get; set; }

	public int LastSeenRelativeMilliseconds { get; set; }

	public int? MillisecondsSinceAuthoritativeReveal { get; set; }
}
