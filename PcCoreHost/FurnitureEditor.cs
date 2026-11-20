#if PRECOMPILED_PC_CORE
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Objects;
using SObject=StardewValley.Object;

/// <summary>Room placement with non-destructive previews and vanilla collision rules.</summary>
internal sealed class FurnitureEditor
{
    [ThreadStatic] private static Furniture? ignored;
    private GameLocation? location;
    private Furniture? selected,candidate;
    private Furniture[] published=[];
    private int inventorySlot=-1;
    private Point tile;
    private bool valid,pending;
    private int result;
    private uint selection;
    private int gestures,cancels,staleDrops;
    public bool Dragging {get;private set;}
    public uint Selection=>selection;
    public long SceneVersion {get;private set;}
    private static bool Allowed=>MobileWorld.Ready&&!Game1.IsMultiplayer&&!Game1.eventUp&&
        Game1.currentMinigame==null&&!Game1.showingEndOfNightStuff&&!MobileCheckpoint.Saving&&Game1.activeClickableMenu==null;
    public object Diagnostic=>new {selected=selected?.QualifiedItemId,inventorySlot,tile=tile.ToString(),valid,pending,
        rotation=candidate?.currentRotation.Value,sceneVersion=SceneVersion,result,dragging=Dragging,selection,gestures,cancels,staleDrops};
    public static bool IgnoreSelectedBounds(SObject __instance,ref Rectangle __result)
    {
        if(ignored==null||!ReferenceEquals(ignored,__instance))return true;
        __result=Rectangle.Empty;return false;
    }
    public void Reset()
    {selected=candidate=null;inventorySlot=-1;pending=valid=Dragging=false;published=[];result=0;SceneVersion++;NextSelection();}
    private void NextSelection(){if(++selection==0)selection=1;}
    public void CancelTouch()
    {
        if(Dragging)cancels++;
        Dragging=false;NextSelection();
        if(!Present())return;
        candidate=(Furniture)selected!.getOne();tile=selected.TileLocation.ToPoint();valid=Check(tile);
    }
    public void Update()
    {
        if(location!=Game1.currentLocation||!MobileWorld.Ready||Game1.IsMultiplayer)
        {Reset();location=Game1.currentLocation;}
        if(selected!=null&&!Present())Reset();
        if(Dragging&&!Allowed)CancelTouch();
    }
    private bool Present()=>selected!=null&&location==Game1.currentLocation&&
        (inventorySlot<0?location!.furniture.Contains(selected):inventorySlot<Game1.player.Items.Count&&ReferenceEquals(Game1.player.Items[inventorySlot],selected));
    private void Select(Furniture item,int slot)
    {
        Dragging=false;NextSelection();selected=item;inventorySlot=slot;candidate=(Furniture)item.getOne();
        tile=item.TileLocation.ToPoint();valid=Check(tile);SceneVersion++;
    }
    private bool Check(Point target)
    {
        if(candidate==null||!Present())return false;
        candidate.TileLocation=new Vector2(target.X,target.Y);
        if(target.X<0||target.Y<0||target.X>=location!.Map.Layers[0].LayerWidth||target.Y>=location.Map.Layers[0].LayerHeight)return false;
        var previous=ignored;
        // The selected room item remains in its real collection throughout
        // preview. Only this thread's collision query excludes its old bounds.
        ignored=inventorySlot<0?selected:null;
        try{return candidate.canBePlacedHere(location,new Vector2(target.X,target.Y));}
        finally{ignored=previous;}
    }
    private static void Rotation(Furniture item,int desired)
    {
        for(int i=0;i<4&&item.currentRotation.Value!=desired;i++)item.rotate();
        if(item.currentRotation.Value!=desired)throw new InvalidOperationException("The furniture did not reach its validated rotation.");
    }
    private void Place(Point target)
    {
        valid=Check(target);if(!valid||!Present()||pending)return;
        if(inventorySlot>=0)
        {
            int slot=inventorySlot;var item=selected!;
            if(!candidate!.placementAction(location!,target.X*64,target.Y*64,Game1.player))return;
            // Vanilla placement is committed before consuming the carried item.
            if(--item.Stack<=0)Game1.player.Items[slot]=null;
            Reset();return;
        }
        var room=location;var original=selected!;var desired=candidate!.currentRotation.Value;
        if(!original.canBeRemoved(Game1.player)){valid=false;return;}
        pending=true;
        original.AttemptRemoval(item=>
        {
            pending=false;
            if(!Allowed||room!=Game1.currentLocation||!Present()||!ReferenceEquals(item,selected)||!Check(target))return;
            var old=item.TileLocation;
            Rotation(item,desired);
            // Preserve the original object, GUID, mod data and collection entry.
            room!.moveFurniture((int)old.X,(int)old.Y,target.X,(int)candidate.TileLocation.Y);
            tile=item.TileLocation.ToPoint();candidate=(Furniture)item.getOne();valid=true;SceneVersion++;
        });
    }
    public bool Handle(string name,long argument,int page)
    {
        if(!name.StartsWith("furniture_"))return false;
        Update();
        if(name=="furniture_touch_cancel")
        {
            uint cancelled=(uint)((ulong)argument>>32);
            if(cancelled==0||cancelled==selection)CancelTouch();else staleDrops++;
            return true;
        }
        if(page!=6||!Allowed||pending)return true;
        if(name=="furniture_select")
        {
            if(argument>=0&&argument<published.Length&&location!.furniture.Contains(published[(int)argument]))Select(published[(int)argument],-1);
            return true;
        }
        if(name=="furniture_inventory")
        {
            if(argument>=0&&argument<Game1.player.Items.Count&&Game1.player.Items[(int)argument] is Furniture item)Select(item,(int)argument);
            return true;
        }
        if(!Present())return true;
        uint token=(uint)((ulong)argument>>32);
        if(token!=0&&token!=selection){staleDrops++;return true;}
        if(name=="furniture_touch_begin"){Dragging=true;gestures++;return true;}
        if(name=="furniture_rotate")
        {
            candidate!.rotate();valid=Check(tile);
            if(inventorySlot<0&&valid&&!Dragging)Place(tile);
            return true;
        }
        if(name=="furniture_remove"&&inventorySlot<0)
        {
            var item=selected!;var room=location;
            if(!item.canBeRemoved(Game1.player))return true;
            if(!Game1.player.couldInventoryAcceptThisItem(item))
            {result=3;Game1.showRedMessage("背包空间不足，请先腾出一个格子。");return true;}
            pending=true;
            item.AttemptRemoval(original=>
            {
                pending=false;
                if(!Allowed||room!=Game1.currentLocation||!Present()||!ReferenceEquals(original,selected)||!original.canBeRemoved(Game1.player)||!Game1.player.couldInventoryAcceptThisItem(original))return;
                if(Game1.player.addItemToInventory(original)!=null)return;
                original.performRemoveAction();room!.furniture.Remove(original);Reset();
            });
            return true;
        }
        if(name is "furniture_preview" or "furniture_place")
        {
            if(name=="furniture_place")Dragging=false;
            tile=new Point((int)(argument&0xffff),(int)((argument>>16)&0xffff));valid=Check(tile);
            if(name=="furniture_place")Place(tile);
        }
        return true;
    }
    public void Publish(Action<string,object?> put,Rectangle frameViewport)
    {
        Update();published=location!.furniture.ToArray();
        put("room.count",published.Length);put("room.selected",selected!=null?1:0);put("room.valid",valid?1:0);put("room.selection",selection);
        put("room.tileX",candidate==null?tile.X:(int)candidate.TileLocation.X);put("room.tileY",candidate==null?tile.Y:(int)candidate.TileLocation.Y);
        put("room.name",location.DisplayName);put("room.mapW",location.Map.Layers[0].LayerWidth*64);put("room.mapH",location.Map.Layers[0].LayerHeight*64);
        put("room.x",frameViewport.X);put("room.y",frameViewport.Y);put("room.w",frameViewport.Width);put("room.h",frameViewport.Height);
        for(int i=0;i<published.Length;i++)
        {
            var rect=published[i].sourceRect.Value;string key="furniture."+i;
            put(key+".sx",rect.X);put(key+".sy",rect.Y);put(key+".sw",rect.Width);put(key+".sh",rect.Height);
        }
        var bounds=candidate?.GetBoundingBox()??Rectangle.Empty;
        put("room.itemW",Math.Max(64,bounds.Width));put("room.itemH",Math.Max(64,bounds.Height));put("room.itemName",selected?.DisplayName??"");
    }
}
#endif
