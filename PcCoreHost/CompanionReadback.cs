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
        internal ImageLease Lease;
        internal bool Busy => Lease.Busy;
        internal Rectangle Region;
        internal long Started;
        internal Func<Color[],int,int,bool>? Deliver;
        internal Func<int,int>? SliceBytes;
        internal Action<int,bool>? Abandon;
        internal RenderTarget2D Target(GraphicsDevice device, int width, int height)
        {
            if (Busy || Reader.Pending) throw new InvalidOperationException("Readback still owns the surface");
            if (Surface == null || Surface.Width != width || Surface.Height != height || Surface.GraphicsDevice != device)
            {
                Surface?.Dispose();
                Surface = new RenderTarget2D(device, width, height, false, SurfaceFormat.Color, DepthFormat.None,
                    0, RenderTargetUsage.PreserveContents);
            }
            return Surface;
        }
        internal void Clear()
        {
            Lease = default;
            Deliver = null;
            SliceBytes = null;
            Abandon = null;
        }
        internal void Retire(PcCompanion owner, ref ImageCompletionBudget budget)
        {
            if (!Busy) return;
            int bytes = Region.Width * Region.Height * 4;
            if (!Lease.Copied)
            {
                if (!budget.CanSpend(bytes,Stopwatch.GetTimestamp())) return;
                if (!Reader.TryRead(out _))
                {
                    if (Reader.Pending) return;
                    owner.Fallback("fence");
                    try { Abandon?.Invoke(Lease.Index,Lease.Valid(owner.imageEpoch)); }
                    finally { Clear(); }
                    return;
                }
                Lease.Copied = true;
                budget.Copied += bytes;
            }
            // No publication from a previous page, rotation or application session.
            // A stale keyed image must still release the native request.
            while (Busy)
            {
                if (this != owner.orientationRead && (!owner.AsyncImages || !Lease.Valid(owner.imageEpoch)))
                {
                    budget.Discarded += Lease.Count - Lease.Index;
                    try { Abandon?.Invoke(Lease.Index, Lease.Valid(owner.imageEpoch)); }
                    finally { Clear(); }
                    return;
                }
                int size = SliceBytes?.Invoke(Lease.Index) ?? bytes;
                if (!budget.CanSpend(size,Stopwatch.GetTimestamp())) return;
                if (Deliver!(Reader.Pixels,Region.Width,Lease.Index))
                {
                    budget.Published += size;
                    budget.Slices++;
                    if (HostedTimeline.Enabled) imageStats.MaxLatencyMs = Math.Max(imageStats.MaxLatencyMs,Stopwatch.GetElapsedTime(Started).TotalMilliseconds);
                }
                else budget.Discarded++;
                Lease.Advance();
            }
            Clear();
        }
        public void Dispose()
        {
            Reader.Dispose();
            Surface?.Dispose();
            Surface = null;
            Clear();
        }
    }

    private readonly ReadStream fishRead = new(), calendarRead = new(), mapRead = new(), labelRead = new(), headRead = new(), orientationRead = new();
    private static readonly bool verifyReadback = Environment.GetEnvironmentVariable("STARDUO_PREVIEW_VERIFY") == "1";
    private bool orientationStarted, orientationFailed, imageModeWasOn;
    private ReadStream[]? images;
    private int nextImage, lastImageWidth, lastImageHeight;
    private string? imageFailure;
    private sealed class CompletionStats
    {
        public int SheetIssues { get; set; }
        public int SheetDelivered { get; set; }
        public int SheetMatches { get; set; }
        public int SheetFallbacks { get; set; }
        public double MaxSheetDeliveryMs { get; set; }
        public int Frames { get; set; }
        public int Issues { get; set; }
        public int Slices { get; set; }
        public int Discarded { get; set; }
        public int DeferredFrames { get; set; }
        public int PeakStreams { get; set; }
        public int PeakRequests { get; set; }
        public long CopyBytes { get; set; }
        public long PublishBytes { get; set; }
        public double TotalMs { get; set; }
        public double MaxMs { get; set; }
        public double MaxLatencyMs { get; set; }
        public Dictionary<string,int> Failures { get; } = new();
    }
    private static CompletionStats imageStats = new();
    internal static object TakeImageStats()
    {
        var stats = imageStats;
        imageStats = new();
        var c = instance;
        return new { requested=MobileShader.AsyncCompanionReadback, active=c?.ReadyToIssue == true,
            reason=c?.imageFailure ?? (!MobileShader.AsyncCompanionReadback ? "off" :
                c == null ? "unattached" : c.orientationRead.Busy ? "verifying" : "enabled"),
            pending=c?.images?.Count(x => x.Busy) ?? 0, completion=stats };
    }
    private void Fallback(string reason)
    {
        if (HostedTimeline.Enabled) imageStats.Failures[reason] = imageStats.Failures.GetValueOrDefault(reason) + 1;
        if (!orientationFailed) Console.WriteLine("[StarDuo readback] " + reason + "; reverting to synchronous images");
        imageFailure ??= reason;
        orientationFailed = true;
        previewPage = -1;
        dirty = true;
    }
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
        if (!enabled && !imageModeWasOn && (images == null || !Array.Exists(images,static s => s.Busy))) return;
        images ??= [orientationRead,fishRead,calendarRead,mapRead,labelRead,headRead];
        if (enabled != imageModeWasOn) { imageEpoch++; imageModeWasOn = enabled; displayedCalendar = null; }
        int clients = (localVisible ? 1 : 0) | (remoteVisible ? 2 : 0);
        var viewport = GraphicsDevice.Viewport;
        if (lastImageWidth != viewport.Width || lastImageHeight != viewport.Height)
        {
            lastImageWidth = viewport.Width;
            lastImageHeight = viewport.Height;
            imageEpoch++;
            displayedCalendar = null;
        }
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
        long start = Stopwatch.GetTimestamp();
        var budget = new ImageCompletionBudget(start);
        int busy = 0, deferred = 0, firstDeferred = -1;
        for (int i = 0; i < images.Length; i++)
        {
            int index = (nextImage + i) % images.Length;
            var stream = images[index];
            if (!stream.Busy) continue;
            busy++;
            stream.Retire(this,ref budget);
            if (stream.Busy && (stream.Lease.Copied || !budget.CanSpend(stream.Region.Width*stream.Region.Height*4,Stopwatch.GetTimestamp())))
            {
                deferred++;
                if (firstDeferred < 0) firstDeferred = index;
            }
        }
        nextImage = firstDeferred < 0 ? (nextImage+1)%images.Length : firstDeferred;
        if (HostedTimeline.Enabled)
        {
            imageStats.PeakRequests = Math.Max(imageStats.PeakRequests,imageRequests.Count);
            if (busy > 0)
            {
                double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                imageStats.Frames++;
                imageStats.PeakStreams = Math.Max(imageStats.PeakStreams,busy);
                imageStats.TotalMs += ms;
                imageStats.MaxMs = Math.Max(imageStats.MaxMs,ms);
                imageStats.CopyBytes += budget.Copied;
                imageStats.PublishBytes += budget.Published;
                imageStats.Slices += budget.Slices;
                imageStats.Discarded += budget.Discarded;
                if (deferred > 0) imageStats.DeferredFrames++;
                HostedTimeline.Finish(HostedTimeline.Kind.ImageCompletion,start,budget.Published,busy);
            }
        }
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
        if (stream.Surface != null && !stream.Busy) stream.Dispose();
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
                if (!pixels.AsSpan().SequenceEqual(reference)) Fallback("orientation");
                Console.WriteLine("[StarDuo readback] RT crop/row reference: " + (orientationFailed ? "failed; using synchronous images" : "matched"));
            }));
        target.GetData(0, rect, reference, 0, reference.Length);
    }

    private void Issue(ReadStream stream, Rectangle rect, Action<Color[],int> deliver, Action<int,bool>? retry = null)
        => IssueSlices(stream,rect,1,null,(pixels,stride,_) => { deliver(pixels,stride); return true; },retry);

    private void IssueSlices(ReadStream stream, Rectangle rect, int count, Func<int,int>? size,
        Func<Color[],int,int,bool> deliver, Action<int,bool>? retry = null)
    {
        stream.Lease.Begin(imageEpoch,count);
        stream.Started = Stopwatch.GetTimestamp();
        stream.Region = rect;
        stream.SliceBytes = size;
        stream.Deliver = deliver;
        stream.Abandon = retry;
        if (HostedTimeline.Enabled) imageStats.Issues++;
        // No lease may survive an issue failure. The synchronous path will redraw next time.
        if (!stream.Reader.Begin(rect, stream.Surface!.Height, 0, topOrigin:false, flipRows:false, boundTarget:true))
        {
            Fallback("issue");
            try { retry?.Invoke(0,true); }
            finally { stream.Clear(); }
        }
    }

    private bool ReadyToIssue => AsyncImages && !orientationRead.Busy;
    private void Preview(ReadStream stream, int kind, int width, int height, Action draw, Matrix? transform = null, Func<bool>? valid = null, Action? delivered = null)
    {
        if (stream.Busy || !ReadyToIssue) return;
        var target = stream.Target(GraphicsDevice, width, height);
        Render(target, draw, transform, () => IssueSlices(stream, target.Bounds, 1, null, (pixels, stride, _) =>
        {
            if (!visible || valid?.Invoke() == false) return false;
            long next = revision + 1;
            SendPixels("__preview", pixels, stride, height, next);
            delivered?.Invoke();
            previewPage = kind;
            revision = next;
            dirty = true;
            return true;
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
    // One large, keyed sheet per flight. Service unrelated previews normally.
    // No retained pixel cache or additional render target after delivery.
    private static readonly bool originalSheets =
        Environment.GetEnvironmentVariable("STARDUO_SYNC_SHEETS") == "1";
    private sealed record SheetRequest(string Key, string Raw, Texture2D Source, object Generation, long Start);
    private SheetRequest? pendingSheet;
    private bool sheetFallback;
    private readonly GpuFrameReader sheetReader = new();
    private static Texture2D? CurrentSheet(string key) => key switch
    {
        "menu" => Game1.menuTexture, "cursors" => Game1.mouseCursors,
        "objects" => Game1.objectSpriteSheet, "tools" => Game1.toolSpriteSheet,
        "big-craftables" => Game1.bigCraftableSpriteSheet, _ => null
    };

    private bool QueueSheet(string key, string raw, Texture2D source)
    {
        if (originalSheets || sheetFallback || pendingSheet != null ||
            !ReferenceEquals(CurrentSheet(key),source) || (long)source.Width*source.Height is < 262144 or > 2097152)
            return false;
        int texture = source.HostedReadTicket(out var generation);
        if (texture <= 0) return false;
        var request = new SheetRequest(key,raw,source,generation,Stopwatch.GetTimestamp());
        if (!sheetReader.Begin(source.Bounds,source.Height,0,texture:texture))
        {
            sheetFallback = true;
            sheetReader.Dispose();
            if (HostedTimeline.Enabled) imageStats.SheetFallbacks++;
            return false;
        }
        pendingSheet = request;
        if (HostedTimeline.Enabled) imageStats.SheetIssues++;
        return true;
    }

    private void FinishSheet()
    {
        var request = pendingSheet!;
        long begin = Stopwatch.GetTimestamp();
        try
        {
            bool ready = sheetReader.TryRead(out _);
            if (!ready && sheetReader.Pending && Stopwatch.GetElapsedTime(request.Start,begin).TotalMilliseconds < 250)
                return;
            var source = request.Source;
            if (ready && ReferenceEquals(source,CurrentSheet(request.Key)) && source.HostedReadValid(request.Generation))
            {
                if (verifyReadback)
                {
                    var reference = new Color[sheetReader.Pixels.Length];
                    source.GetData(reference);
                    if (!reference.AsSpan().SequenceEqual(sheetReader.Pixels))
                        throw new InvalidOperationException("sheet pixel mismatch");
                    if (HostedTimeline.Enabled) imageStats.SheetMatches++;
                }
                SendPixels(request.Raw,sheetReader.Pixels,source.Width,source.Height,0);
                if (HostedTimeline.Enabled)
                {
                    imageStats.SheetDelivered++;
                    imageStats.MaxSheetDeliveryMs = Math.Max(imageStats.MaxSheetDeliveryMs,
                        Stopwatch.GetElapsedTime(begin).TotalMilliseconds);
                }
                pendingSheet = null;
                return;
            }
            sheetFallback = true;
        }
        catch (Exception ex)
        {
            Console.WriteLine("[StarDuo sheet] " + ex.GetType().Name);
            sheetFallback = true;
        }
        finally
        {
            if (sheetFallback)
            {
                // Retry once through the stock resolver, even on a context switch.
                if (HostedTimeline.Enabled) imageStats.SheetFallbacks++;
                imageRequests.Enqueue(request.Raw);
                pendingSheet = null;
            }
            if (pendingSheet == null) sheetReader.Dispose();
        }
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
            if (label && labelRead.Busy || head && headRead.Busy || !label && !head && staticSent) break;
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
                    }, (_,current) =>
                    {
                        if (current) imageRequests.Enqueue(headKey);
                        else NativeImage(headKey,IntPtr.Zero,0,0,0);
                    }));
            }
            else
            {
                staticSent = true;
                try { if (!SupplyImage(raw)) NativeImage(raw, IntPtr.Zero, 0, 0, 0); }
                catch (Exception e) { Console.WriteLine("[StarDuo image] " + e.Message); NativeImage(raw, IntPtr.Zero, 0, 0, 0); }
            }
            imageRequests.TryDequeue(out _);
            requests++;
            if (pendingSheet != null) break;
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
            }, () => IssueSlices(labelRead, region, labels.Count, i => labels[i].Rect.Width*labels[i].Rect.Height*4,
                (pixels, stride, index) =>
                {
                    var (label, rect) = labels[index];
                    var slice = new Color[rect.Width * rect.Height];
                    ImageLease.Slice(pixels,stride,rect.X,rect.Y,rect.Width,rect.Height,slice);
                    SendPixels(label.Key,slice,rect.Width,rect.Height,0);
                    return true;
                }, (first,current) =>
                {
                    for (int i=first; i<labels.Count; i++)
                    {
                        string key = labels[i].Label.Key;
                        if (current) imageRequests.Enqueue(key);
                        else NativeImage(key,IntPtr.Zero,0,0,0);
                    }
                }));
        }
        HostedTimeline.Finish(HostedTimeline.Kind.CompanionImages, start, requests);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            fishRead.Dispose(); calendarRead.Dispose(); mapRead.Dispose(); labelRead.Dispose(); headRead.Dispose(); orientationRead.Dispose();
            sheetReader.Dispose();
            pendingSheet = null;
            labelClip?.Dispose();
        }
        base.Dispose(disposing);
    }
}
#endif
