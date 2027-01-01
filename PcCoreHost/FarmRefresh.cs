using System.Diagnostics;
using Foundation;
using Microsoft.Xna.Framework.Graphics;
using StarDuo.ModLibrary;

// Only entered around SMAPI creation, load and overnight callbacks.
// The optional memory check belongs to completed overnight edits only.
internal sealed class FarmRefresh : IDisposable
{
    private readonly ModDiagnostics? diagnostics;
    private readonly Action<NightEdits>? checkEdits;
    private NightEdits? currentEdits;
    private readonly long start = Stopwatch.GetTimestamp();
    private long patcher, seasons;
    private int editors, uploads, waits;
    [ThreadStatic] private static FarmRefresh? active;
    private static readonly bool Original =
        Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_FARM_REFRESH") == "1";

    private FarmRefresh(ModDiagnostics? log, Action<NightEdits>? checkEdits)
    {
        diagnostics = log;
        this.checkEdits = checkEdits;
    }

    // A normal day change has no farm-creation timings to report.
    internal static IDisposable? Open(ModDiagnostics? log, Action<NightEdits>? checkEdits = null)
    {
        if (active != null || !NSThread.IsMain) return null;
        if (!Original)
            AppContext.SetData("StarDuo.FarmTexture", (Func<Texture2D, IDisposable?>)Edit);
        return active = new FarmRefresh(log, checkEdits);
    }

    internal static IDisposable? Handler(string id) =>
        active is { } owner ? new Callback(owner, id) : null;

    private static IDisposable? Edit(Texture2D texture) =>
        active is { } owner ? new Callback(owner, null, texture) : null;

    private sealed class Callback : IDisposable
    {
        private readonly FarmRefresh owner;
        private readonly string? id;
        private readonly NSAutoreleasePool? pool;
        private readonly HostedFarmUploads? batch;
        private readonly bool ownsEdits;
        private readonly long began = Stopwatch.GetTimestamp();

        internal Callback(FarmRefresh owner, string? id, Texture2D? texture = null)
        {
            this.owner = owner;
            this.id = id;
            if (Original) return;
            pool = new NSAutoreleasePool();
            if (texture != null)
            {
                owner.editors++;
                batch = HostedFarmUploads.Begin(texture);
            }
            else if (id == "Pathoschild.ContentPatcher" && owner.checkEdits != null && owner.currentEdits == null)
            {
                owner.currentEdits = new NightEdits();
                ownsEdits = true;
            }
        }

        public void Dispose()
        {
            try
            {
                if (batch != null)
                {
                    batch.Dispose();
                    owner.uploads += batch.Uploads;
                    owner.waits += batch.Waits;
                }
            }
            finally
            {
                pool?.Dispose();
                long elapsed = Stopwatch.GetTimestamp() - began;
                if (id == "Pathoschild.ContentPatcher") owner.patcher += elapsed;
                else if (id == "opoiuuuu.GradualSeasons") owner.seasons += elapsed;
            }

            // Begin returns null for nested uploads. Check only after the
            // outer batch and autorelease pool drain, or when the Mod returns.
            if ((ownsEdits || batch != null) && owner.currentEdits is { } edits)
            {
                if (ownsEdits) owner.currentEdits = null;
                if (edits.Ready(GC.GetTotalAllocatedBytes(false), GC.CollectionCount(GC.MaxGeneration)))
                    owner.checkEdits?.Invoke(edits);
            }
        }
    }

    public void Dispose()
    {
        if (active != this) return;
        active = null;
        if (!Original) AppContext.SetData("StarDuo.FarmTexture", null);
        static long Ms(long ticks) => (long)(1000d * ticks / Stopwatch.Frequency);
        diagnostics?.FinishRefresh(new(Ms(Stopwatch.GetTimestamp() - start), Ms(patcher),
            Ms(seasons), editors, uploads, waits));
    }
}
