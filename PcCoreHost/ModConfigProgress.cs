#if PRECOMPILED_PC_CORE && !MACOS_PC_CORE
using System.Diagnostics;
using System.Runtime.InteropServices;
using Foundation;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;
using StardewValley.Menus;
using StarDuo.ModLibrary;

internal static partial class ModConfigNavigation
{
    internal static ModDiagnostics? Diagnostics;
    private static readonly bool OriginalSave =
        Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_CONFIG_SAVE") == "1";
    private static volatile SaveJob? job;
    internal static bool Applying => job != null;

    [DllImport("__Internal", EntryPoint = "starduo_config_footprint")]
    private static extern long Footprint();
    [DllImport("__Internal", EntryPoint = "os_proc_available_memory")]
    private static extern nuint AvailableMemory();

    private static bool Solo => NSThread.IsMain && Game1.gameMode == 3 &&
        !Game1.IsMultiplayer && Game1.multiplayerMode == Game1.singlePlayer &&
        GameRunner.instance?.gameInstances.Count == 1 && !SaveGame.IsProcessing &&
        Game1.currentLoader == null && !PcCompanion.IsRestoringCheckpoint;

    private static void Submit(ModConfigSave guard, IClickableMenu editor, string id,
        Func<bool> invoke, bool exit, Action<Exception> report)
    {
        if (Applying) return;
        if (OriginalSave || !Solo || AppContext.GetData("StarDuo.ConfigFrames") is not true)
        {
            if (invoke()) FarmRefresh.AfterConfigSave();
            return;
        }
        job = new SaveJob(guard, editor, id, invoke, exit, report);
        AppContext.SetData("StarDuo.ConfigWork", (Func<bool>)job.Update);
        AppContext.SetData("StarDuo.ConfigDraw", (Func<bool>)job.DrawPaused);
        job.Record("prepare");
    }

    private sealed class SaveJob(ModConfigSave guard, IClickableMenu editor, string id,
        Func<bool> invoke, bool exit, Action<Exception> report)
    {
        private readonly DateTime started = DateTime.UtcNow;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly string[] fields = guard.Changes(false);
        private long initial, peak, least, longest, checkpoint;
        private readonly int generation = GC.CollectionCount(GC.MaxGeneration);
        private static long nextPreflight;
        private bool committed, requested;
        internal bool Presented;
        internal SpriteBatch? Painter;
        internal ConfigBatch? Batch { get; private set; }

        private long Sample()
        {
            long left = 0;
            try
            {
                var bytes = Footprint();
                if (initial == 0) initial = bytes;
                peak = Math.Max(peak, bytes);
            }
            catch (EntryPointNotFoundException) { }
            try { left = (long)AvailableMemory(); }
            catch (EntryPointNotFoundException) { }
            if (left > 0 && (least == 0 || least > left)) least = left;
            return left;
        }

        internal void Record(string stage)
        {
            Sample();
            checkpoint = clock.ElapsedMilliseconds;
            Diagnostics?.RecordConfigSave(started, id, fields, exit, stage, Batch?.Completed ?? 0,
                Batch?.Total ?? 0, checkpoint, longest, initial, peak, least);
        }

        private bool Enqueue(int count, Func<bool> next)
        {
            if (job != this || Batch != null || count < 2 || !Solo) return false;
            AppContext.SetData("StarDuo.ConfigRefresh", null);
            Batch = new ConfigBatch(count, next);
            Record("refresh");
            long heap = GC.GetTotalMemory(false);
            int collections = GC.CollectionCount(GC.MaxGeneration);
            long now = Environment.TickCount64;
            if (now >= nextPreflight && Batch.Preflight(heap, least, requested || collections != generation))
            {
                HostedDynamicShader.ReleaseLightingSheets();
                nextPreflight = now + 5000;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false, compacting: false);
            }
            Batch.Collect(checkpoint, heap, least, collections);
            return true;
        }

        private bool Finish(string stage)
        {
            AppContext.SetData("StarDuo.ConfigRefresh", null);
            AppContext.SetData("StarDuo.ConfigDraw", null);
            AppContext.SetData("StarDuo.ConfigWork", null);
            job = null;
            Record(stage);
            return false;
        }

        // The previous complete frame still belongs to Game1. Present its
        // original buffers without allocating a screenshot or touching world
        // assets in the middle of a refresh. Fall back on any layout change.
        internal bool DrawPaused()
        {
            try { return PresentPreviousFrame(); }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException)
            {
                // Layout/graphics resets can invalidate a buffer after the
                // checks. Let the normal game renderer rebuild the scene.
                AppContext.SetData("StarDuo.ConfigDraw", null);
                Console.WriteLine($"[StarDuo GMCM] Redrawing scene after {error.GetType().Name}");
                return false;
            }
        }

        private bool PresentPreviousFrame()
        {
            if (job != this || Batch == null || !Solo || Painter is not { IsDisposed:false } painter ||
                Game1.game1 is not { takingMapScreenshot:false,
                    screen:{ IsDisposed:false, IsContentLost:false } scene,
                    uiScreen:{ IsDisposed:false, IsContentLost:false } hud } game ||
                !game.ShouldDrawOnBuffer()) return false;
            var device = painter.GraphicsDevice;
            var viewport = device.Viewport;
            if (device.RenderTargetCount != 0 || viewport.Width <= 0 || viewport.Height <= 0 ||
                Game1.uiViewport.Width <= 0 || Game1.uiViewport.Height <= 0 ||
                hud.Width != (int)Math.Ceiling(viewport.Width/Game1.options.uiScale) ||
                hud.Height != (int)Math.Ceiling(viewport.Height/Game1.options.uiScale)) return false;

            FarmRefresh.FinishConfigSave();
            device.Clear(Color.Black);
            painter.Begin(samplerState:SamplerState.LinearClamp);
            try
            {
                painter.Draw(scene,viewport.Bounds,Color.White);
                painter.Draw(hud,viewport.Bounds,Color.White);
            }
            finally { painter.End(); }
            return DrawProgress(painter);
        }

        // Called before SGameRunner.Update. Return true to draw without a game
        // tick. Fixed-timestep catch-up updates must wait for the next draw.
        internal bool Update()
        {
            if (job != this) return false;
            if (!Presented) return true;
            Presented = false;
            try
            {
                if (!committed)
                {
                    if (!Solo || editor != view || Game1.activeClickableMenu != owner ||
                        editor.GetChildMenu() != null) return Finish("cancel");
                    requested = CoreSceneDelegate.RelievePressure(warning: false);
                    Record("write");
                    Game1.PushUIMode();
                    try { committed = invoke(); }
                    finally { Game1.PopUIMode(); }
                    if (!committed) return Finish(guard.Error == ModConfigSave.Failure.Write ? "io" : "callback");

                    if (!exit) guard.Changes(true);
                    Record("apply");
                    FarmRefresh.AfterConfigSave();
                    // Allow exactly one normal UpdateTicked for Content Patcher.
                    AppContext.SetData("StarDuo.ConfigRefresh", (Func<int, Func<bool>, bool>)Enqueue);
                    return false;
                }

                AppContext.SetData("StarDuo.ConfigRefresh", null);
                if (Batch == null) return Finish("done");
                long start = clock.ElapsedMilliseconds;
                bool more;
                using (var pool = new NSAutoreleasePool())
                using (FarmRefresh.Open(null))
                    more = Batch.Advance(() => clock.ElapsedMilliseconds - start >= 45);
                long left = Sample();
                if (more && clock.ElapsedMilliseconds - checkpoint >= 750 &&
                    Batch.Collect(clock.ElapsedMilliseconds, GC.GetTotalMemory(false), left,
                        GC.CollectionCount(GC.MaxGeneration)))
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false, compacting: false);
                longest = Math.Max(longest,clock.ElapsedMilliseconds - start);
                if (!more) return Finish("done");
                if (clock.ElapsedMilliseconds - checkpoint >= 750) Record("refresh");
                return true;
            }
            catch (Exception error) when (error is not (OutOfMemoryException or StackOverflowException or AccessViolationException))
            {
                Finish(committed ? "error" : "callback");
                report(error);
                return false;
            }
        }
    }

    private static bool DrawProgress(SpriteBatch batch)
    {
        if (job is not { } current) return false;
        var viewport = batch.GraphicsDevice.Viewport;
        int w = Game1.uiViewport.Width, h = Game1.uiViewport.Height;
        if (w <= 0 || h <= 0) return true;
        batch.Begin(samplerState:SamplerState.PointClamp,transformMatrix:Matrix.CreateScale(viewport.Width / (float)w));
        try
        {
            batch.Draw(Game1.staminaRect,new Rectangle(0,0,w,h),Color.Black * .5f);
            int span = Math.Min(500,w-32);
            var box = new Rectangle((w-span)/2,h/2-48,span,96);
            string text = "正在应用设置…";
            if (current.Batch is { } progress) text += $"  {progress.Completed}/{progress.Total}";
            Caption(batch,box,text);
            if (current.Batch is { } bar)
            {
                var line = new Rectangle(box.X+28,box.Bottom-22,span-56,6);
                batch.Draw(Game1.staminaRect,line,new Color(183,120,63));
                line.Width = line.Width * bar.Completed / bar.Total;
                if (line.Width > 0) batch.Draw(Game1.staminaRect,line,new Color(73,135,40));
            }
        }
        finally { batch.End(); }
        current.Painter = batch;
        current.Presented = true;
        return true;
    }
}
#endif
