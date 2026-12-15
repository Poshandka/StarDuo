using System.Collections;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewModdingAPI.Utilities;
using StardewValley;
using StardewValley.Characters;
using StardewValley.Menus;
using StardewValley.TerrainFeatures;
using StardewValley.Tools;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    // Run only on a disposable farm. No hardware input is required. These are
    // calls to the loaded mods, not evidence for iOS delivering physical events.
    private void CheckWaterActions(Action<string,string,Func<bool>> check)
    {
        void Test(string id, string key, Func<IMod,bool> run) => check(id, key, () =>
            Helper.ModRegistry.Get(id) is {} info &&
            AccessTools.Property(info.GetType(), "Mod").GetValue(info) is IMod mod && run(mod));
        static void Call(object obj, string method, params object?[] args) =>
            AccessTools.Method(obj.GetType(), method).Invoke(obj, args);
        static object Arg(Type type, params object?[] args) =>
            Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.Public |
                BindingFlags.NonPublic, null, args, null)!;
        static object Field(object obj, string name) => AccessTools.Field(obj.GetType(), name).GetValue(obj)!;
        Farmer player = Game1.player;
        bool WithTool(Tool tool, Func<bool> action)
        {
            int slot = player.Items.IndexOf(null);
            if (slot < 0 || Game1.activeClickableMenu != null) return false;
            int prev = player.CurrentToolIndex;
            bool moving = player.CanMove, usingTool = player.UsingTool;
            var subscriber = Game1.keyboardDispatcher.Subscriber;
            try
            {
                player.Items[slot] = tool;
                player.CurrentToolIndex = slot;
                return player.CurrentTool == tool && action();
            }
            finally
            {
                Game1.activeClickableMenu = null;
                Game1.keyboardDispatcher.Subscriber = subscriber;
                player.CurrentToolIndex = prev;
                player.Items[slot] = null;
                player.UsingTool = usingTool;
                player.CanMove = moving;
            }
        }
        static BobberBar Bar(int count) => new("128", .5f, false,
            Enumerable.Repeat("(O)JohnPeters.SpeedBobber", count).ToList(), null, false, null, false);

        Test("JohnPeters.SpeedBobber", "tackle-catch-delta", mod =>
        {
            var patch = mod.GetType().Assembly.GetType("SpeedBobber.ObjectPatches", true)!;
            var table = (IDictionary)AccessTools.Field(patch, "totalBonus").GetValue(null)!;
            var postfix = AccessTools.Method(patch, "BobberBar_update_Postfix");
            for (int n = 0; n <= 2; n++)
            {
                var bar = Bar(n);
                try
                {
                    bar.bobberInBar = true;
                    float before = bar.distanceFromCatching;
                    postfix.Invoke(null, new object?[] {Game1.currentGameTime, bar});
                    float expected = n == 0 ? 0f : n == 1 ? 1f / 1500 : 1f / 1000;
                    if (Math.Abs(bar.distanceFromCatching - before - expected) > .000001f) return false;
                }
                finally { table.Remove(bar); }
            }
            return true;
        });

        Test("GrumpyCrouton.WastelessWatering", "watering-suppression", mod => WithTool(new WateringCan(), () =>
        {
            var input = mod.Helper.Input;
            var state = ((Delegate)Field(input, "CurrentInputState")).DynamicInvoke()!;
            var released = (HashSet<SButton>)Field(state, "CustomReleasedKeys");
            var pressed = (HashSet<SButton>)Field(state, "CustomPressedKeys");
            var flag = AccessTools.Field(state.GetType(), "HasNewOverrides");
            var initial = flag.GetValue(state);
            var cursor = input.GetCursorPosition();
            var tile = Vector2.Floor(cursor.GrabTile);
            var here = Game1.currentLocation;
            var key = SButton.MouseLeft;
            if (!key.IsUseToolButton() || pressed.Contains(key) || released.Contains(key) ||
                !here.isTileOnMap(tile) || here.terrainFeatures.ContainsKey(tile) ||
                here.objects.ContainsKey(tile) || here.CanRefillWateringCanOnTile((int)tile.X, (int)tile.Y)) return false;
            int messages = Game1.hudMessages.Count;
            var args = Arg(typeof(ButtonPressedEventArgs), key, cursor, state);
            bool Blocked()
            {
                released.Remove(key);
                Call(mod, "Input_ButtonPressed", null, args);
                return input.IsSuppressed(key);
            }
            try
            {
                bool empty = Blocked();
                var dirt = new HoeDirt(0);
                here.terrainFeatures.Add(tile, dirt);
                bool dry = Blocked();
                dirt.state.Value = HoeDirt.watered;
                bool wet = Blocked();
                Log($"watering empty={empty} dry={dry} wet={wet}");
                return empty && !dry && wet;
            }
            finally
            {
                here.terrainFeatures.Remove(tile);
                released.Remove(key);
                flag.SetValue(state, initial);
                while (Game1.hudMessages.Count > messages) Game1.hudMessages.RemoveAt(Game1.hudMessages.Count - 1);
            }
        }));

        Test("JohnPeters.HorseRenamer", "horse-name-dialog", mod =>
        {
            var farm = Game1.getFarm();
            if (Game1.activeClickableMenu != null || Utility.findHorseForPlayer(player.UniqueMultiplayerID) != null)
                return false;
            var horse = new Horse(Guid.NewGuid(), 1, 1) { currentLocation = farm };
            horse.ownerId.Value = player.UniqueMultiplayerID;
            var previousName = player.horseName.Value;
            var subscriber = Game1.keyboardDispatcher.Subscriber;
            var config = Field(mod, "Config");
            var key = AccessTools.Field(config.GetType(), "HorseRenamerKeypress");
            var old = key.GetValue(config);
            var keys = new KeybindList(SButton.H);
            var button = AccessTools.Property(typeof(Keybind), "GetButtonState");
            try
            {
                player.horseName.Value = "Maple";
                farm.characters.Add(horse);
                if (Utility.findHorseForPlayer(player.UniqueMultiplayerID) != horse) return false;
                key.SetValue(config, keys);
                button.SetValue(keys.Keybinds[0], (Func<SButton,SButtonState>)(_ => SButtonState.None));
                Call(mod, "ButtonsChanged", null, null);
                if (Game1.activeClickableMenu != null || player.horseName.Value != "Maple") return false;
                button.SetValue(keys.Keybinds[0], (Func<SButton,SButtonState>)(_ => SButtonState.Pressed));
                Call(mod, "ButtonsChanged", null, null);
                return Game1.activeClickableMenu is NamingMenu && string.IsNullOrEmpty(player.horseName.Value);
            }
            finally
            {
                Game1.activeClickableMenu = null;
                Game1.keyboardDispatcher.Subscriber = subscriber;
                player.horseName.Value = previousName;
                farm.characters.Remove(horse);
                key.SetValue(config, old);
            }
        });

        Test("Mustafa.StopSoundsWhenAltTabbed", "inactive-game-audio", mod =>
        {
            // InstanceGame.IsActive delegates to GameRunner.instance, not Game1.
            var platform = Field(GameRunner.instance, "Platform");
            var active = AccessTools.Field(platform.GetType(), "_isActive");
            var previous = active.GetValue(platform);
            var opt = Game1.options;
            bool pause = opt.pauseWhenOutOfFocus;
            float music = Game1.musicPlayerVolume, ambient = Game1.ambientPlayerVolume;
            if ((bool)Field(mod, "volumeSaved") || opt.musicVolumeLevel <= 0 || opt.ambientVolumeLevel <= 0)
                return false;
            try
            {
                opt.pauseWhenOutOfFocus = true;
                active.SetValue(platform, false);
                Call(mod, "modLoopMinigame");
                bool silenced = (bool)Field(mod, "volumeSaved") && Game1.musicPlayerVolume == 0 &&
                    Game1.ambientPlayerVolume == 0;
                active.SetValue(platform, true);
                Call(mod, "modLoopMinigame");
                return silenced && !(bool)Field(mod, "volumeSaved") &&
                    Game1.musicPlayerVolume == opt.musicVolumeLevel && Game1.ambientPlayerVolume == opt.ambientVolumeLevel;
            }
            finally
            {
                active.SetValue(platform, previous);
                opt.pauseWhenOutOfFocus = pause;
                Game1.musicPlayerVolume = music;
                Game1.ambientPlayerVolume = ambient;
                Game1.musicCategory.SetVolume(music);
                Game1.ambientCategory.SetVolume(ambient);
                Game1.footstepCategory.SetVolume(opt.footstepVolumeLevel);
                Game1.soundCategory.SetVolume(opt.soundVolumeLevel);
                AccessTools.Field(mod.GetType(),"volumeSaved").SetValue(mod, false);
            }
        });

        Test("f4iTh.ShowCatchQuality", "catch-quality-pixels", mod =>
        {
            var rod = new FishingRod(3);
            rod.fishCaught = true;
            return WithTool(rod, () =>
            {
                var batch = Game1.spriteBatch;
                var gd = batch.GraphicsDevice;
                var targets = gd.GetRenderTargets();
                var viewport = gd.Viewport;
                var scissor = gd.ScissorRectangle;
                using var rt = new RenderTarget2D(gd, 48, 48);
                float rise = (float)(4 * Math.Sin(Game1.currentGameTime.TotalGameTime.TotalMilliseconds / 250));
                var pos = Game1.GlobalToLocal(Game1.viewport, player.Position +
                    new Vector2(-124, rise - 284) + new Vector2(44,108));
                var transform = Microsoft.Xna.Framework.Matrix.CreateTranslation(8 - pos.X, 8 - pos.Y, 0);
                Color[] Render(bool actual, Rectangle sprite)
                {
                    try
                    {
                        gd.SetRenderTarget(rt);
                        gd.Clear(Color.Transparent);
                        batch.Begin(samplerState: SamplerState.PointClamp, transformMatrix: transform);
                        try
                        {
                            if (actual) Call(mod, "OnRenderedWorld", null, new RenderedWorldEventArgs());
                            else batch.Draw(Game1.mouseCursors, pos, sprite, Color.White, 0f, Vector2.Zero, 3f, SpriteEffects.None, 0f);
                        }
                        finally { batch.End(); }
                    }
                    finally
                    {
                        gd.SetRenderTargets(targets);
                        gd.Viewport = viewport;
                        gd.ScissorRectangle = scissor;
                    }
                    Color[] pixels = new Color[48 * 48];
                    rt.GetData(pixels);
                    return pixels;
                }
                foreach (var (quality,x,y) in new[] { (0,0,0), (1,338,400), (2,346,400), (4,346,392) })
                {
                    AccessTools.Field(typeof(FishingRod),"fishQuality").SetValue(rod,quality);
                    Rectangle sprite = new(x, y, 8, 8);
                    var pixels = Render(true, sprite);
                    if (pixels.Any(p => p.A > 0) != (quality > 0) ||
                        quality > 0 && !pixels.SequenceEqual(Render(false, sprite))) return false;
                }
                return true;
            });
        });

        Test("philosquare.SkipFishingMinigame2", "skip-bar-pull-fish", mod =>
        {
            var rod = new FishingRod(3);
            return WithTool(rod, () =>
            {
                var bar = Bar(0);
                var output = (ICollection)Field(Field(rod, "pullFishFromWaterEvent"), "outgoingEvents");
                int count = output.Count;
                Game1.activeClickableMenu = bar;
                AccessTools.Field(typeof(Tool),"lastUser").SetValue(rod, player);
                Call(mod, "Display_MenuChanged", null, Arg(typeof(MenuChangedEventArgs), null, bar));
                return Game1.activeClickableMenu == null && output.Count == count + 1;
            });
        });
    }
}
