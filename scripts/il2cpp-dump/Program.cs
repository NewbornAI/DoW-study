using System.Text;
using System.Text.Json;
using AssetRipper.Primitives;
using LibCpp2IL;
using LibCpp2IL.Metadata;

var defaultGameDir = Environment.GetEnvironmentVariable("DOW4_DIR")
    ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".local", "share", "Steam", "steamapps", "common", "DawnOfWar4", "DawnOfWar4");

var gameDir = args.Length > 0 ? args[0] : defaultGameDir;
var outDir = args.Length > 1 ? args[1] : Path.Combine(Directory.GetCurrentDirectory(), "data");

var asmPath = Path.Combine(gameDir, "GameAssembly.dll");
var metaPath = Path.Combine(gameDir, "DawnOfWar4_Data", "il2cpp_data", "Metadata", "global-metadata.dat");
if (!File.Exists(asmPath) || !File.Exists(metaPath))
{
    Console.Error.WriteLine($"Could not find GameAssembly.dll or global-metadata.dat under '{gameDir}'.");
    Console.Error.WriteLine("Pass the Dawn of War IV install directory as the first argument or set the DOW4_DIR environment variable.");
    return 1;
}
var unityVer = new UnityVersion(6000, 3, 23, UnityVersionType.Final, 1);

Directory.CreateDirectory(outDir);

Console.WriteLine($"Initializing LibCpp2IL on {asmPath} (Unity {unityVer})...");
if (!LibCpp2IlMain.LoadFromFile(asmPath, metaPath, unityVer))
{
    Console.Error.WriteLine("LibCpp2IlMain.LoadFromFile failed.");
    return 1;
}

var meta = LibCpp2IlMain.TheMetadata!;
var bin = LibCpp2IlMain.Binary!;
var imageBase = bin.GetVirtualAddressOfExportedFunctionByName("il2cpp_init");
Console.WriteLine($"Metadata v{meta.MetadataVersion}: {meta.imageDefinitions.Length} images, {meta.typeDefs.Length} types, {meta.methodDefs.Length} methods.");

var dumpPath = Path.Combine(outDir, "dump.cs");
var symPath = Path.Combine(outDir, "symbols.json");

var methodRecords = new List<object>(meta.methodDefs.Length);
var seenRvas = new HashSet<ulong>();

using (var sw = new StreamWriter(dumpPath, false, Encoding.UTF8))
{
    sw.WriteLine($"// Dawn of War IV IL2CPP Dump (Unity {unityVer}, Metadata v{meta.MetadataVersion})");
    sw.WriteLine($"// Images: {meta.imageDefinitions.Length}, Types: {meta.typeDefs.Length}, Methods: {meta.methodDefs.Length}");
    sw.WriteLine();

    foreach (var img in meta.imageDefinitions)
    {
        sw.WriteLine($"// ================= Image: {img.Name} =================");
        foreach (var type in img.Types ?? Array.Empty<Il2CppTypeDefinition>())
        {
            var ns = string.IsNullOrEmpty(type.Namespace) ? "" : $"namespace {type.Namespace} // ";
            var fullName = string.IsNullOrEmpty(type.Namespace) ? type.Name : $"{type.Namespace}.{type.Name}";
            var kind = type.IsEnumType ? "enum" : (type.IsValueType ? "struct" : (type.IsInterface ? "interface" : "class"));
            var baseStr = type.BaseType != null ? $" : {type.BaseType}" : "";
            sw.WriteLine($"{ns}{kind} {fullName}{baseStr} // TypeDefIndex: {type.TypeIndex}");
            sw.WriteLine("{");

            var fields = type.Fields ?? Array.Empty<Il2CppFieldDefinition>();
            var fieldAttrs = type.FieldAttributes;
            for (int fi = 0; fi < fields.Length; fi++)
            {
                var f = fields[fi];
                var isStatic = fieldAttrs != null && fi < fieldAttrs.Length && fieldAttrs[fi].HasFlag(System.Reflection.FieldAttributes.Static);
                var offset = bin.GetFieldOffsetFromIndex(type.TypeIndex, fi, f.FieldIndex, type.IsValueType, isStatic);
                var stat = isStatic ? "static " : "";
                sw.WriteLine($"    {stat}{f.FieldType} {f.Name}; // 0x{offset:X}");
            }

            foreach (var m in type.Methods ?? Array.Empty<Il2CppMethodDefinition>())
            {
                var va = m.MethodPointer;
                var rva = va != 0 && bin.TryMapVirtualAddressToRaw(va, out var raw) ? (ulong)raw : 0UL;
                var paramList = m.Parameters != null
                    ? string.Join(", ", m.Parameters.Select(p => $"{p.Type} {p.ParameterName}"))
                    : "";
                var stat = m.IsStatic ? "static " : "";
                sw.WriteLine($"    // VA: 0x{va:X} Raw: 0x{rva:X}");
                sw.WriteLine($"    {stat}{m.ReturnType} {m.Name}({paramList});");

                if (va != 0 && seenRvas.Add(va))
                {
                    var ghidraName = $"{fullName}$${m.Name}";
                    methodRecords.Add(new
                    {
                        va = $"0x{va:X}",
                        vaInt = va,
                        name = ghidraName,
                        type = fullName,
                        method = m.Name,
                        sig = $"{m.ReturnType} {m.Name}({paramList})",
                        image = img.Name
                    });
                }
            }

            sw.WriteLine("}");
            sw.WriteLine();
        }
    }
}

Console.WriteLine($"Wrote {dumpPath} and {methodRecords.Count} unique method addresses to {symPath}...");

using (var fs = File.Create(symPath))
{
    JsonSerializer.Serialize(fs, new
    {
        unityVersion = unityVer.ToString(),
        metadataVersion = meta.MetadataVersion,
        methodCount = methodRecords.Count,
        methods = methodRecords
    }, new JsonSerializerOptions { WriteIndented = false });
}

Console.WriteLine("Done.");
return 0;
