using System;

namespace DeepDungeon.Fsd.Core;

public sealed class DetailedMapEvidenceBatch
{
	public const int CurrentSchemaVersion = 1;

	public const int MaximumFloorCount = 32;

	public int SchemaVersion { get; init; } = 1;

	public DetailedMapFloorEvidence[] Floors { get; init; } = Array.Empty<DetailedMapFloorEvidence>();
}
