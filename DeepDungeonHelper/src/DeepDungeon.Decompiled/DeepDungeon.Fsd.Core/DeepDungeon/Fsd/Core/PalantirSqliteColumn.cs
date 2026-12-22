namespace DeepDungeon.Fsd.Core;

public readonly record struct PalantirSqliteColumn(int Ordinal, string Name, string DeclaredType, bool NotNull, bool PrimaryKey);
