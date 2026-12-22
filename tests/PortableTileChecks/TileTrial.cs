using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Mono.Cecil;
using Mono.Cecil.Cil;

// No GPU or real Harmony chain needed. Replace only the two terminal draw sinks
// and supply a controllable idle predicate. Keep tile dispatch and data reads live.
public static class TileTrial
{
    static bool idle;
    static string route = "";
    static object? received;
    static float depth;
    public static bool Inactive(Delegate chain) => chain != null && idle;
    public static void Detour() => route += "detour";
    public static void Sink(string kind, object texture, float z)
    {
        route += kind;
        received = texture;
        depth = z;
    }
    static FieldInfo Field(object instance, string name)
    {
        for (var t = instance.GetType(); t != null; t = t.BaseType)
            if (t.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance) is { } f)
                return f;
        throw new MissingFieldException(name);
    }
    static object New(Type type)
    {
        var value = RuntimeHelpers.GetUninitializedObject(type);
        GC.SuppressFinalize(value);
        return value;
    }

    public static void Run(string input, string monoGame, string originalName)
    {
        using var mod = ModuleDefinition.ReadModule(input);
        var device = mod.GetType("xTile.Display.XnaDisplayDevice");
        var dispatch = device.Methods.Single(m => m.Name == "__StarDuo_DrawTileContent");
        var plain = dispatch.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>().Single(m => m.Name == "DrawPlainMapTile");
        var sink = new MethodDefinition("PlainSink", Mono.Cecil.MethodAttributes.Static, mod.TypeSystem.Void);
        foreach (var p in plain.Parameters) sink.Parameters.Add(new ParameterDefinition(p.ParameterType));
        device.Methods.Add(sink);
        void Capture(MethodDefinition method, string kind, int texture, int z)
        {
            method.Body = new Mono.Cecil.Cil.MethodBody(method);
            var il = method.Body.GetILProcessor();
            il.Emit(OpCodes.Ldstr, kind);
            il.Emit(OpCodes.Ldarg, method.Parameters[texture]);
            il.Emit(OpCodes.Ldarg, method.Parameters[z]);
            il.Emit(OpCodes.Call, mod.ImportReference(typeof(TileTrial).GetMethod(nameof(Sink))!));
            il.Emit(OpCodes.Ret);
        }
        Capture(sink, "plain", 1, sink.Parameters.Count - 1);
        Capture(device.Methods.Single(m => m.Name == "DrawImpl"), "fallback", 3, 2);
        foreach (var m in device.Methods.Where(m => m.Name is "DrawTile" or "__StarDuo_DrawTileContent"))
            foreach (var i in m.Body.Instructions)
            {
                if (i.Operand == plain) i.Operand = sink;
                if (i.Operand is MethodReference { Name: "InactiveTileDrawHooks" })
                    i.Operand = mod.ImportReference(typeof(TileTrial).GetMethod(nameof(Inactive))!);
            }
        using var stream = new MemoryStream();
        mod.Architecture = TargetArchitecture.I386;
        mod.Attributes &= ~ModuleAttributes.Required32Bit;
        mod.Write(stream);
        stream.Position = 0;
        var alc = new AssemblyLoadContext("TileTrial", isCollectible: true);
        // Steam Mac ships x64 IL. Run its managed value types on arm64 too.
        using var framework = ModuleDefinition.ReadModule(monoGame);
        if (!framework.Attributes.HasFlag(ModuleAttributes.ILOnly)) throw new NotSupportedException("expected managed MonoGame");
        framework.Architecture = TargetArchitecture.I386;
        framework.Attributes &= ~ModuleAttributes.Required32Bit;
        using var buffer = new MemoryStream();
        framework.Write(buffer);
        buffer.Position = 0;
        var mg = alc.LoadFromStream(buffer);
        var x = alc.LoadFromStream(stream);
        Type T(string name) => x.GetType("xTile." + name, true)!;
        var host = New(T("Display.XnaDisplayDevice"));
        var sheet = New(T("Tiles.TileSheet"));
        var tile = New(T("Tiles.StaticTile"));
        Field(sheet, "m_sheetSize").SetValue(sheet, Activator.CreateInstance(T("Dimensions.Size"), 8, 8));
        Field(tile, "m_tileSheet").SetValue(tile, sheet);
        var properties = Field(tile, "m_propertyCollection");
        properties.SetValue(tile, Activator.CreateInstance(properties.FieldType));
        var textures = Field(host, "m_tileSheetTextures");
        var map = (IDictionary)Activator.CreateInstance(textures.FieldType)!;
        textures.SetValue(host, map);
        var tex = mg.GetType("Microsoft.Xna.Framework.Graphics.Texture2D", true)!;
        map[sheet] = New(tex);
        Field(host, "__StarDuo_StockTileTransforms").SetValue(host, true);
        var draw = host.GetType().GetMethod("DrawTile")!;
        var original = host.GetType().GetMethod(originalName, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)!;
        void Try(string expected, int index = 3, int px = -17, int py = 85, bool bypass = false, bool empty = false)
        {
            route = "";
            received = null;
            Field(tile, "m_tileIndex").SetValue(tile, index);
            var loc = Activator.CreateInstance(T("Dimensions.Location"), px, py);
            (bypass ? original : draw).Invoke(host, [empty ? null : tile, loc, .625f]);
            if (route != expected) throw new Exception($"expected {expected}, got {route}");
            if (route is "" or "detour") return;
            object Read(string key) => Field(host, key).GetValue(host)!;
            static int Value(object obj, string name) => Convert.ToInt32(Field(obj, name).GetValue(obj));
            var pos = Read("m_tilePosition");
            var src = Read("m_sourceRectangle");
            if (!ReferenceEquals(received, map[sheet]) || depth != .625f ||
                Value(pos, "X") != px || Value(pos, "Y") != py || Value(src, "X") != index % 8 * 16 ||
                Value(src, "Y") != index / 8 * 16 || Value(src, "Width") != 16 || Value(src, "Height") != 16)
                throw new Exception("stale texture, depth, location or source bounds");
        }
        Try("", empty: true);
        Try("plain");
        Try("plain");
        // Isolate each mutation too. A cache keyed only by the tile, the
        // tile index or its position would miss at least one of these.
        map[sheet] = New(tex);
        Try("plain");
        Try("plain", 27);
        Try("plain", 27, 127, -2047);
        var disposed = framework.GetType("Microsoft.Xna.Framework.Graphics.GraphicsResource")
            .Methods.Single(m => m.Name == "get_IsDisposed").Body.Instructions
            .Where(i => i.OpCode == OpCodes.Ldfld).Select(i => (FieldReference)i.Operand).Single();
        Field(map[sheet]!, disposed.Name).SetValue(map[sheet], true);
        Try("", 27, 127, -2047);
        map[sheet] = New(tex);
        Try("plain", 27, 127, -2047);
        Field(host, "__StarDuo_StockTileTransforms").SetValue(host, false);
        Try("fallback");
        Field(host, "__StarDuo_StockTileTransforms").SetValue(host, true);
        var hooks = Field(host, originalName.Replace("_Original_", "_Detour_"));
        var args = hooks.FieldType.GetMethod("Invoke")!.GetParameters().Select(p => Expression.Parameter(p.ParameterType));
        hooks.SetValue(null, Expression.Lambda(hooks.FieldType, Expression.Call(typeof(TileTrial).GetMethod(nameof(Detour))!), args).Compile());
        idle = false;
        Try("detour");
        Try("plain", bypass: true);
        idle = true;
        Try("plain");
        Try("detour", empty: true);
        Field(tile, "__StarDuo_MayOcclude").SetValue(tile, true);
        Try("detour");
        Field(tile, "__StarDuo_MayOcclude").SetValue(tile, false);
        Field(tile, "__StarDuo_ShorePass").SetValue(null, true);
        Try("detour");
        received = null;
        alc.Unload();
    }
}
