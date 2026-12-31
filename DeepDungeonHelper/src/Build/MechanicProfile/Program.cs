using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ddh.Build;
using Mono.Cecil;

// Build host only. Neither the game nor any plugin assembly is loaded into the CLR.
try
{
    if (args is not [string region, string references, string source, string manifest, string destination] ||
        region is not ("CN" or "Global" or "TW"))
        throw new ArgumentException("Expected region, reference directory, source, policy, and intermediate destination.");
    string target=Path.GetFullPath(destination);
    if (string.Equals(Path.GetFullPath(source),target,StringComparison.OrdinalIgnoreCase))
        throw new ArgumentException("Refusing to write the source dependency.");
    byte[] input=File.ReadAllBytes(source);
    byte[] policy=File.ReadAllBytes(manifest);
    static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    string receipt=target+".receipt";
    string key=string.Join(":",region,Hash(input),Hash(policy),typeof(Policy).Module.ModuleVersionId,
        typeof(AssemblyDefinition).Module.ModuleVersionId);
    if (File.Exists(target) && File.Exists(receipt) && File.ReadAllText(receipt)==key+":"+Hash(File.ReadAllBytes(target)))
        return 0;

    using var resolver=new DefaultAssemblyResolver();
    resolver.AddSearchDirectory(references);
    resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(source)));
    resolver.AddSearchDirectory(Path.GetDirectoryName(typeof(object).Assembly.Location));
    using var stream=new MemoryStream(input,false);
    using var assembly=AssemblyDefinition.ReadAssembly(stream,new ReaderParameters { AssemblyResolver=resolver });
    var module=assembly.MainModule;
    var api=module.AssemblyReferences.Single(r=>r.Name=="Dalamud").Version.Major;
    if(assembly.Name.Name!="DeepDungeon.MechanicRuntime" || assembly.Name.HasPublicKey ||
        api!=(region=="TW"?13:15) || (module.Attributes & ModuleAttributes.ILOnly)==0)
        throw new InvalidDataException("Unexpected, signed, mixed-mode or wrong-region MechanicRuntime.");
    if(region!="TW")
    {
        var core=module.AssemblyReferences.Single(r=>r.Name is "DeepDungeon.Fsd.Core" or "DeepDungeonHelper.Core");
        core.Name="DeepDungeonHelper.Core";
    }
    var rules=JsonSerializer.Deserialize<Policy>(policy,new JsonSerializerOptions {
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Skip
    }) ?? throw new InvalidDataException("Missing Profile B manifest.");
    var candidates=rules.Candidates(module);
    int reviewed=candidates.Count;
    int count=Dependencies.Trim(module,candidates);
    int maps=rules.FilterMaps(module);

    using var buffer=new MemoryStream();
    assembly.Write(buffer,new WriterParameters { DeterministicMvid=true });
    byte[] output=buffer.ToArray();
    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
    string temp=target+"."+Guid.NewGuid().ToString("N")+".tmp";
    try
    {
        File.WriteAllBytes(temp,output);
        File.Move(temp,target,true);
    }
    finally { if(File.Exists(temp)) File.Delete(temp); }
    File.WriteAllText(receipt,key+":"+Hash(output));
    Console.WriteLine($"DDH Profile B ({region}): {count}/{reviewed} reviewed types removed, {maps} maps removed. {input.Length} -> {output.Length} bytes.");
    return 0;
}
catch(Exception error)
{
    Console.Error.WriteLine("DDH Profile B failed. Use -p:DDHMechanicProfile=Full to roll back.\n"+error);
    return 1;
}
