using System;
using System.Collections.Generic;
using System.Numerics;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed record FloorObjectEvidenceSnapshot(bool Available, long Version, long RefreshSequence, DateTime CapturedAtUtc, Vector3? PlayerPosition, int ScannedObjectCount, IReadOnlyList<FloorChestEvidence> Chests, IReadOnlyList<FloorHoardIndicatorEvidence> HoardIndicators, IReadOnlyList<FloorObjectEvidence> SightTrapIndicators, IReadOnlyList<FloorObjectEvidence> PassageActors);
