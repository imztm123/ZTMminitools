// API13/net9 has no JsonSerializerOptions.AllowDuplicateProperties. Preserve the
// strict API15 import semantics by rejecting duplicate object properties before
// deserializing, recursively, with the same max-depth bound.
#nullable enable
using System;
using System.Collections.Generic;
using System.Text.Json;

namespace DeepDungeon.Fsd.Runtime;

internal static class StrictJsonCompat
{
    private static readonly JsonDocumentOptions Options = new()
    {
        MaxDepth = 6,
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
    };

    public static void RejectDuplicateProperties(string text)
    {
        using JsonDocument document = JsonDocument.Parse(text, Options);
        Validate(document.RootElement);
    }

    private static void Validate(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            HashSet<string> names = new(StringComparer.Ordinal);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (!names.Add(property.Name))
                    throw new JsonException($"Duplicate JSON property: {property.Name}");
                Validate(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
                Validate(item);
        }
    }
}
