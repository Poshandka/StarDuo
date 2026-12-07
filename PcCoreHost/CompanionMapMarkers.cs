#if PRECOMPILED_PC_CORE
using System.Collections;
using System.Reflection;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;
using StardewValley.WorldMaps;

internal sealed class CompanionMapMarkers
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    private sealed record Icon(Texture2D Texture,Rectangle Area,string Key);
    private sealed record Marker(string id,string name,int x,int y,string icon,int w,int h,bool dim,int layer);
    private readonly Dictionary<string,Icon> faces=new(StringComparer.Ordinal);
    private readonly Dictionary<(Type,string),PropertyInfo?> properties=new();
    private readonly string session=Guid.NewGuid().ToString("N")[..10];
    private object? suite,locations;
    private FieldInfo? optionsField,markerField,configField;
    private MethodInfo? locate,head,exclude,sourceRect;
    private bool resolved,warned,opening=true;
    private Action<bool>? refreshLocations;
    private long nextRefresh;
    private int imageSequence;
    private string snapshot="[]";

    private object? Property(object obj,string name){
        var key=(obj.GetType(),name);
        if(!properties.TryGetValue(key,out var field))properties[key]=field=key.Item1.GetProperty(name,Members);
        return field?.GetValue(obj);
    }
    private void Resolve()
    {
        var coreType=AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a=>a.GetName().Name=="StardewModdingAPI")?.GetType("StardewModdingAPI.Framework.SCore");
        var core=coreType?.GetProperty("Instance",BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public)?.GetValue(null);
        var registry=coreType?.GetField("ModRegistry",Members)?.GetValue(core);
        var get=registry?.GetType().GetMethod("Get",[typeof(string)]);
        object? Loaded(string id)=>get?.Invoke(registry,[id]) is {} info ? Property(info,"Mod") : null;
        locations=Loaded("Bouhm.NPCMapLocations");suite=Loaded("Annosz.UiInfoSuite2");
        if(locations!=null){
            var type=locations.GetType();markerField=type.GetField("NpcMarkers",Members);
            if(OperatingSystem.IsIOS() && type.Assembly.GetName().Version is {Major:3,Minor:5} &&
                type.GetMethod("UpdateMarkers",Members,null,[typeof(bool)],null) is {} refresh)
                refreshLocations=refresh.CreateDelegate<Action<bool>>(locations);
            configField=type.GetField("Config",BindingFlags.Public|BindingFlags.Static);
            exclude=type.GetMethod("ShouldExcludeNpc",[typeof(string),typeof(bool)]);
            sourceRect=type.Assembly.GetType("NPCMapLocations.Framework.NpcMarker")?.GetMethod("GetSpriteSourceRect");
        }else if(suite!=null){
            var type=suite.GetType();optionsField=type.GetField("_modOptions",Members);
            locate=type.Assembly.GetType("UIInfoSuite2.UIElements.LocationOfTownsfolk")?.GetMethod("GetMapCoordinatesForNPC",BindingFlags.Static|BindingFlags.NonPublic);
            head=type.Assembly.GetType("UIInfoSuite2.Infrastructure.Extensions.ObjectExtensions")?.GetMethod("GetHeadShot");
        }
        resolved=true;
    }
    public void Hidden()=>opening=true;
    public string Read()
    {
        long now=Environment.TickCount64;
        if(!opening && now<nextRefresh)return snapshot;
        nextRefresh=now+400;
        try{
            if(!resolved)Resolve();
            if(opening){opening=false;refreshLocations?.Invoke(true);}
            var rows=new List<Marker>();
            if(locations!=null)ReadLocations(rows);
            else if(suite!=null)ReadSuite(rows);
            rows.Sort((a,b)=>a.layer!=b.layer?a.layer.CompareTo(b.layer):StringComparer.Ordinal.Compare(a.id,b.id));
            snapshot=JsonSerializer.Serialize(rows);
        }catch(Exception ex){
            snapshot="[]";
            if(!warned){warned=true;Console.WriteLine("[StarDuo map] "+ex.GetBaseException().Message);}
        }
        return snapshot;
    }
    private void Add(List<Marker> rows,string id,string name,Vector2 pos,Texture2D texture,Rectangle area,bool dim,int layer)
    {
        area=Rectangle.Intersect(texture.Bounds,area);
        if(area.Width<=0||area.Height<=0||!float.IsFinite(pos.X)||!float.IsFinite(pos.Y)||pos.X<0||pos.X>1200||pos.Y<0||pos.Y>720)return;
        if(!faces.TryGetValue(id,out var icon)||icon.Texture!=texture||icon.Area!=area){
            icon=new(texture,area,"map-head/"+session+"-"+(++imageSequence));faces[id]=icon;
        }
        rows.Add(new(id,name,(int)MathF.Round(pos.X),(int)MathF.Round(pos.Y),icon.Key,area.Width,area.Height,dim,layer));
    }
    private void ReadSuite(List<Marker> rows)
    {
        if(optionsField?.GetValue(suite) is not {} options || Property(options,"ShowLocationOfTownsPeople") is not true || locate==null)return;
        var choices=Property(options,"ShowLocationOfFriends") as IDictionary<string,bool>;
        foreach(var name in Game1.player.friendshipData.Keys){
            if(choices?.TryGetValue(name,out bool tracked)==true&&!tracked)continue;
            var npc=Game1.getCharacterFromName(name);
            if(npc?.IsVillager!=true||npc.id==-1||npc.IsInvisible||npc.currentLocation==null)continue;
            if(locate.Invoke(null,[npc]) is Vector2 pos)
                Add(rows,name,npc.displayName,pos,npc.Sprite.Texture,head?.Invoke(null,[npc]) as Rectangle? ?? npc.getMugShotSourceRect(),npc.CurrentDialogue.Count==0,0);
        }
    }
    private void ReadLocations(List<Marker> rows)
    {
        var position=WorldMapManager.GetPositionData(Game1.currentLocation,Game1.player.TilePoint)??WorldMapManager.GetPositionData(Game1.getFarm(),Point.Zero);
        if(position==null || markerField?.GetValue(locations) is not {} screen || Property(screen,"Value") is not IDictionary markers ||
            configField?.GetValue(null) is not {} config || sourceRect==null || exclude==null)return;
        var choices=Property(config,"NpcVisibility") as IDictionary<string,bool>;
        bool showHidden=Property(config,"ShowHiddenVillagers") is true;
        foreach(DictionaryEntry entry in markers){
            if(entry.Key is not string id||entry.Value is not {} m||Property(m,"WorldMapRegionId") as string!=position.Value.Data.Region.Id||
                Property(m,"Sprite") is not Texture2D image)continue;
            bool hidden=Property(m,"IsHidden") is true;
            if(choices!=null&&choices.TryGetValue(id,out bool selected)){if(!selected)continue;}
            else if((hidden&&!showHidden)||exclude.Invoke(null,[id,false]) is true)continue;
            if(Property(m,"WorldMapX") is int x&&Property(m,"WorldMapY") is int y&&sourceRect.Invoke(m,null) is Rectangle rect)
                Add(rows,id,Property(m,"DisplayName") as string??id,new Vector2(x,y),image,rect,hidden,Property(m,"Layer") as int? ?? 0);
        }
    }
    public bool TryImage(string key,out Texture2D? texture,out Rectangle rect)
    {
        var icon=faces.Values.FirstOrDefault(i=>i.Key==key);
        texture=icon?.Texture;rect=icon?.Area??Rectangle.Empty;return icon!=null;
    }
}
#endif
