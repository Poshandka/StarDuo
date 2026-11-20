using Mono.Cecil;
using System.Reflection.PortableExecutable;
using System.Text;

// Apple’s linker can reintroduce an absolute CodeView path into an unsigned
// linked assembly even when the build suppresses symbols. Keep its PDB name
// and debug identity. Never change a signed assembly or any Steam input.
if (args is ["--relative-debug-paths", var appDir, var buildDir])
{
    var local = Path.TrimEndingDirectorySeparator(Path.GetFullPath(buildDir)) + Path.DirectorySeparatorChar;
    int count = 0;
    foreach (string file in Directory.EnumerateFiles(appDir, "*.dll"))
    {
        byte[] bytes = File.ReadAllBytes(file);
        using var pe = new PEReader(new MemoryStream(bytes, writable: false));
        if (!pe.HasMetadata || pe.PEHeaders.CorHeader is not { } header) continue;
        bool changed = false;
        foreach (var entry in pe.ReadDebugDirectory())
        {
            if (entry.Type != DebugDirectoryEntryType.CodeView) continue;
            string path = pe.ReadCodeViewDebugDirectoryData(entry).Path;
            if (!path.StartsWith(local, StringComparison.Ordinal)) continue;
            var strong = header.StrongNameSignatureDirectory;
            if (pe.PEHeaders.PEHeader!.CertificateTableDirectory.Size != 0 ||
                (strong.Size > 0 && pe.GetSectionData(strong.RelativeVirtualAddress)
                    .GetContent(0, strong.Size).Any(value => value != 0)))
                throw new InvalidDataException("Cannot change a signed component: " + Path.GetFileName(file));
            var record = bytes.AsSpan(entry.DataPointer, entry.DataSize);
            byte[] name = Encoding.UTF8.GetBytes(Path.GetFileName(path));
            if (record.Length <= 24 + name.Length || !record.StartsWith("RSDS"u8))
                throw new InvalidDataException("Unexpected CodeView record: " + Path.GetFileName(file));
            record[24..].Clear();
            name.CopyTo(record[24..]);
            changed = true;
        }
        if (!changed) continue;
        var temp = file + ".symbols-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temp, bytes);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, File.GetUnixFileMode(file));
            File.Move(temp, file, overwrite: true);
        }
        finally { File.Delete(temp); }
        count++;
    }
    Console.WriteLine($"Replaced local PDB paths in {count} linked components.");
    return;
}
if(args.FirstOrDefault()=="--generate-game-xml")
{
    if(args.Length!=3)throw new ArgumentException("Expected private inputs and private output directory.");
    var output=Path.GetFullPath(args[2]);Directory.CreateDirectory(output);
    var copies=Path.Combine(output,"Inputs");Directory.CreateDirectory(copies);
    var resolver=new DefaultAssemblyResolver();resolver.AddSearchDirectory(args[1]);
    foreach(var source in Directory.GetFiles(args[1],"*.dll"))
    {
        try
        {
            using var input=AssemblyDefinition.ReadAssembly(source,new ReaderParameters{AssemblyResolver=resolver});
            if(!input.MainModule.Attributes.HasFlag(ModuleAttributes.ILOnly))continue;
            input.MainModule.Architecture=TargetArchitecture.I386;
            input.MainModule.Attributes&=~(ModuleAttributes.Required32Bit|ModuleAttributes.Preferred32Bit);
            input.Write(Path.Combine(copies,Path.GetFileName(source)));
        }
        catch(BadImageFormatException){}
    }
    System.Runtime.Loader.AssemblyLoadContext.Default.Resolving+=(context,name)=>
    {
        var path=Path.Combine(copies,name.Name+".dll");return File.Exists(path)?context.LoadFromAssemblyPath(path):null;
    };
    var game=System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(copies,"Stardew Valley.dll"));
    Type Find(string name)=>game.GetType("StardewValley."+name,true)!;
    string[] roots=["SaveGame","Farmer","GameLocation","Quests.DescriptionElement","SaveMigrations.SaveMigrator_1_6+LegacyDescriptionElement","Options","StartupPreferences"];
    string[][] extras=[["Character","GameLocation","Item","Quests.Quest","TerrainFeatures.TerrainFeature"],["Item"],
        ["Character","Item","TerrainFeatures.TerrainFeature"],["Character","Item"],["Quests.DescriptionElement","Character","Item"],[],[]];
    var types=roots.Select(Find).ToArray();
    var mappings=types.Select((type,index)=>
    {
        var importer=new System.Xml.Serialization.XmlReflectionImporter();
        foreach(var extra in extras[index])importer.IncludeType(Find(extra));
        return importer.ImportTypeMapping(type);
    }).ToArray();
    var method=typeof(System.Xml.Serialization.XmlSerializer).GetMethods(System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)
        .Single(method=>method.Name=="GenerateSerializer"&&method.GetParameters().Length==3);
    using var stream=File.Create(Path.Combine(output,"GameXmlSerializers.cs"));
    try{Console.WriteLine(method.Invoke(null,[types,mappings,stream]));}
    catch(System.Reflection.TargetInvocationException error){throw error.InnerException!;}
    File.WriteAllText(Path.Combine(output,"roots.json"),System.Text.Json.JsonSerializer.Serialize(roots));return;
}
if(args.FirstOrDefault() is "--mvid" or "--mvid-dir")
{
    var paths=args[0]=="--mvid-dir"?Directory.GetFiles(args[1],"*.dll"):args.Skip(1);
    foreach(var path in paths)
    {
        using var value=AssemblyDefinition.ReadAssembly(path);
        Console.WriteLine(value.Name.Name+" "+value.MainModule.Mvid.ToString().ToUpperInvariant());
    }
    return;
}
throw new ArgumentException("Choose --mvid-dir <directory> or --generate-game-xml <inputs> <output>.");
