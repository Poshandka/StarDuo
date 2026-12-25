#if PRECOMPILED_PC_CORE && !MACOS_PC_CORE
using System.Reflection;
using StardewValley;
using StardewValley.Tools;

// AT uses Tool.beginUsing for the bucket and scissors. The brush, spray can
// and catalogue instead listen for SMAPI mouse edges. Touch maps a single tap
// to primary and a hold to secondary without synthesizing another mouse click.
internal static class MobileTextures
{
    private const string Id = "PeacefulEnd.AlternativeTextures";
    private const BindingFlags Methods = BindingFlags.NonPublic | BindingFlags.Instance;
    private static readonly Guid Release811 = new("67fe10c8-89f0-4f1c-acd9-ad97a427f522");
    private static readonly Guid Release800 = new("21e8bfa0-ee41-484c-b7f7-cc117c99c484");
    internal static bool Supports(Guid id) => id == Release811 || id == Release800;
    private static Bindings? loaded;

    internal enum ActionKind { None, Bucket, Scissors, Brush, Spray, Catalogue }

    // 8.0.0 creates unregistered GenericTools and stores their identity in
    // modData. Don't convert the item, persist new IDs or claim unrelated tools.
    private static ActionKind LegacyKind(GenericTool tool)
    {
        var data = tool.modData;
        if (data.ContainsKey("AlternativeTextures.PaintBucketFlag")) return ActionKind.Bucket;
        if (data.ContainsKey("AlternativeTextures.ScissorsFlag")) return ActionKind.Scissors;
        if (data.ContainsKey("AlternativeTextures.PaintBrushFlag")) return ActionKind.Brush;
        if (data.ContainsKey("AlternativeTextures.SprayCanFlag")) return ActionKind.Spray;
        return data.ContainsKey("AlternativeTextures.CatalogueFlag") ? ActionKind.Catalogue : ActionKind.None;
    }

    internal static bool TryResolve(GenericTool tool, out ActionKind action)
    {
        action = tool.ItemId switch
        {
            Id + "_PaintBucket" => ActionKind.Bucket,
            Id + "_Scissors" => ActionKind.Scissors,
            Id + "_PaintBrush" => ActionKind.Brush,
            Id + "_SprayCan" or Id + "_SprayCanRare" => ActionKind.Spray,
            Id + "_Catalogue" => ActionKind.Catalogue,
            _ => ActionKind.None
        };
        if (action is ActionKind.Bucket or ActionKind.Scissors)
            return true; // public game tool entry point, no private binding
        bool legacy = action == ActionKind.None;
        if (legacy && (action = LegacyKind(tool)) == ActionKind.None) return false;
        if (loaded != null) return !legacy || loaded.Legacy;
        try
        {
            var metadata = PcSmapi.RegisteredMod(Id);
            var mod = metadata?.GetType().GetProperty("Mod")?.GetValue(metadata);
            if (mod?.GetType().FullName != "AlternativeTextures.AlternativeTextures" ||
                !Supports(mod.GetType().Module.ModuleVersionId)) return false;
            if (legacy && mod.GetType().Module.ModuleVersionId != Release800) return false;
            loaded = new Bindings(mod);
            return true;
        }
        catch (Exception e)
        {
            Console.WriteLine($"[Alternative Textures] touch binding unavailable: {e.GetBaseException().Message}");
            return false;
        }
    }

    internal static void Use(GenericTool tool, ActionKind action, int x, int y, bool hold)
    {
        try
        {
            if (action is ActionKind.Bucket or ActionKind.Scissors)
            {
                tool.beginUsing(Game1.currentLocation, x, y, Game1.player);
                return;
            }

            if (loaded == null || action == ActionKind.None) return;
            // The desktop handlers take the tile's top-left pixel.
            x = x / 64 * 64;
            y = y / 64 * 64;
            if (action == ActionKind.Catalogue)
                loaded.Catalogue(Game1.player);
            else if (action == ActionKind.Brush)
                (hold ? loaded.Copy : loaded.Paste)(tool, x, y);
            else if (!hold)
                loaded.SprayOnce(tool, x, y);
            else if (loaded.Select(tool, x, y))
                loaded.Picker(Game1.currentLocation, x, y, Game1.player, true);
        }
        catch (Exception e)
        {
            Console.WriteLine($"[Alternative Textures] {tool.ItemId}: {e.GetBaseException().Message}");
            Game1.addHUDMessage(new HUDMessage("无法使用换肤工具，请检查 Alternative Textures 和贴图包。", 3));
        }
    }

    private sealed class Bindings
    {
        internal readonly bool Legacy;
        internal readonly Action<GenericTool,int,int> Copy, Paste;
        private readonly Action<GenericTool,int,int> spray;
        private readonly FieldInfo? lastSprayTile;
        internal readonly Func<GenericTool,int,int,bool> Select;
        internal readonly Func<GameLocation,int,int,Farmer,bool,bool> Picker;
        internal readonly Func<Farmer,bool> Catalogue;

        internal void SprayOnce(GenericTool tool, int x, int y)
        {
            // The mod deduplicates the desktop mouse-down stream by tile.
            // Each world.tap starts a separate stroke, even on a recently
            // repainted tile. Never reset this field for drag or mouse input.
            if (lastSprayTile?.GetValue(spray.Target) is Microsoft.Xna.Framework.Point last && last.X == x && last.Y == y)
                lastSprayTile.SetValue(spray.Target, new Microsoft.Xna.Framework.Point(-1, -1));
            spray(tool, x, y);
        }

        internal Bindings(object mod)
        {
            var type = mod.GetType();
            Legacy = type.Module.ModuleVersionId == Release800;
            var tools = type.Assembly.GetType("AlternativeTextures.Framework.Patches.Tools.ToolPatch", true)!;
            T Bind<T>(string name) where T : Delegate => type.GetMethod(name, Methods)!.CreateDelegate<T>(mod);
            T BindTool<T>(string name) where T : Delegate =>
                tools.GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!.CreateDelegate<T>();
            Copy = Bind<Action<GenericTool,int,int>>("RightClickPaintBrush");
            Paste = Bind<Action<GenericTool,int,int>>("LeftClickPaintBrush");
            Select = Bind<Func<GenericTool,int,int,bool>>("RightClickSprayCan");
            spray = Bind<Action<GenericTool,int,int>>("LeftClickSprayCan");
            lastSprayTile = type.GetField("_lastSprayCanTile", Methods);
            Picker = BindTool<Func<GameLocation,int,int,Farmer,bool,bool>>("UsePaintBucket");
            Catalogue = BindTool<Func<Farmer,bool>>("UseTextureCatalogue");
        }
    }
}
#endif
