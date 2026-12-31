using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Mono.Cecil;

namespace Ddh.Build;

// Only families and territories explicitly reviewed for exclusion can be removed.
// The list hash guards against broadening a family on an upstream update.
internal sealed record Policy(
    string[] RemoveFamilies, string[] KeepBranches, string[] KeepTypes,
    string ReviewedTypeSet, int[] KeepTerritories, int[] RemoveMapTerritories)
{
    internal const string Prefix = "BossModReborn.Pathfinding.ObstacleMaps.";
    internal const string Index = Prefix + "maplist.json";

    internal HashSet<TypeDefinition> Candidates(ModuleDefinition module)
    {
        var exclude = new HashSet<string>(RemoveFamilies,StringComparer.Ordinal);
        var keep = new HashSet<string>(KeepTypes,StringComparer.Ordinal);
        var result = new HashSet<TypeDefinition>();
        foreach (var type in module.Types)
        {
            var ns = type.Namespace;
            if (!ns.StartsWith("BossMod.",StringComparison.Ordinal) ||
                ns.Contains(".DeepDungeon.",StringComparison.Ordinal) || ns.EndsWith(".DeepDungeon",StringComparison.Ordinal))
                continue;
            int expansion = ns.IndexOf('.',8);
            if (expansion < 0) continue;
            int category = ns.IndexOf('.',expansion+1);
            string family = category<0 ? ns : ns[..category];
            if (!exclude.Contains(family) || keep.Contains(type.FullName) ||
                KeepBranches.Any(k => ns==k || ns.StartsWith(k+".",StringComparison.Ordinal))) continue;
            result.Add(type);
        }
        string names=string.Join("\n",result.Select(t=>t.FullName).Order(StringComparer.Ordinal));
        string signature=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(names)));
        if (result.Count==0 || !string.Equals(ReviewedTypeSet,signature,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Unreviewed module set ({result.Count}, {signature}). Review dependencies before updating ProfileB.json.");
        return result;
    }

    // A map key is a territory with an optional CFC suffix. Use the index
    // AND the file prefix, as some historical maps are absent from the index.
    internal int FilterMaps(ModuleDefinition module)
    {
        var original=module.Resources.OfType<EmbeddedResource>().Single(x=>x.Name==Index);
        var byName=module.Resources.OfType<EmbeddedResource>().ToDictionary(x=>x.Name,StringComparer.Ordinal);
        var excluded=new HashSet<int>(RemoveMapTerritories);
        excluded.ExceptWith(KeepTerritories);
        var retained=new HashSet<string>(StringComparer.Ordinal);
        using var json=JsonDocument.Parse(original.GetResourceData());
        using var buffer=new MemoryStream();
        using (var writer=new Utf8JsonWriter(buffer,new JsonWriterOptions{Indented=true}))
        {
            var seen=new HashSet<string>(StringComparer.Ordinal);
            writer.WriteStartObject();
            foreach (var property in json.RootElement.EnumerateObject())
            {
                string key=property.Name;
                string[] parts=key.Split('.');
                if (parts.Length>2 || !ushort.TryParse(parts[0],out var area) ||
                    parts.Length==2 && !ushort.TryParse(parts[1],out _) || !seen.Add(key))
                    throw new InvalidDataException($"Unrecognized or duplicate map key {key}.");
                if (excluded.Contains(area)) continue;
                foreach (var map in property.Value.EnumerateArray())
                {
                    string file=Prefix+map.GetProperty("Filename").GetString();
                    if (!byName.ContainsKey(file)) throw new InvalidDataException($"Missing obstacle map {file}.");
                    retained.Add(file);
                }
                property.WriteTo(writer);
            }
            writer.WriteEndObject();
        }
        if (retained.Count==0) throw new InvalidDataException("Empty dungeon map index.");
        module.Resources[module.Resources.IndexOf(original)]=new EmbeddedResource(Index,original.Attributes,buffer.ToArray());
        int removed=0;
        for(int i=module.Resources.Count-1;i>=0;i--)
        {
            var file=module.Resources[i];
            if (file is not EmbeddedResource || !file.Name.StartsWith(Prefix,StringComparison.Ordinal) ||
                !file.Name.EndsWith(".bmp",StringComparison.Ordinal) || retained.Contains(file.Name)) continue;
            var name=file.Name.AsSpan(Prefix.Length);
            int end=name.IndexOf('.');
            if (end<=0 || !ushort.TryParse(name[..end],out var zone) || !excluded.Contains(zone)) continue;
            module.Resources.RemoveAt(i);
            removed++;
        }
        return removed;
    }
}
