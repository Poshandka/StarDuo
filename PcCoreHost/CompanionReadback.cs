#if PRECOMPILED_PC_CORE && !MACOS_PC_CORE
using System.Diagnostics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;
using StardewValley.Menus;

internal sealed partial class PcCompanion
{
    // Each stream owns its surface until its fence retires. Only the game render thread touches GL.
    private sealed class ReadStream : IDisposable
    {
        internal readonly GpuFrameReader Reader = new();
        internal RenderTarget2D? Surface;
        internal Action<Color[], int>? Deliver;
        internal Rectangle Region;
        internal Action? Abandon;
        internal RenderTarget2D Target(GraphicsDevice device, int width, int height)
        {
            if (Reader.Pending) throw new InvalidOperationException("Readback still owns the surface");
            if (Surface == null || Surface.Width != width || Surface.Height != height || Surface.GraphicsDevice != device)
            {
                Surface?.Dispose();
                Surface = new RenderTarget2D(device, width, height, false, SurfaceFormat.Color, DepthFormat.None,
                    0, RenderTargetUsage.PreserveContents);
            }
            return Surface;
        }
        internal void Retire()
        {
            if (Deliver == null) return;
            bool ready = Reader.TryRead(out _);
            if (!ready && Reader.Pending) return;
            var deliver = Deliver;
            var abandon = Abandon;
            Deliver = null;
            Abandon = null;
            if (ready) deliver(Reader.Pixels, Region.Width);
            else abandon?.Invoke();
        }
        public void Dispose()
        {
            Reader.Dispose();
            Surface?.Dispose();
            Surface = null;
            Deliver = null;
            Abandon = null;
        }
    }

    private readonly ReadStream fishRead = new(), calendarRead = new(), mapRead = new(), labelRead = new(), headRead = new(), orientationRead = new();
    private static readonly bool verifyReadback = Environment.GetEnvironmentVariable("STARDUO_PREVIEW_VERIFY") == "1";
    private bool orientationStarted, orientationFailed, imageModeWasOn;
    private string? displayedCalendar;
    private long lastFishingIssue;
    private int imageEpoch;
    private object? lastImageMenu, lastImageFarmer, lastImageLocation;
    private int lastImagePage = -1, lastImageClients = -1;
    private RasterizerState? labelClip;
    private bool AsyncImages => MobileShader.AsyncCompanionReadback && !orientationFailed;
    private static bool IsLabel(string key) => key.StartsWith("module:stardew/text/", StringComparison.Ordinal)
        || key.StartsWith("module:stardew/block/", StringComparison.Ordinal);
    private static bool IsHead(string key) => key.StartsWith("module:stardew/map-head/", StringComparison.Ordinal);

    private void BeginImageFrame()
    {
        bool enabled = MobileShader.AsyncCompanionReadback;
        if (!enabled && !imageModeWasOn && fishRead.Deliver == null && calendarRead.Deliver == null &&
            mapRead.Deliver == null && labelRead.Deliver == null && headRead.Deliver == null && orientationRead.Deliver == null) return;
        if (enabled != imageModeWasOn) { imageEpoch++; imageModeWasOn = enabled; displayedCalendar = null; }
        int clients = (localVisible ? 1 : 0) | (remoteVisible ? 2 : 0);
        if (lastImagePage != page || lastImageClients != clients || lastImageMenu != Game1.activeClickableMenu
            || lastImageFarmer != Game1.player || lastImageLocation != Game1.currentLocation)
        {
            imageEpoch++;
            lastImageMenu = Game1.activeClickableMenu;
            lastImageFarmer = Game1.player;
            lastImageLocation = Game1.currentLocation;
            lastImagePage = page;
            lastImageClients = clients;
        }
        orientationRead.Retire();
        fishRead.Retire(); calendarRead.Retire(); mapRead.Retire(); labelRead.Retire(); headRead.Retire();
        if (!visible || !AsyncImages)
        {
            ReleaseIdle(fishRead); ReleaseIdle(calendarRead); ReleaseIdle(mapRead); ReleaseIdle(labelRead); ReleaseIdle(headRead);
            return;
        }
        if (page != 3) ReleaseIdle(calendarRead);
        if (page != 1) ReleaseIdle(mapRead);
        if (Game1.activeClickableMenu is not BobberBar) ReleaseIdle(fishRead);
        if (!orientationStarted && (HostedTimeline.Enabled || verifyReadback)) VerifyOrientation();
    }

    private static void ReleaseIdle(ReadStream stream)
    {
        if (stream.Surface != null && stream.Deliver == null) stream.Dispose();
    }

    private void VerifyOrientation()
    {
        orientationStarted = true;
        var target = orientationRead.Target(GraphicsDevice, 3, 5);
        // The asymmetric, off-centre crop distinguishes both Y origin and row ordering.
        Color[] reference = new Color[6];
        using var rows = new Texture2D(GraphicsDevice, 1, 5);
        rows.SetData(new[]{Color.Red, Color.Green, Color.Blue, Color.White, Color.Black});
        var rect = new Rectangle(0, 1, 3, 2);
        Render(target, () => batch!.Draw(rows, new Rectangle(0, 0, 3, 5), Color.White), afterDraw: () =>
            Issue(orientationRead, rect, (pixels, _) =>
            {
                orientationFailed = !pixels.AsSpan().SequenceEqual(reference);
                Console.WriteLine("[StarDuo readback] RT crop/row reference: " + (orientationFailed ? "failed; using synchronous images" : "matched"));
            }));
        target.GetData(0, rect, reference, 0, reference.Length);
    }

    private void Issue(ReadStream stream, Rectangle rect, Action<Color[], int> deliver, Action? retry = null)
    {
        stream.Region = rect;
        stream.Deliver = deliver;
        stream.Abandon = () =>
        {
            // In particular, a lost EGL context no longer owns a readable texture.
            // Let the original synchronous renderer rebuild current pixels on the next draw.
            if (!orientationFailed) Console.WriteLine("[StarDuo readback] fence unavailable; using synchronous images");
            orientationFailed = true;
            previewPage = -1;
            dirty = true;
            retry?.Invoke();
        };
        // Pinned GLES Texture2D.PlatformGetData passes rect.Y to glReadPixels and keeps raw rows.
        // A rejected issue has no pending fence; Retire performs the same recovery as a failed poll.
        stream.Reader.Begin(rect, stream.Surface!.Height, 0, topOrigin:false, flipRows:false, boundTarget:true);
    }

    private bool ReadyToIssue => AsyncImages && orientationRead.Deliver == null;
    private void Preview(ReadStream stream, int kind, int width, int height, Action draw, Matrix? transform = null, Func<bool>? valid = null, Action? delivered = null)
    {
        if (stream.Deliver != null || !ReadyToIssue) return;
        var target = stream.Target(GraphicsDevice, width, height);
        int epoch = imageEpoch;
        Render(target, draw, transform, () => Issue(stream, target.Bounds, (pixels, stride) =>
        {
            if (!visible || epoch != imageEpoch || valid?.Invoke() == false) return;
            long next = revision + 1;
            SendPixels("__preview", pixels, stride, height, next);
            delivered?.Invoke();
            previewPage = kind;
            revision = next;
            dirty = true;
        }));
    }

    private static unsafe void SendPixels(string key, Color[] pixels, int width, int height, long version)
    {
        fixed (Color* p = pixels) NativeImage(key, (IntPtr)p, width, height, version);
    }

    private static int Bucket(int value, int minimum, int limit)
    {
        int n = minimum;
        while (n < value && n < limit) n *= 2;
        return Math.Min(limit, n);
    }
    private void AsyncImageRequests()
    {
        long start = Stopwatch.GetTimestamp();
        int requests = 0, atlasWidth = 0, atlasHeight = 0, x = 0, y = 0, shelf = 0, usedWidth = 0;
        bool staticSent = false;
        List<(Label Label, Rectangle Rect)>? labels = null;
        while (requests < 6 && (requests == 0 || Stopwatch.GetElapsedTime(start).TotalMilliseconds < 1.5)
            && imageRequests.TryPeek(out var raw))
        {
            bool label = IsLabel(raw), head = IsHead(raw);
            if (label && labelRead.Deliver != null || head && headRead.Deliver != null || !label && !head && staticSent) break;
            if (label)
            {
                if (labels?.Exists(entry => entry.Label.Key == raw) == true) { imageRequests.TryDequeue(out _); requests++; continue; }
                var item = MakeLabel(raw, raw["module:stardew/".Length..]);
                if (item != null)
                {
                    if (labels == null)
                    {
                        labels = new();
                        atlasWidth = Bucket(item.Width, 512, 4096);
                        atlasHeight = Bucket(item.Height, 256, 2048);
                    }
                    if (item.Width > atlasWidth) break;
                    if (x + item.Width > atlasWidth) { x = 0; y += shelf; shelf = 0; }
                    if (y + item.Height > atlasHeight) break;
                    labels.Add((item, new Rectangle(x, y, item.Width, item.Height)));
                    x += item.Width; usedWidth = Math.Max(usedWidth, x); shelf = Math.Max(shelf, item.Height);
                }
                else NativeImage(raw, IntPtr.Zero, 0, 0, 0);
            }
            else if (head && mapMarkers.TryImage(raw["module:stardew/".Length..], out var face, out var rect))
            {
                string headKey = raw;
                int requestedEpoch = imageEpoch;
                var target = headRead.Target(GraphicsDevice, rect.Width, rect.Height);
                Render(target, () => batch!.Draw(face!, Vector2.Zero, rect, Color.White), afterDraw: () =>
                    Issue(headRead, target.Bounds, (pixels, stride) =>
                    {
                        if (requestedEpoch == imageEpoch) SendPixels(headKey,pixels,stride,rect.Height,0);
                        else NativeImage(headKey,IntPtr.Zero,0,0,0);
                    }, () => imageRequests.Enqueue(headKey)));
            }
            else
            {
                staticSent = true;
                try { if (!SupplyImage(raw)) NativeImage(raw, IntPtr.Zero, 0, 0, 0); }
                catch (Exception e) { Console.WriteLine("[StarDuo image] " + e.Message); NativeImage(raw, IntPtr.Zero, 0, 0, 0); }
            }
            imageRequests.TryDequeue(out _);
            requests++;
        }
        if (labels is { Count: > 0 })
        {
            var target = labelRead.Target(GraphicsDevice, atlasWidth, atlasHeight);
            var region = new Rectangle(0, 0, usedWidth, labels.Max(entry => entry.Rect.Bottom));
            labelClip ??= new RasterizerState { CullMode = CullMode.None, ScissorTestEnable = true };
            RenderSurface(target, () =>
            {
                foreach (var (label, rect) in labels)
                {
                    GraphicsDevice.ScissorRectangle = rect;
                    batch!.Begin(samplerState:SamplerState.PointClamp, rasterizerState:labelClip, transformMatrix:Matrix.CreateTranslation(rect.X,rect.Y,0));
                    try { DrawLabel(label); } finally { batch.End(); }
                }
            }, () => Issue(labelRead, region, (pixels, stride) =>
            {
                foreach (var (label, rect) in labels)
                {
                    var slice = new Color[rect.Width * rect.Height];
                    for (int row = 0; row < rect.Height; row++)
                        Array.Copy(pixels, (rect.Y + row) * stride + rect.X, slice, row * rect.Width, rect.Width);
                    SendPixels(label.Key, slice, rect.Width, rect.Height, 0);
                }
            }, () =>
            {
                foreach (var entry in labels) imageRequests.Enqueue(entry.Label.Key);
            }));
        }
        HostedTimeline.Finish(HostedTimeline.Kind.CompanionImages, start, requests);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            fishRead.Dispose(); calendarRead.Dispose(); mapRead.Dispose(); labelRead.Dispose(); headRead.Dispose(); orientationRead.Dispose();
            labelClip?.Dispose();
        }
        base.Dispose(disposing);
    }
}
#endif
