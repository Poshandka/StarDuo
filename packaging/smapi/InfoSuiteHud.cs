using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using StardewValley;
using StardewValley.Menus;

namespace StardewModdingAPI.Framework.ModLoading;

/// <summary>Touch the icons UI Info Suite actually draws, keeping its own tooltip text and options.</summary>
public static class InfoSuiteHud
{
    private static readonly List<ClickableTextureComponent> visible = new(12);
    private static Func<bool>? mouse;
    private static Func<Point>? actionCorner;
    private static int? rowInset;
    private static int actionBottom;
    private static bool prepared, captured;
    private static ClickableTextureComponent? pressed, selected;

    internal static bool Prepare(ModuleDefinition module, string? version)
    {
        if (version != "2.3.7" || module.Mvid != new Guid("87be113b-5804-40fe-a7fd-32595d2b3191"))
            return false;

        MethodReference Bridge(string name) => module.ImportReference(typeof(InfoSuiteHud).GetMethod(name)!);
        var handler = module.GetType("UIInfoSuite2.Infrastructure.IconHandler");
        var reset = handler.Methods.Single(m => m.Name == "Reset");
        var il = reset.Body.GetILProcessor();
        il.InsertBefore(reset.Body.Instructions[0], il.Create(OpCodes.Call, Bridge(nameof(BeginFrame))));
        var position = handler.Methods.Single(m => m.Name == "GetNewIconPosition");
        il = position.Body.GetILProcessor();
        il.InsertBefore(position.Body.Instructions.Single(i => i.OpCode == OpCodes.Ret),
            il.Create(OpCodes.Call, Bridge(nameof(Place))));

        foreach (string name in new[] { "LuckOfDay", "ShowBirthdayIcon", "ShowRainyDayIcon", "ShowTravelingMerchant",
                     "ShowQueenOfSauceIcon", "ShowRobinBuildingStatusIcon", "ShowSeasonalBerry", "ShowToolUpgradeStatus" })
        {
            var type = module.GetType("UIInfoSuite2.UIElements." + name);
            var draw = type.Methods.Single(m => m.HasBody && m.Body.Instructions.Any(i =>
                i.Operand is MethodReference { Name: "draw", DeclaringType.FullName: "StardewValley.Menus.ClickableTextureComponent" }));
            // At the SpriteBatch load the component is already on the stack. Record each
            // instance, including multiple birthdays and the island's separate forecast.
            var batch = draw.Body.Instructions.Last(i =>
                i.Operand is FieldReference { Name: "spriteBatch", DeclaringType.FullName: "StardewValley.Game1" }
                || i.Operand is MethodReference { Name: "get_SpriteBatch" });
            if (batch.OpCode == OpCodes.Callvirt)
                batch = batch.Previous; // tool upgrade uses e.SpriteBatch
            draw.Body.SimplifyMacros();
            il = draw.Body.GetILProcessor();
            il.InsertBefore(batch, il.Create(OpCodes.Dup));
            il.InsertBefore(batch, il.Create(OpCodes.Call, Bridge(nameof(Record))));
            draw.Body.OptimizeMacros();

            var hover = type.Methods.Single(m => m.HasBody && m.Body.Instructions.Any(i =>
                i.Operand is MethodReference { Name: "drawHoverText", DeclaringType.FullName: "StardewValley.Menus.IClickableMenu" }));
            var code = hover.Body.Instructions;
            var hit = code.Single(i => i.Operand is MethodReference { Name: "containsPoint" });
            hit.OpCode = OpCodes.Call;
            hit.Operand = Bridge(nameof(Hover));
            // This build passes the default -1 coordinates after extraItemToShowAmount.
            // Keep the rest of the original drawHoverText arguments, including the font.
            var font = code.Single(i => i.Operand is FieldReference { Name: "dialogueFont" });
            var x = code[code.IndexOf(font) + 11];
            var y = x.Next;
            if (x.OpCode != OpCodes.Ldc_I4_M1 || y.OpCode != OpCodes.Ldc_I4_M1 || y.Next.OpCode != OpCodes.Ldc_R4)
                throw new InvalidOperationException("Unexpected UI Info Suite tooltip layout.");
            hover.Body.SimplifyMacros();
            x.OpCode = y.OpCode = OpCodes.Call;
            x.Operand = Bridge(nameof(Left));
            y.Operand = Bridge(nameof(Top));
            hover.Body.OptimizeMacros();
        }
        return prepared = true;
    }

    public static Func<string, long, bool>? Connect(Func<bool> mouseOwnsWorld, Func<Point> getActionCorner)
    {
        if (!prepared)
            return null;
        mouse = mouseOwnsWorld;
        actionCorner = getActionCorner;
        return Touch;
    }

    private static bool Available => Context.IsWorldReady && Game1.displayHUD && Game1.activeClickableMenu == null &&
        !Game1.dialogueUp && !Game1.eventUp && !Game1.fadeToBlack && Game1.currentMinigame == null;

    // The mod recreates most components every draw. A new icon taking the same
    // slot must not inherit the previous icon's tooltip.
    private static bool Same(ClickableTextureComponent? a, ClickableTextureComponent? b) =>
        a != null && b != null && a.bounds == b.bounds && a.sourceRect == b.sourceRect && a.texture == b.texture;

    public static void BeginFrame()
    {
        rowInset = null;
        if (selected != null && (!Available || mouse?.Invoke() == true || !visible.Contains(selected)))
            selected = null;
        visible.Clear();
    }

    // The Suite lays out 48-unit slots from right to left. Move the whole row
    // before it creates components so the drawing and both hit tests agree.
    public static Point Place(Point original)
    {
        if (rowInset == null)
        {
            var corner = actionCorner?.Invoke() ?? new Point(Game1.uiViewport.Width, 0);
            rowInset = Math.Max(0, original.X + 48 - corner.X);
            actionBottom = corner.Y;
        }
        return new Point(original.X - rowInset.Value, original.Y);
    }

    public static void Record(ClickableTextureComponent icon)
    {
        if (mouse == null || !icon.visible)
            return;
        visible.Add(icon);
        if (Same(icon, selected))
            selected = icon;
    }

    public static bool Hover(ClickableComponent icon, int x, int y)
    {
        if (mouse == null || mouse())
            return icon.containsPoint(x, y);
        return ReferenceEquals(icon, selected) && visible.Contains(selected!);
    }

    public static int Left() => selected?.bounds.Left ?? -1;
    // A wide tooltip can extend to the right edge, over the menu's tap target.
    public static int Top() => selected == null ? -1 : Math.Max(selected.bounds.Bottom, actionBottom) + 12;

    private static ClickableTextureComponent? Find(long packed)
    {
        int x = (int)((ulong)packed >> 32) * Game1.uiViewport.Width / 65535;
        int y = (int)(packed & 65535) * Game1.uiViewport.Height / 65535;
        ClickableTextureComponent? nearest = null;
        int best = int.MaxValue;
        foreach (var icon in visible)
        {
            var rect = icon.bounds;
            var center = rect.Center;
            // Cover the small gaps in the icon row without capturing the whole HUD.
            rect.Inflate(6, 8);
            if (!rect.Contains(x, y))
                continue;
            int distance = Math.Abs(x - center.X) + Math.Abs(y - center.Y);
            if (distance < best)
            {
                best = distance;
                nearest = icon;
            }
        }
        return nearest;
    }

    private static bool Touch(string action, long point)
    {
        switch (action)
        {
            case "world.preview":
                pressed = Available ? Find(point) : null;
                captured = pressed != null || selected != null;
                if (pressed == null)
                    selected = null;
                return captured;
            case "world.tap":
            case "world.hold":
                if (!captured)
                    return false;
                var icon = Available ? Find(point) : null;
                selected = Same(pressed, icon) && !Same(selected, icon) ? icon : null;
                return true;
            case "world.drag":
            case "world.drag_end":
            case "world.move_release":
                return captured;
            case "world.preview_cancel":
                pressed = null;
                captured = false;
                break;
            case "native_pointer":
            case "native_manual_walk":
            case "native_suspended":
            case "toolbar.begin":
            case "camera.begin":
                selected = null;
                break;
        }
        return false;
    }
}
