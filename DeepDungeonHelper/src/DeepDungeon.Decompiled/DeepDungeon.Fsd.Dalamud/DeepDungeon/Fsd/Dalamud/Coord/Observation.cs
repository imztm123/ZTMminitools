using System;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal readonly record struct Observation<T>(T Value, DateTime AtUtc, long Seq);
