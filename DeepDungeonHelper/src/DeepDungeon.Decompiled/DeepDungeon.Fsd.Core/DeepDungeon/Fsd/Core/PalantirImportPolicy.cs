using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;

namespace DeepDungeon.Fsd.Core;

public static class PalantirImportPolicy
{
	public const uint PilgrimsTraverseTerritoryId = 1283u;

	public const float PilgrimsTraverseCoordinateMagnitudeLimit = 1000f;

	public const string CoordinateClassificationAlgorithm = "pt-target-territory-finite-abs-le-1000-v1";

	public const string SqliteSchemaId = "palantir-markers-sqlite-v1";

	private static readonly PalantirSqliteColumn[] ExpectedSqliteColumns = new PalantirSqliteColumn[9]
	{
		new PalantirSqliteColumn(0, "Id", "TEXT", NotNull: true, PrimaryKey: true),
		new PalantirSqliteColumn(1, "Territory", "INTEGER", NotNull: true, PrimaryKey: false),
		new PalantirSqliteColumn(2, "Type", "INTEGER", NotNull: true, PrimaryKey: false),
		new PalantirSqliteColumn(3, "X", "REAL", NotNull: true, PrimaryKey: false),
		new PalantirSqliteColumn(4, "Y", "REAL", NotNull: true, PrimaryKey: false),
		new PalantirSqliteColumn(5, "Z", "REAL", NotNull: true, PrimaryKey: false),
		new PalantirSqliteColumn(6, "Confirmations", "INTEGER", NotNull: true, PrimaryKey: false),
		new PalantirSqliteColumn(7, "Local", "INTEGER", NotNull: true, PrimaryKey: false),
		new PalantirSqliteColumn(8, "Synced", "INTEGER", NotNull: true, PrimaryKey: false)
	};

	public static string? GetQuarantineReason(uint territoryId, float x, float y, float z)
	{
		if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
		{
			return "nonFiniteCoordinate";
		}
		if (territoryId == 1283 && (MathF.Abs(x) > 1000f || MathF.Abs(y) > 1000f || MathF.Abs(z) > 1000f))
		{
			return "coordinateMagnitudeExceeds1000";
		}
		return null;
	}

	public static void ValidateSqliteSchema(IReadOnlyList<PalantirSqliteColumn> actualColumns)
	{
		if (actualColumns.Count != ExpectedSqliteColumns.Length)
		{
			throw new InvalidDataException($"Unsupported Palantir Markers schema: found {actualColumns.Count} columns; expected {ExpectedSqliteColumns.Length} for {"palantir-markers-sqlite-v1"}.");
		}
		for (int i = 0; i < ExpectedSqliteColumns.Length; i++)
		{
			PalantirSqliteColumn column = ExpectedSqliteColumns[i];
			PalantirSqliteColumn column2 = actualColumns[i];
			if (column2.Ordinal != column.Ordinal || !string.Equals(column2.Name, column.Name, StringComparison.Ordinal) || !string.Equals(column2.DeclaredType, column.DeclaredType, StringComparison.OrdinalIgnoreCase) || column2.NotNull != column.NotNull || column2.PrimaryKey != column.PrimaryKey)
			{
				throw new InvalidDataException($"Unsupported Palantir Markers schema at column {i}: found {Describe(column2)}; expected {Describe(column)} for {"palantir-markers-sqlite-v1"}.");
			}
		}
	}

	private static string Describe(PalantirSqliteColumn column)
	{
		IFormatProvider invariantCulture = CultureInfo.InvariantCulture;
		DefaultInterpolatedStringHandler handler = new DefaultInterpolatedStringHandler(29, 5, invariantCulture);
		handler.AppendLiteral("(");
		handler.AppendFormatted(column.Ordinal);
		handler.AppendLiteral(", ");
		handler.AppendFormatted(column.Name);
		handler.AppendLiteral(", ");
		handler.AppendFormatted(column.DeclaredType);
		handler.AppendLiteral(", notNull=");
		handler.AppendFormatted(column.NotNull);
		handler.AppendLiteral(", primaryKey=");
		handler.AppendFormatted(column.PrimaryKey);
		handler.AppendLiteral(")");
		return string.Create(invariantCulture, ref handler);
	}
}
