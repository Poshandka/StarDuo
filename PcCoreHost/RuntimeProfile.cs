using System.Diagnostics;
using System.Reflection;

internal static class RuntimeProfile
{
#if PORTABLE_PC_HOST
    internal const string Strategy = "portable-interpreter";
#else
    internal const string Strategy = "precompiled-game";
#endif
    internal static readonly string Name = typeof(RuntimeProfile).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "StarDuoAotProfile")?.Value ?? "unknown";
    private static Task<double>? probe;
    internal static double? ProbeMilliseconds => probe is { IsCompletedSuccessfully:true } ? probe.Result : null;
    internal static void StartProbe() => probe ??= Task.Run(Measure);

    // Fixed work across profiles. End conditions based on elapsed time would hide differences.
    private static double Measure()
    {
        var keys = Enumerable.Range(0,64).Select(i => "key-" + i).ToArray();
        var lookup = keys.ToDictionary(k => k, k => k.Length);
        var values = new List<object>(keys);
        int sum = 0;
        long start = Stopwatch.GetTimestamp();
        for (int pass=0; pass<1536; pass++)
        {
            foreach (string value in values)
                sum += lookup[value] + string.Concat("v", value).Length;
        }
        GC.KeepAlive(sum);
        return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }
}
