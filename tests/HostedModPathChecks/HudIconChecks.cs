using StardewModdingAPI.Framework.ModLoading;
using StardewValley;
using StardewValley.Menus;
using System.Reflection;
using Microsoft.Xna.Framework;

internal static class HudIconChecks
{
    internal static void Run(Action<bool, string> check)
    {
        bool mouse = false;
        var corner = new Point(875,400);
        check(InfoSuiteHud.Connect(() => mouse, () => corner) == null, "absent UI Info Suite has no touch handler");
        if (Environment.GetEnvironmentVariable("STARDUO_TEST_SUITE_DLL") is { Length: > 0 } file)
        {
            using var module = Mono.Cecil.ModuleDefinition.ReadModule(file);
            check(!InfoSuiteHud.Prepare(module, "2.3.8"), "unverified Suite unchanged");
            check(InfoSuiteHud.Prepare(module, "2.3.7"), "prepare verified Suite");
            var calls = module.Types.SelectMany(t => t.Methods).Where(m => m.HasBody)
                .SelectMany(m => m.Body.Instructions).Select(i => i.Operand).OfType<Mono.Cecil.MethodReference>()
                .Where(m => m.DeclaringType.FullName == typeof(InfoSuiteHud).FullName).ToArray();
            foreach (string name in new[] { "Record", "Hover", "Left", "Top" })
                check(calls.Count(m => m.Name == name) == 8, "all eight Suite icon types " + name);
            check(calls.Count(m => m.Name == "BeginFrame") == 1, "single HUD reset");
            check(calls.Count(m => m.Name == "Place") == 1, "single icon position adjustment");
        }
        else
            typeof(InfoSuiteHud).GetField("prepared", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, true);

        var handle = InfoSuiteHud.Connect(() => mouse, () => corner)!;
        InfoSuiteHud.BeginFrame();
        check(InfoSuiteHud.Place(new(900,260)) == new Point(827,260),
            "first slot clears journal and menu touch targets");
        check(InfoSuiteHud.Place(new(852,260)).X == 779, "row keeps icon spacing");
        InfoSuiteHud.Record(new ClickableTextureComponent(827,260,1));
        Tap(847,280,true);
        check(InfoSuiteHud.Top() == 412, "wide tooltip clears the bottom of the menu touch target");
        Tap(847,420,true);
        check(InfoSuiteHud.Top() == -1, "touching tooltip closes it without starting a walk");
        corner = new Point(1000,0);
        InfoSuiteHud.BeginFrame();
        check(InfoSuiteHud.Place(new(900,260)).X == 900, "recompute the inset after resizing");
        static long Pack(int x, int y) => ((long)Math.Ceiling(x * 65535.0 / Game1.uiViewport.Width) << 32) |
            (long)Math.Ceiling(y * 65535.0 / Game1.uiViewport.Height);
        void Tap(int x, int y, bool owns)
        {
            long p = Pack(x,y);
            check(handle("world.preview", p) == owns, "preview ownership");
            check(handle("world.tap", p) == owns, "tap ownership");
            handle("world.preview_cancel", 0);
        }
        var luck = new ClickableTextureComponent(900, 260, 1);
        var rain = new ClickableTextureComponent(852, 260, 2);
        void Render(params ClickableTextureComponent[] icons)
        {
            InfoSuiteHud.BeginFrame();
            foreach (var icon in icons) InfoSuiteHud.Record(icon);
        }
        Render(luck, rain);
        Tap(920,280,true);
        check(InfoSuiteHud.Hover(luck,0,0) && !InfoSuiteHud.Hover(rain,872,280), "only tapped icon has the tooltip");
        check(InfoSuiteHud.Left() == 900 && InfoSuiteHud.Top() > 300, "tooltip under the icon");
        Tap(872,280,true);
        rain = new ClickableTextureComponent(852, 260, 2);
        Render(luck, rain);
        check(InfoSuiteHud.Hover(rain,0,0), "forecast survives component recreation");
        Tap(100,100,true);
        Tap(100,100,false);
        check(!InfoSuiteHud.Hover(rain,872,280), "touch dismissal ignores stale cursor");
        Tap(872,280,true);
        Tap(872,280,true);
        check(InfoSuiteHud.Top() == -1, "second tap closes");
        Tap(920,280,true);
        check(!handle("native_pointer",0) && InfoSuiteHud.Top() == -1,"virtual keyboard owns its touch");
        handle("world.preview", Pack(920,280));
        check(handle("world.drag",Pack(160,160)), "drag out never starts a route");
        handle("world.preview_cancel", 0);
        Tap(100,100,false);
        Tap(920,280,true);
        var birthday = new ClickableTextureComponent(900,260,3);
        Render(birthday);
        check(!InfoSuiteHud.Hover(birthday,0,0), "no tooltip inherited by a different icon");
        Render(birthday);
        Tap(872,280,false);
        Tap(920,280,true);
        Game1.activeClickableMenu = new object();
        Render();
        Game1.activeClickableMenu = null;
        Tap(920,280,false);
        Game1.uiViewport = (2000, 1000);
        Render(luck);
        Tap(920,280,true);
        mouse = true;
        Render(luck);
        check(InfoSuiteHud.Hover(luck,920,280) && !InfoSuiteHud.Hover(luck,0,0) && InfoSuiteHud.Left() == -1,
            "physical hover returns to the original hit test and tooltip coordinates");
    }
}

// Only the public component surface needed for the touch checks.
namespace Microsoft.Xna.Framework { public readonly record struct Point(int X, int Y); }
namespace StardewModdingAPI { internal static class Context { public static bool IsWorldReady => true; } }
namespace StardewValley
{
    internal static partial class Game1
    {
        internal static (int Width, int Height) uiViewport = (1000, 700);
        internal static object? activeClickableMenu;
        internal static object? currentMinigame => null;
        internal const bool displayHUD = true, dialogueUp = false, eventUp = false, fadeToBlack = false;
    }
}
namespace StardewValley.Menus
{
    public record struct IconBounds(int Left, int Top, int Width, int Height)
    {
        public int Bottom => Top + Height;
        public (int X, int Y) Center => (Left + Width/2, Top + Height/2);
        public void Inflate(int x, int y) { Left-=x; Top-=y; Width+=2*x; Height+=2*y; }
        public bool Contains(int x, int y) => x >= Left && x < Left+Width && y >= Top && y < Bottom;
    }
    public class ClickableComponent
    {
        public IconBounds bounds;
        public bool visible = true;
        public bool containsPoint(int x, int y) => bounds.Contains(x,y);
    }
    public sealed class ClickableTextureComponent : ClickableComponent
    {
        public readonly int sourceRect;
        public int texture => 1;
        public ClickableTextureComponent(int x, int y, int sprite)
        {
            bounds = new IconBounds(x,y,40,40);
            sourceRect = sprite;
        }
    }
}
