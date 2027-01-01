using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Newtonsoft.Json.Linq;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Mods;

namespace StardewModdingAPI.Framework.ModLoading;

public static class VirtualKeyboardCompatibility
{
    private static readonly Guid Version110 = new("3cc342b8-2ffd-4ad1-8d47-98f968de7606");
    private static readonly bool Tablet = AppContext.TryGetSwitch("StarDuo.VirtualKeyboard.Tablet", out bool pad) && pad;
    private static bool useWorldKeyScale;
    private static Layout? layout;
    private static Action<string, string, Func<string, bool>, Action<string?, string?>>? prompt;

    internal static bool Prepare(string id, ModuleDefinition module)
    {
        if (id != "DoubleZ.VirtualKeyboard" || module.Mvid != Version110)
            return false;

        var mod = module.GetType("VirtualKeyboard.ModEntry");
        if (OperatingSystem.IsIOS())
            KeepManualVisibility(module, mod);
        if (Tablet)
            SizeTabletControls(module, mod);
        if (Tablet || OperatingSystem.IsIOS())
            KeepWorldKeyCoordinates(module, mod);
        var entry = mod.Methods.Single(m => m.Name == "Entry");
        var il = entry.Body.GetILProcessor();
        // Only the Add control needs the mobile branch. Stardew's toolbar is the PC toolbar.
        var platform = entry.Body.Instructions.Single(i => i.Operand is MethodReference { Name: "get_TargetPlatform" });
        platform.OpCode = OpCodes.Ldc_I4;
        platform.Operand = (int)GamePlatform.Android;
        var end = entry.Body.Instructions.Last();
        il.InsertBefore(end, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(end, il.Create(OpCodes.Call, module.ImportReference(typeof(VirtualKeyboardCompatibility).GetMethod(nameof(Loaded))!)));

        var edit = module.GetType("VirtualKeyboard.KeyButton").Methods.Single(m => m.Name == "ChangeButtonValue");
        var editor = module.ImportReference(typeof(VirtualKeyboardCompatibility).GetMethod(nameof(Edit))!);
        var add = mod.Methods.Single(m => m.Name == "AddButtonPressed");
        var call = add.Body.Instructions.Single(i => i.Operand is MethodReference m && m.FullName == edit.FullName);
        add.Body.GetILProcessor().InsertBefore(call, Instruction.Create(OpCodes.Ldc_I4_1));
        call.OpCode = OpCodes.Call;
        call.Operand = editor;
        edit.Body = new Mono.Cecil.Cil.MethodBody(edit);
        il = edit.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Call, editor);
        il.Emit(OpCodes.Ret);
        return true;
    }

    private static void SizeTabletControls(ModuleDefinition module, TypeDefinition mod)
    {
        var entry = mod.Methods.Single(m => m.Name == "Entry");
        var start = entry.Body.Instructions[0];
        var entryIl = entry.Body.GetILProcessor();
        entryIl.InsertBefore(start, entryIl.Create(OpCodes.Ldarg_1));
        entryIl.InsertBefore(start, entryIl.Create(OpCodes.Call,
            module.ImportReference(typeof(VirtualKeyboardCompatibility).GetMethod(nameof(UpgradeTabletConfig))!)));

        // Change constructor defaults so the author's config reader still honors saved settings.
        var defaults = module.GetType("VirtualKeyboard.ModConfig").Methods.Single(m => m.IsConstructor && !m.IsStatic);
        var scaleField = defaults.Body.Instructions.Single(i => i.Operand is FieldReference { Name: "<ButtonScale>k__BackingField" });
        scaleField.Previous.Operand = 2f;
        var rect = defaults.Body.Instructions.Single(i => i.OpCode == OpCodes.Newobj
            && i.Operand is MethodReference m && m.DeclaringType.FullName == "VirtualKeyboard.ModConfig/Rect");
        foreach (var dimension in new[] { rect.Previous.Previous, rect.Previous })
        {
            dimension.OpCode = OpCodes.Ldc_I4;
            dimension.Operand = 96;
        }

        // The mod normally draws its 16-pixel icon at a fixed scale even when its hit box grows.
        var toggle = mod.Fields.Single(f => f.Name == "VirtualToggleButtonBound");
        var scale = module.ImportReference(typeof(VirtualKeyboardCompatibility).GetMethod(nameof(ToggleScale))!);
        foreach (var draw in mod.Methods.Where(m => m.Name is "Rendered" or "OnRenderedActiveMenu"))
        {
            var four = draw.Body.Instructions.Single(i => i.OpCode == OpCodes.Ldc_R4 && Equals(i.Operand, 4f));
            var il = draw.Body.GetILProcessor();
            four.OpCode = OpCodes.Ldarg_0;
            four.Operand = null;
            var box = il.Create(OpCodes.Ldfld, toggle);
            il.InsertAfter(four, box);
            il.InsertAfter(box, il.Create(OpCodes.Call, scale));
        }

        var button = module.GetType("VirtualKeyboard.KeyButton");
        var hit = button.Methods.Single(m => m.Name == "ShouldTrigger");
        var copy = hit.Body.Instructions.First(i => i.OpCode == OpCodes.Stloc_0);
        var body = hit.Body.GetILProcessor();
        body.InsertBefore(copy, body.Create(OpCodes.Ldarg_0));
        body.InsertBefore(copy, body.Create(OpCodes.Ldfld, button.Fields.Single(f => f.Name == "EditButton")));
        body.InsertBefore(copy, body.Create(OpCodes.Call,
            module.ImportReference(typeof(VirtualKeyboardCompatibility).GetMethod(nameof(KeyHitBounds))!)));
    }

    public static void UpgradeTabletConfig(IModHelper helper)
    {
        // Each KeyButton reads config.json independently in its constructor. Upgrade the stock
        // 1.1.0 layout once before the mod and its buttons read it. Custom sizes take precedence.
        var config = helper.Data.ReadJsonFile<JObject>("config.json");
        if (config?.Value<float?>("ButtonScale") != 1f || config["vToggle"]?["rectangle"] is not JObject toggle
            || toggle.Value<int?>("Width") != 64 || toggle.Value<int?>("Height") != 64
            || toggle.Value<int?>("X") != 36 || toggle.Value<int?>("Y") is not (12 or 108))
            return;

        int oldTop = toggle.Value<int>("Y") + 64 + 16;
        const int left = 36 + 12, top = 108 + 96 + 16;
        if (config.Value<bool?>("Init") == true && config["Buttons"] is JArray buttons)
        {
            foreach (var saved in buttons.OfType<JObject>())
            {
                if (saved["pos"] is not JObject pos || pos.Value<int?>("X") is not int x || pos.Value<int?>("Y") is not int y)
                    continue;
                // Preserve offsets within the upper-left group, including keys dragged to another row.
                // Leave shortcuts positioned elsewhere on the screen anchored to their chosen spot.
                if (x < left || x > left + 384 || y < oldTop - 12 || y > oldTop + 144)
                    continue;
                pos["X"] = left + 2 * (x - left);
                pos["Y"] = top + 2 * (y - oldTop);
            }
        }
        config["ButtonScale"] = 2f;
        toggle["Y"] = 108;
        toggle["Width"] = 96;
        toggle["Height"] = 96;
        string temp = $".keyboard-{Guid.NewGuid():N}.json";
        string tempPath = Path.Combine(helper.DirectoryPath, temp);
        try
        {
            helper.Data.WriteJsonFile(temp, config);
            File.Move(tempPath, Path.Combine(helper.DirectoryPath, "config.json"), true);
        }
        finally
        {
            File.Delete(tempPath);
        }
    }

    public static float ToggleScale(Rectangle bounds) => Math.Max(1, Math.Min(bounds.Width, bounds.Height)) / 16f;

    // The keyboard's normal overlay is drawn in world space. Its saved positions
    // and tablet-sized controls are independent of the underlying inventory scale.
    // The optional UI-layer renderer uses the game's UI coordinates directly.
    private static float KeyUiScale => useWorldKeyScale
        ? Game1.options.baseUIScale * Game1.game1.zoomModifier : Game1.options.uiScale;

    // Game1 composites the UI above the world. Keep the same screen pixels when drawing
    // into its UI target, even if the inventory uses a different scale from the keyboard.
    private static float DrawScale => layer?.DrawingOverlay == true ? Game1.options.uiScale : Game1.options.zoomLevel;
    public static float FromKeyScale(float value) => value * KeyUiScale / DrawScale;
    public static Vector2 FromKeyCoordinates(Vector2 value) => value * KeyUiScale / DrawScale;
    public static Vector2 ToKeyCoordinates(Vector2 value) => value / KeyUiScale * Game1.options.zoomLevel;

    private static void KeepWorldKeyCoordinates(ModuleDefinition module, TypeDefinition mod)
    {
        foreach (var type in new[] { mod, module.GetType("VirtualKeyboard.KeyButton") })
        foreach (var method in type.Methods.Where(m => m.HasBody))
        foreach (var ins in method.Body.Instructions)
        {
            if (ins.Operand is not MethodReference call || call.DeclaringType.FullName != typeof(Utility).FullName)
                continue;
            var replacement = call.Name switch
            {
                nameof(Utility.ModifyCoordinateFromUIScale) => nameof(FromKeyScale),
                nameof(Utility.ModifyCoordinatesFromUIScale) => nameof(FromKeyCoordinates),
                nameof(Utility.ModifyCoordinatesForUIScale) => nameof(ToKeyCoordinates),
                _ => null
            };
            if (replacement != null)
                ins.Operand = module.ImportReference(typeof(VirtualKeyboardCompatibility).GetMethod(replacement)!);
        }
    }

    public static Rectangle KeyHitBounds(Rectangle bounds, bool editing)
    {
        // Include the wooden button face. In Edit mode keep the deletion cross a distinct target.
        if (Tablet && !editing)
            bounds.Inflate(8, 8);
        return bounds;
    }

    private static void KeepManualVisibility(ModuleDefinition module, TypeDefinition mod)
    {
        MethodReference Bridge(string name) => module.ImportReference(typeof(VirtualKeyboardCompatibility).GetMethod(name)!);
        var changed = mod.Methods.Single(m => m.Name == "OnMenuChanged");
        changed.Body = new Mono.Cecil.Cil.MethodBody(changed);
        var il = changed.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Call, Bridge(nameof(MenuChanged)));
        il.Emit(OpCodes.Ret);

        // The toggle and every shortcut, including newly added ones, register their
        // world renderer separately. Keep their order and reuse the mod's own artwork.
        var button = module.GetType("VirtualKeyboard.KeyButton");
        foreach (var type in new[] { mod, button })
        {
            var subscribe = type.Methods.Where(m => m.HasBody).SelectMany(m => m.Body.Instructions)
                .Single(i => i.Operand is MethodReference { Name: "add_Rendered" });
            subscribe.OpCode = OpCodes.Call;
            subscribe.Operand = Bridge(nameof(RegisterDraw));
        }

        // IsShowButton gates both draw paths and the mod's mouse handlers. Suppressing
        // Add/Edit in their action callbacks alone still swallows an inventory click.
        var show = button.Methods.Single(m => m.Name == "IsShowButton");
        il = show.Body.GetILProcessor();
        var start = show.Body.Instructions[0];
        il.InsertBefore(start, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(start, il.Create(OpCodes.Isinst, module.GetType("VirtualKeyboard.ControlButton")));
        il.InsertBefore(start, il.Create(OpCodes.Brfalse, start));
        il.InsertBefore(start, il.Create(OpCodes.Call, Bridge(nameof(ShowControls))));
        il.InsertBefore(start, il.Create(OpCodes.Brtrue, start));
        il.InsertBefore(start, il.Create(OpCodes.Ldc_I4_0));
        il.InsertBefore(start, il.Create(OpCodes.Ret));

        // Collapsing the keyboard also ends layout editing. Never close the underlying chest.
        var edit = mod.Methods.Single(m => m.Name == "ChangeEditButton");
        var exit = edit.Body.Instructions.Last(i => i.Operand is MethodReference { Name: "exitActiveMenu" });
        exit.Operand = Bridge(nameof(CloseKeyboardEditor));
        foreach (var control in mod.Methods.Where(m => m.Name is "EditButtonPressed" or "AddButtonPressed"))
        {
            il = control.Body.GetILProcessor();
            var first = control.Body.Instructions[0];
            il.InsertBefore(first, il.Create(OpCodes.Ldarg_0));
            il.InsertBefore(first, il.Create(OpCodes.Call, Bridge(nameof(CanEditKeyboard))));
            il.InsertBefore(first, il.Create(OpCodes.Brtrue, first));
            il.InsertBefore(first, il.Create(OpCodes.Ret));
        }
        var toggle = mod.Methods.Single(m => m.Name == "VirtualToggleButtonPressed");
        var store = toggle.Body.Instructions.Single(i => i.OpCode == OpCodes.Stfld && i.Operand is FieldReference { Name: "EnabledStage" });
        toggle.Body.GetILProcessor().InsertAfter(store, Instruction.Create(OpCodes.Call, Bridge(nameof(SaveVisibility))));
    }

    private const string VisibilityFile = "data/stardew-keyboard.json";
    private static bool IsEditor(object? menu) => menu?.GetType().FullName == "VirtualKeyboard.VirtualKeyboardMenu";

    public static bool ShowControls() => Game1.activeClickableMenu == null || IsEditor(Game1.activeClickableMenu);

    private static KeyboardLayer? layer;

    public static void RegisterDraw(IDisplayEvents display, EventHandler<RenderedEventArgs> draw)
    {
        if (layer == null || !ReferenceEquals(layer.Display, display))
            layer = new KeyboardLayer(display);
        layer.Draw += draw;
    }

    private sealed class KeyboardLayer
    {
        public readonly IDisplayEvents Display;
        public event EventHandler<RenderedEventArgs>? Draw;
        public bool DrawingOverlay { get; private set; }
        private readonly RenderedEventArgs args = new();
        private bool above;

        public KeyboardLayer(IDisplayEvents display)
        {
            Display = display;
            display.Rendered += (sender, e) =>
            {
                if (!above)
                    Draw?.Invoke(sender, e);
            };
        }

        public void SetMenu(bool open)
        {
            if (open == above)
                return;
            above = open;
            // Only listen for individual render steps while a menu needs the overlay.
            if (open)
                Display.RenderedStep += OnStep;
            else
                Display.RenderedStep -= OnStep;
        }

        private void OnStep(object? sender, RenderedStepEventArgs e)
        {
            // This pass is still in UI mode but outside the phone's menu zoom.
            if (e.Step != RenderSteps.Overlays)
                return;
            DrawingOverlay = true;
            try { Draw?.Invoke(sender, args); }
            finally { DrawingOverlay = false; }
        }
    }

    public static bool CanEditKeyboard(IMod mod)
    {
        if (ShowControls())
            return true;
        mod.Helper.Input.Suppress(SButton.MouseLeft);
        return false;
    }

    public static void CloseKeyboardEditor()
    {
        if (IsEditor(Game1.activeClickableMenu))
            Game1.exitActiveMenu();
    }

    public static void MenuChanged(MenuChangedEventArgs e)
    {
        // A player who already chose the mod's UI renderer keeps that renderer.
        layer?.SetMenu(e.NewMenu != null && !IsEditor(e.NewMenu) && layout?.UsesWorldLayer == true);
        if (IsEditor(e.OldMenu) && !IsEditor(e.NewMenu))
            layout?.EndEditing();
    }

    public static void SaveVisibility() => layout?.SaveVisibility();

    public static void Loaded(object mod) => layout = new Layout(mod);

    public static Func<float, float, bool>? Connect(Action<string, string, Func<string, bool>, Action<string?, string?>> editor)
    {
        if (layout == null)
            return null;
        prompt = editor;
        return layout.Contains;
    }

    public static void Edit(object button, bool added)
    {
        if (layout is { } active && prompt != null)
            active.Edit(button, added, prompt);
    }

    private sealed class Layout
    {
        private readonly object mod, config;
        private readonly IList keys, controls;
        private readonly FieldInfo toggle, offset, bounds, close, hidden, deleted, editing, key, alias, label;
        private readonly PropertyInfo aboveMenu;
        private readonly FieldInfo stage, editMode;
        private readonly MethodInfo measure, save;

        public bool UsesWorldLayer { get; }

        public Layout(object mod)
        {
            this.mod = mod;
            var entry = mod.GetType();
            var button = entry.Assembly.GetType("VirtualKeyboard.KeyButton", true)!;
            const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            config = entry.GetField("ModConfig", fields)!.GetValue(mod)!;
            aboveMenu = config.GetType().GetProperty("AboveMenu")!;
            UsesWorldLayer = (int)aboveMenu.GetValue(config)! == 0;
            useWorldKeyScale = Tablet && UsesWorldLayer;
            toggle = entry.GetField("VirtualToggleButtonBound", fields)!;
            offset = entry.GetField("ToolbarOffset", fields)!;
            keys = (IList)entry.GetField("Buttons", fields)!.GetValue(mod)!;
            controls = (IList)entry.GetField("ControlButtons", fields)!.GetValue(mod)!;
            bounds = button.GetField("TextBounds", fields)!;
            close = button.GetField("CloseButtonBounds", fields)!;
            hidden = button.GetField("Hidden", fields)!;
            stage = entry.GetField("EnabledStage", fields)!;
            editMode = entry.GetField("EnableEditButton", fields)!;
            deleted = button.GetField("Deleted", fields)!;
            editing = button.GetField("EditButton", fields)!;
            key = button.GetField("ButtonKey", fields)!;
            alias = button.GetField("Alias", fields)!;
            label = button.GetField("PaddingAlias", fields)!;
            measure = button.GetMethod("CalcBounds")!;
            save = entry.GetMethod("UpdateAllButtons")!;
            MoveStockLayoutBelowWindowControls();
            if (OperatingSystem.IsIOS() && ((IMod)mod).Helper.Data.ReadJsonFile<JObject>(VisibilityFile)?.Value<bool?>("Expanded") == true)
            {
                stage.SetValue(mod, 1);
                foreach (var item in keys.Cast<object>().Concat(controls.Cast<object>()))
                    hidden.SetValue(item, false);
            }
        }

        public void EndEditing()
        {
            editMode.SetValue(mod, false);
            foreach (var item in keys)
                editing.SetValue(item, false);
        }

        public void SaveVisibility() => ((IMod)mod).Helper.Data.WriteJsonFile(VisibilityFile,
            new JObject { ["Expanded"] = (int)stage.GetValue(mod)! != 0 });

        private void MoveStockLayoutBelowWindowControls()
        {
            var anchor = (Rectangle)toggle.GetValue(mod)!;
            if (anchor != new Rectangle(36, 12, 64, 64) && !(Tablet && anchor == new Rectangle(36, 12, 96, 96)))
                return;
            var type = config.GetType();
            var setting = type.GetProperty("vToggle")!.GetValue(config)!;
            var rectangle = setting.GetType().GetProperty("rectangle")!.GetValue(setting)!;
            // Leave space for the iPad window controls and the iPhone's top-edge gesture.
            const int inset = 96;
            anchor.Y += inset;
            rectangle.GetType().GetField("Y")!.SetValue(rectangle, anchor.Y);
            toggle.SetValue(mod, anchor);

            // On a fresh install the mod positions its keys on first draw. For an existing
            // config, migrate just the original shortcuts still sitting on their stock row.
            var savedKeys = (IList)type.GetProperty("Buttons")!.GetValue(config)!;
            for (int i = 0; i < keys.Count; ++i)
            {
                var button = keys[i]!;
                var box = (Rectangle)bounds.GetValue(button)!;
                if (box.Y != 92 || (SButton)key.GetValue(button)! is not (SButton.P or SButton.I or SButton.O or SButton.Q))
                    continue;
                var saved = savedKeys[i]!;
                var pos = saved.GetType().GetProperty("pos")!.GetValue(saved)!;
                box.Y += inset;
                pos.GetType().GetField("Y")!.SetValue(pos, box.Y);
                bounds.SetValue(button, box);
            }
        }

        public bool Contains(float x, float y)
        {
            if (!Context.IsWorldReady || (!OperatingSystem.IsIOS() && Game1.activeClickableMenu is { } menu && (int)aboveMenu.GetValue(config)! == 0
                && menu.GetType().FullName != "VirtualKeyboard.VirtualKeyboardMenu"))
                return false;
            var window = Game1.game1.Window.ClientBounds;
            // Match SMAPI's cursor ScreenPixels and the mod's own UI-scale conversion.
            var cursor = new Vector2(x * window.Width, y * window.Height) / KeyUiScale;
            var point = new Point((int)cursor.X, (int)cursor.Y);
            if (((Rectangle)toggle.GetValue(mod)!).Contains(point))
                return true;
            point -= (Point)offset.GetValue(mod)!;
            return (ShowControls() && Hits(controls, point)) || Hits(keys, point);
        }

        private bool Hits(IList buttons, Point p)
        {
            foreach (var button in buttons)
            {
                if ((bool)hidden.GetValue(button)! || (bool)deleted.GetValue(button)!)
                    continue;
                bool inEditor = (bool)editing.GetValue(button)!;
                if (KeyHitBounds((Rectangle)bounds.GetValue(button)!, inEditor).Contains(p)
                    || (inEditor && ((Rectangle)close.GetValue(button)!).Contains(p)))
                    return true;
            }
            return false;
        }

        // The original Add puts every new key beside Add, inside iPadOS's window-drag area.
        // Work in the mod's saved coordinates, before its toolbar offset is applied.
        private Point PositionNewKey(object button)
        {
            const int gap = 22;
            var size = (Rectangle)bounds.GetValue(button)!;
            var anchor = (Rectangle)toggle.GetValue(mod)!;
            var shift = (Point)offset.GetValue(mod)!;
            int left = anchor.Left - shift.X + 12, top = anchor.Bottom - shift.Y + 16;
            var window = Game1.game1.Window.ClientBounds;
            int right = (int)(window.Width / KeyUiScale) - shift.X - 12;
            int bottom = (int)(window.Height / KeyUiScale) - shift.Y - 12;
            var occupied = keys.Cast<object>().Where(k => k != button && !(bool)deleted.GetValue(k)!)
                .Select(k => (Rectangle)bounds.GetValue(k)!).OrderBy(r => r.Left).ToArray();
            for (int y = top; y + size.Height <= bottom; y += size.Height + gap)
            {
                int x = left;
                foreach (var other in occupied)
                {
                    if (other.Bottom + gap <= y || y + size.Height + gap <= other.Top)
                        continue;
                    if (x + size.Width + gap <= other.Left)
                        break;
                    x = Math.Max(x, other.Right + gap);
                }
                if (x + size.Width <= right)
                    return new Point(x, y);
            }
            return new Point(left, top);
        }

        public void Edit(object button, bool added, Action<string, string, Func<string, bool>, Action<string?, string?>> editor)
        {
            var current = (SButton)key.GetValue(button)!;
            bool Valid(string value) => Enum.TryParse<SButton>(value.Trim(), true, out var result)
                && result != SButton.None && Enum.IsDefined(typeof(SButton), result);
            editor(added ? "" : current.ToString(), added ? "" : (string)alias.GetValue(button)!, Valid, (value, caption) =>
            {
                if (!keys.Contains(button))
                    return;
                if (value == null || !Valid(value))
                {
                    if (!added)
                        return;
                    deleted.SetValue(button, true);
                }
                else
                {
                    var selected = Enum.Parse<SButton>(value.Trim(), true);
                    var text = string.IsNullOrWhiteSpace(caption) ? selected.ToString() : caption!.Trim();
                    key.SetValue(button, selected);
                    alias.SetValue(button, text);
                    label.SetValue(button, text);
                    var box = (Rectangle)bounds.GetValue(button)!;
                    measure.Invoke(button, [box.X, box.Y]);
                    if (added)
                    {
                        var position = PositionNewKey(button);
                        measure.Invoke(button, [position.X, position.Y]);
                    }
                }
                save.Invoke(mod, null);
            });
        }
    }
}
