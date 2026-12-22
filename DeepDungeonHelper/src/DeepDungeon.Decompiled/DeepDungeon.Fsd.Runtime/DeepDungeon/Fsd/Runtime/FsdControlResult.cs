using System.Text.Json.Serialization;

namespace DeepDungeon.Fsd.Runtime;

public sealed record FsdControlResult([property: JsonPropertyName("ok")] bool Ok, [property: JsonPropertyName("error"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Error = null, [property: JsonPropertyName("scenario"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Scenario = null, [property: JsonPropertyName("snapshot"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] object? Snapshot = null);
