using Foundation;
using MetricKit;
using StarDuo.ModLibrary;

namespace StarDuo.ModManagement;

[Register("StarDuoExitSubscriber")]
public sealed class ExitSubscriber : NSObject, IMXMetricManagerSubscriber
{
    private static ExitSubscriber? subscription;
    private readonly ModDiagnostics diagnostics;
    private ExitSubscriber(ModDiagnostics diagnostics) { this.diagnostics = diagnostics; }

    public static void Listen(ModDiagnostics diagnostics)
    {
        if (subscription != null) return;
        try
        {
            var listener = new ExitSubscriber(diagnostics);
            MXMetricManager.SharedManager.Add(listener);
            subscription = listener;
        }
        catch { /* MetricKit is optional. Preserve startup and manual feedback. */ }
    }

    [Export("didReceiveMetricPayloads:")]
    public void DidReceiveMetricPayloads(MXMetricPayload[] payloads)
    {
        foreach (var payload in payloads)
        {
            try
            {
                if (payload.ApplicationExitMetrics is not { } exits) continue;
                var active = exits.ForegroundExitData;
                var background = exits.BackgroundExitData;
                diagnostics.NoteSystemExits((DateTime)payload.TimeStampBegin, (DateTime)payload.TimeStampEnd,
                    (long)active.CumulativeMemoryResourceLimitExitCount, (long)background.CumulativeMemoryResourceLimitExitCount,
                    (long)background.CumulativeMemoryPressureExitCount, (long)active.CumulativeAppWatchdogExitCount,
                    (long)background.CumulativeAppWatchdogExitCount);
            }
            catch { /* Don't fail other payloads for an unavailable metric. */ }
        }
    }

    [Export("didReceiveDiagnosticPayloads:")]
    public void DidReceiveDiagnosticPayloads(MXDiagnosticPayload[] payloads)
    {
        foreach (var payload in payloads)
        {
            try
            {
                if (payload.CrashDiagnostics is not { Length: > 0 } crashes) continue;
                var single = crashes.Length == 1 ? crashes[0] : null;
                diagnostics.NoteSystemCrash((DateTime)payload.TimeStampBegin, (DateTime)payload.TimeStampEnd,
                    crashes.Length, single?.Signal, single?.ExceptionType);
            }
            catch { /* Diagnostics are best effort. */ }
        }
    }
}
