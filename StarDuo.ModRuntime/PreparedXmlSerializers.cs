using System.Reflection;
using System.Xml.Serialization;

namespace StarDuo.ModRuntime;

/// <summary>Use owner-generated serializers only for their exact original roots.</summary>
public static class PreparedXmlSerializers
{
    private static Func<XmlSerializerImplementation>? compiledContract;
    private static readonly Lazy<XmlSerializerImplementation> Contract=new(()=>
        compiledContract?.Invoke() ?? (XmlSerializerImplementation)Activator.CreateInstance(Assembly.Load("StarDuo.GameXmlSerializers")
            .GetType("Microsoft.Xml.Serialization.GeneratedAssembly.XmlSerializerContract",true)!)!);
    private static readonly Dictionary<string,string[]> ExtraTypes=new()
    {
        ["StardewValley.SaveGame"]=["Character","GameLocation","Item","Quests.Quest","TerrainFeatures.TerrainFeature"],
        ["StardewValley.Farmer"]=["Item"],
        ["StardewValley.GameLocation"]=["Character","Item","TerrainFeatures.TerrainFeature"],
        ["StardewValley.Quests.DescriptionElement"]=["Character","Item"],
        ["StardewValley.SaveMigrations.SaveMigrator_1_6+LegacyDescriptionElement"]=["Quests.DescriptionElement","Character","Item"],
        ["StardewValley.Options"]=[],["StardewValley.StartupPreferences"]=[],
        ["StardewValley.Item"]=[],["StardewValley.Object"]=[],["StardewValley.TerrainFeatures.TerrainFeature"]=[]
    };
    public static void RegisterCompiledContract(Func<XmlSerializerImplementation> create) => compiledContract = create;

    public static XmlSerializer Create(Type type)=>Create(type,Type.EmptyTypes);
    public static XmlSerializer Create(Type type,Type[]? extraTypes)
    {
        extraTypes ??= Type.EmptyTypes;
        if (ExtraTypes.TryGetValue(type.FullName ?? "", out var expected)
            && type.Assembly.GetName().Name == "Stardew Valley"
            && extraTypes.Select(value => value.FullName).SequenceEqual(expected.Select(value => "StardewValley." + value))
            && Contract.Value.GetSerializer(type) is { } prepared)
            return prepared;

        // The one-argument constructor uses .NET's built-in serializers for
        // primitives and shares default mappings across callers.
        return extraTypes.Length == 0 ? new XmlSerializer(type) : new XmlSerializer(type, extraTypes);
    }
}
