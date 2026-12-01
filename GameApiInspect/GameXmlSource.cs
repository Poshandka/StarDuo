using Mono.Cecil;

internal static class GameXmlSource
{
    public static void Generate(string inputDirectory, string outputDirectory)
    {
        var output=Path.GetFullPath(outputDirectory);Directory.CreateDirectory(output);
        var copies=Path.Combine(output,"Inputs");Directory.CreateDirectory(copies);
        var resolver=new DefaultAssemblyResolver();resolver.AddSearchDirectory(inputDirectory);
        foreach(var source in Directory.GetFiles(inputDirectory,"*.dll"))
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
        string[] roots=["SaveGame","Farmer","GameLocation","Quests.DescriptionElement","SaveMigrations.SaveMigrator_1_6+LegacyDescriptionElement",
            "Options","StartupPreferences","Item","Object","TerrainFeatures.TerrainFeature"];
        string[][] extras=[["Character","GameLocation","Item","Quests.Quest","TerrainFeatures.TerrainFeature"],["Item"],
            ["Character","Item","TerrainFeatures.TerrainFeature"],["Character","Item"],["Quests.DescriptionElement","Character","Item"],
            [],[],[],[],[]];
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
        File.WriteAllText(Path.Combine(output,"roots.json"),System.Text.Json.JsonSerializer.Serialize(roots));
    }
}
