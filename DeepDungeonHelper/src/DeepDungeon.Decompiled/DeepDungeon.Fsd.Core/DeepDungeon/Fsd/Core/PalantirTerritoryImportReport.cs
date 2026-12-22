using System;
using System.Collections.Generic;
using System.Linq;

namespace DeepDungeon.Fsd.Core;

public sealed class PalantirTerritoryImportReport
{
	public const int CurrentSchemaVersion = 1;

	public int SchemaVersion { get; init; } = 1;

	public string SourceSchema { get; init; } = "palantir-markers-sqlite-v1";

	public string SourceFileName { get; init; } = string.Empty;

	public uint TerritoryId { get; init; }

	public DateTime SavedAtUtc { get; init; }

	public string CoordinateClassificationAlgorithm { get; init; } = "pt-target-territory-finite-abs-le-1000-v1";

	public string CoordinateClassificationScope { get; init; } = "Magnitude classification applies only to Pilgrim's Traverse Territory 1283.";

	public int SourceMarkerCount { get; init; }

	public int ValidMarkerCount { get; init; }

	public int QuarantinedMarkerCount { get; init; }

	public SortedDictionary<string, int> QuarantineReasonCounts { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);

	public PalantirSourceMarkerRecord[] Records { get; init; } = Array.Empty<PalantirSourceMarkerRecord>();

	public static PalantirTerritoryImportReport Create(string sourceFileName, uint territoryId, IReadOnlyList<PalantirSourceMarkerRecord> sourceRecords, DateTime savedAtUtc)
	{
		PalantirSourceMarkerRecord[] array = sourceRecords.ToArray();
		SortedDictionary<string, int> sortedDictionary = new SortedDictionary<string, int>(StringComparer.Ordinal);
		int num = 0;
		for (int i = 0; i < array.Length; i++)
		{
			string quarantineReason = array[i].QuarantineReason;
			if (quarantineReason != null)
			{
				num++;
				sortedDictionary[quarantineReason] = sortedDictionary.GetValueOrDefault(quarantineReason) + 1;
			}
		}
		return new PalantirTerritoryImportReport
		{
			SourceFileName = sourceFileName,
			TerritoryId = territoryId,
			SavedAtUtc = savedAtUtc,
			SourceMarkerCount = array.Length,
			ValidMarkerCount = array.Length - num,
			QuarantinedMarkerCount = num,
			QuarantineReasonCounts = sortedDictionary,
			Records = array
		};
	}
}
