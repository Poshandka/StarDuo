#if PRECOMPILED_PC_CORE && !MACOS_PC_CORE
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;

// Let's Move It 0.7.1 (Nexus 20943). The plugin owns selection, rendering,
// collision checks and moving. Never synthesize a tool click or edit a map.
internal sealed partial class MobileMoveIt
{
    private readonly PropertyInfo config, enabled, multiple, copy, selection, single, target;
    private readonly MethodInfo select, move, duplicate, occupied, clear, lookup;
    private readonly PropertyInfo origin, offset, area, group, mapOf;
    private readonly PropertyInfo fromMap, isMulti;
    private readonly Type historyType;
    private IClickableMenu? historyMenu;
    private readonly Action sound;
    private readonly FieldInfo previewSlot;
    private readonly Func<Vector2> previewReader;
    private GameLocation? location;
    private object? owned;
    private Point? corner;
    private Rectangle selectionArea;
    private bool? groupOverride, copyOverride;
    internal bool MultiSelect { get; private set; }
    internal bool CopyMode { get; private set; }
    internal int Count => parts.Length;
    internal Rectangle? Box => corner is { } start ? Span(start,preview) :
        (owned!=null && MultiSelect ? new Rectangle(preview,selectionArea.Size) : null);
    private static Rectangle Span(Point a, Point b) => new(Math.Min(a.X,b.X),Math.Min(a.Y,b.Y),
        Math.Abs(a.X-b.X)+1,Math.Abs(a.Y-b.Y)+1);
    private Point source, preview;
    private bool drawn, allowed, releasePending;
    private long refreshPreview;
    public bool Continuous { get; private set; }
    public bool CanUndo => undo != null && owned == null && corner==null && Free && undo.Map == Game1.currentLocation;
    public bool Active => location != null;

    private MobileMoveIt(Assembly assembly)
    {
        Type Require(string name) => assembly.GetType("LetsMoveIt."+name,throwOnError:true)!;
        var selections=Require("SelectionUtils.Selection");
        var active=Require("SelectionUtils.ActiveSelection");
        var settings=Require("ModConfig");
        var item=Require("TargetData.Target");
        static PropertyInfo Property(Type type,string name) =>
            type.GetProperty(name) ?? throw new MissingMemberException(type.Name,name);
        static MethodInfo Method(Type type,string name,params Type[] args) =>
            type.GetMethod(name,args) ?? throw new MissingMethodException(type.Name,name);
        config=Property(Require("ConfigUtils"),"Config");
        enabled=Property(settings,"ModEnabled");
        multiple=Property(settings,"MultiSelect");
        copy=Property(settings,"CopyMode");
        selection=Property(selections,"CurrentSelection");
        previewSlot=selections.GetField("StarDuoPreviewTile",BindingFlags.Public|BindingFlags.Static)
            ?? throw new MissingFieldException(selections.Name,"StarDuoPreviewTile");
        if (previewSlot.FieldType!=typeof(Func<Vector2>)) throw new InvalidOperationException("Unexpected preview type");
        previewReader=PreviewTile;
        single=Property(active,"SingleTarget");
        group=Property(active,"MultipleTargets");
        area=Property(active,"Area");
        fromMap=Property(active,"Location");
        isMulti=Property(active,"IsMultiSelect");
        historyType=Require("Menus.ModMenu");
        mapOf=Property(item,"TargetLocation");
        Preferences();
        target=Property(item,"TargetObject");
        select=Method(selections,"TrySelect",typeof(GameLocation),typeof(Rectangle),typeof(bool),typeof(bool),typeof(bool));
        clear=Method(selections,"ClearActiveSelection");
        // TargetAction polls the keyboard overwrite binding at commit time.
        // Use the same Mod move implementation with overwrite explicitly off.
        move=Method(item,"MoveTo",typeof(GameLocation),typeof(Vector2),typeof(bool));
        duplicate=Method(item,"CopyTo",typeof(GameLocation),typeof(Vector2),typeof(bool));
        lookup=Method(item,"Get",typeof(GameLocation),typeof(Vector2),typeof(Point));
        origin=Property(item,"TilePosition");
        offset=Property(item,"TileOffset");
        sound=Method(Require("Mod1"),"PlaySound").CreateDelegate<Action>();
        occupied=Method(item,"IsOccupied",typeof(GameLocation),typeof(Vector2));

        // Optional 0.7.1 sites. Desktop shortcuts remain the Mod's own
        // (including remapped keys). Only change the inset of their hint.
        void Install(string name,Delegate callback)
        {
            var field=selections.GetField(name,BindingFlags.Public|BindingFlags.Static);
            if (field?.FieldType==callback.GetType()) field.SetValue(null,callback);
        }
        Install("StarDuoHintInset",new Func<int>(MobileHud.MoveItHintInset));
        Install("StarDuoSkipFeed",new Predicate<object>(SkipFeed));
    }

    // The Mod feeds a duplicate of the output to the new machine. A
    // furnace checks fuel first, even for an invalid input like a copper
    // bar. Copy the shell without initiating a second paid operation.
    // Leave fences, custom subclasses and free re-insertion alone.
    private static bool SkipFeed(object source) =>
        source is StardewValley.Object item && item.GetType()==typeof(StardewValley.Object) &&
        item.bigCraftable.Value && item.GetMachineData()?.AdditionalConsumedItems is { Count: >0 };

    internal static MobileMoveIt? Connect()
    {
        try
        {
            var meta=PcSmapi.RegisteredMod("Exblosis.LetsMoveIt");
            var entry=meta?.GetType().GetProperty("Mod")?.GetValue(meta)?.GetType();
            if (entry?.FullName!="LetsMoveIt.ModEntry" ||
                entry.Assembly.GetName().Version is not { Major:0, Minor:7, Build:1 }) return null;
            var adapter=new MobileMoveIt(entry.Assembly);
            if (adapter.enabled.GetValue(adapter.config.GetValue(null)) is not true) return null;
            // SMAPI delivers ButtonPressed before the game updates its cursor
            // tile. Do not delay a normal world click or a menu click.
            HostedInputDevices.PreviewBeforePrimary=()=>MobileWorld.WorldInput && Game1.activeClickableMenu==null &&
                adapter.selection.GetValue(null)!=null;
            return adapter;
        }
        catch (Exception e)
        {
            Console.WriteLine("[Let's Move It] Touch adapter unavailable: "+e.GetBaseException().Message);
            return null;
        }
    }

    private static bool Free => MobileWorld.WorldInput && Game1.activeClickableMenu==null && !Game1.IsMultiplayer &&
        !Game1.dialogueUp && !Game1.freezeControls && Game1.locationRequest==null && !MobileCheckpoint.Saving &&
        Game1.player.CanMove && !Game1.player.UsingTool && !Game1.player.isEating && Game1.fadeToBlackAlpha<=0;
    private static void Hint(string text) => Game1.addHUDMessage(new HUDMessage(text,2));

    private void Deselect()
    {
        drawn=allowed=releasePending=pressing=dragging=false;
        refreshPreview=0;
        var previous=owned;
        owned=null;
        corner=null;
        parts=[];
        movingSources=null;
        if (previous==null) return;
        if (ReferenceEquals(previewSlot.GetValue(null),previewReader)) previewSlot.SetValue(null,null);
        if (ReferenceEquals(previous,selection.GetValue(null))) clear.Invoke(null,null);
    }

    internal void Stop()
    {
        historyMenu=null;
        location=null;
        padCursor=false;
        Deselect();
    }

    internal void Invalidate()
    {
        undo=null;
        Stop();
    }

    internal void Begin()
    {
        if (Active || !Free) return;
        if (selection.GetValue(null)!=null) { Hint("请先按 Esc 取消当前选择");return; }
        if (!Enabled()) return;
        Preferences();
        HostedInputDevices.UseTouchOrController();
        location=Game1.currentLocation;
        preview=Game1.player.TilePoint;
        Describe();
    }

    // Respect GMCM defaults, but keep temporary overlay choices out of
    // config.json and the desktop mouse/keyboard handler.
    private void Preferences()
    {
        var settings=config.GetValue(null);
        MultiSelect=groupOverride ?? multiple.GetValue(settings) is true;
        CopyMode=copyOverride ?? copy.GetValue(settings) is true;
    }

    private bool Enabled()
    {
        if (enabled.GetValue(config.GetValue(null)) is true) return true;
        Stop();Hint("请先启用搬移模组");
        return false;
    }

    private void Describe()
    {
        if (MultiSelect) Hint(CopyMode?"框选复制：拖框或依次选两个角":"批量搬移：拖框或依次选两个角");
        else Hint(CopyMode?"复制：选取原件，再选空位放下":"拖动物品松手放下，或点选后点两次目标格");
    }

    internal void SetMode(bool multipleItems, bool on)
    {
        try
        {
            if (!Free || !Enabled()) return;
            if (multipleItems) groupOverride=on; else copyOverride=on;
            if (Active) Deselect();
            Preferences();
            if (Active) Describe();
        }
        catch (Exception e) { Abort(e); }
    }

    internal void History()
    {
        try
        {
            if (!Free || !Enabled()) return;
            Stop();
            if (selection.GetValue(null)!=null) { Hint("请先按 Esc 取消当前选择");return; }
            HostedInputDevices.UseTouchOrController();
            historyMenu=(IClickableMenu)Activator.CreateInstance(historyType)!;
            Game1.activeClickableMenu=historyMenu;
        }
        catch (Exception e) { Abort(e); }
    }

    // Only adopt a selection from a menu opened by this overlay. Right Alt
    // still uses the unmodified desktop history and cursor.
    private void FinishHistory()
    {
        if (ReferenceEquals(Game1.activeClickableMenu,historyMenu)) return;
        historyMenu=null;
        if (Game1.activeClickableMenu!=null || HostedInputDevices.Active ||
            selection.GetValue(null) is not { } picked) return;
        owned=picked;
        if (!Free || !ReferenceEquals(fromMap.GetValue(picked),Game1.currentLocation))
        { Stop();Hint("请回到原地图再选取");return; }
        if (!Enabled()) return;
        Preferences();
        MultiSelect=isMulti.GetValue(picked) is true;
        location=Game1.currentLocation;
        if (!Adopt(location)) Stop();
    }

    private void Abort(Exception e)
    {
        Invalidate();
        Console.WriteLine("[Let's Move It] "+e.GetBaseException().Message);
        Hint("搬移已中止，请检查 Mod 日志");
    }

    internal void Update()
    {
        if (historyMenu!=null)
        {
            try { FinishHistory(); }
            catch(Exception e) { Abort(e); }
        }
        if (undo != null && (!MobileWorld.Ready || undo.Map != Game1.currentLocation || MobileCheckpoint.Saving ||
            Game1.locationRequest != null || Game1.fadeToBlack)) undo=null;
        if (!Active) return;
        try
        {
            if (!Free || Game1.currentLocation!=location || HostedInputDevices.Active ||
                !ReferenceEquals(owned,selection.GetValue(null)))
            {
                Stop();
                return;
            }
            // Release can arrive in the same update as the last drag sample.
            // Let RenderedWorld rebuild the footprint before checking it.
            if (releasePending && drawn) Commit();
        }
        catch (Exception e) { Abort(e); }
    }

    private bool Pick(Point tile, bool remember)
    {
        if (!MultiSelect) return Select(new Rectangle(tile,new Point(1,1)),remember);
        if (corner is { } start) return Select(Span(start,tile),remember);
        corner=preview=tile;
        Hint("选择另一个角，框住要搬移的物品");
        return true;
    }

    private bool Select(Rectangle bounds, bool remember)
    {
        corner=null;
        var map=location;
        if (map==null || !Enabled() || selection.GetValue(null)!=null) return false;
        if (!map.isTileOnMap(bounds.Location) || !map.isTileOnMap(new Point(bounds.Right-1,bounds.Bottom-1)))
            return false;
        if (bounds.Width*(long)bounds.Height > 2048)
        { Hint("选区过大，请分成几次选择");return false; }
        if (select.Invoke(null,[map,bounds,MultiSelect,false,remember]) is not true ||
            (owned=selection.GetValue(null))==null)
        { Hint("这里没有可搬移的物品");return false; }
        return Adopt(map);
    }

    private bool Adopt(GameLocation map)
    {
        selectionArea=(Rectangle)area.GetValue(owned)!;
        if (!ReadTargets(map))
        { Deselect();Hint("物品状态已变，请重新选择");return false; }
        source=preview=selectionArea.Location;
        previewSlot.SetValue(null,previewReader);
        drawn=allowed=releasePending=false;
        if (MultiSelect) Hint($"已选 {Count} 件，{(CopyMode?"复制":"搬移")}到空位");
        return true;
    }

    private void Aim(Point tile)
    {
        if (preview==tile) return;
        preview=tile;
        allowed=drawn=false;
        refreshPreview=0;
    }

    // Called by the verified Mod's actual preview draw, before it rebuilds
    // the footprint for IsOccupied. Commit only in a later input/update.
    private Vector2 PreviewTile()
    {
        if (owned==null || location==null || location!=Game1.currentLocation ||
            !ReferenceEquals(owned,selection.GetValue(null))) return Game1.currentCursorTile;
        drawn=true;
        return preview.ToVector2();
    }

    internal bool Marker(out Point tile,out int state)
    {
        tile=preview;state=0;
        if (!Active || (owned==null && !padCursor && corner==null)) return false;
        if (owned==null || preview==source) return true;
        try
        {
            // Recheck once on the next draw after RenderedWorld has supplied
            // a moved target's footprint. Never cache the actual placement.
            long now=Environment.TickCount64;
            if (now>=refreshPreview)
            {
                allowed=location!=null && CanPlace(location,preview,CopyMode);
                refreshPreview=refreshPreview==0 ? now+1 : now+150;
            }
            state=allowed?1:-1;
            return true;
        }
        catch(Exception e) { Abort(e);return false; }
    }

    internal void Tap(Point tile)
    {
        Update();
        if (location==null || !location.isTileOnMap(tile)) return;
        try
        {
            if (owned==null) { Pick(tile,!Continuous);return; }
            if (tile==source) { Stop();Hint("已取消搬移");return; }
            if (tile!=preview) { Aim(tile);return; }
            if (drawn) Commit();
        }
        catch (Exception e) { Abort(e); }
    }
}
#endif
