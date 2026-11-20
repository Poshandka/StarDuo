using System.Reflection;
using System.Xml.Serialization;

namespace StarDuo.ModRuntime;

/// <summary>Use owner-generated serializers only for their exact original roots.</summary>
public static class PreparedXmlSerializers
{
    private static readonly Lazy<XmlSerializerImplementation> Contract=new(()=>
        (XmlSerializerImplementation)Activator.CreateInstance(Assembly.Load("StarDuo.GameXmlSerializers")
            .GetType("Microsoft.Xml.Serialization.GeneratedAssembly.XmlSerializerContract",true)!)!);
    private static readonly Dictionary<string,string[]> ExtraTypes=new()
    {
        ["StardewValley.SaveGame"]=["Character","GameLocation","Item","Quests.Quest","TerrainFeatures.TerrainFeature"],
        ["StardewValley.Farmer"]=["Item"],
        ["StardewValley.GameLocation"]=["Character","Item","TerrainFeatures.TerrainFeature"],
        ["StardewValley.Quests.DescriptionElement"]=["Character","Item"],
        ["StardewValley.SaveMigrations.SaveMigrator_1_6+LegacyDescriptionElement"]=["Quests.DescriptionElement","Character","Item"],
        ["StardewValley.Options"]=[],["StardewValley.StartupPreferences"]=[]
    };
    public static XmlSerializer Create(Type type)=>Create(type,Type.EmptyTypes);
    public static XmlSerializer Create(Type type,Type[] extraTypes)
    {
        if(type.Assembly.GetName().Name=="Stardew Valley"&&ExtraTypes.TryGetValue(type.FullName??"",out var expected)
            &&extraTypes.Select(value=>value.FullName).SequenceEqual(expected.Select(value=>"StardewValley."+value)))
            return Contract.Value.GetSerializer(type)!;
        return new XmlSerializer(type,extraTypes);
    }
}
