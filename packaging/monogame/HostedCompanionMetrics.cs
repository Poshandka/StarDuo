using System;
using System.Collections.Generic;
using System.Reflection;

namespace Microsoft.Xna.Framework
{
    public static class HostedCompanionMetrics
    {
        public enum Interaction { Tool, Dialogue, Fishing, Label }
        public struct Upload
        {
            public long Calls, Bytes;
        }
        public struct EventResult
        {
            public int Count, Missed;
            public double LongestMs;
        }
        private struct Horizon
        {
            public int Count, Frames, Missed;
            public double LongestMs;
        }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Assembly,string> assemblyNames =
            new System.Runtime.CompilerServices.ConditionalWeakTable<Assembly,string>();
        private static readonly object gate = new object();
        private static Dictionary<string,Upload> uploads = new Dictionary<string,Upload>();
        private static long reads, readUs;
        // The game thread owns event marks and the ten rolling delivery slots.
        private static readonly Horizon[,] horizons = new Horizon[4,10];
        private static EventResult[] results = new EventResult[4];
        private static int slot;
        public static void RecordUpload(Assembly caller,long bytes)
        {
            lock (gate)
            {
                string name = assemblyNames.GetValue(caller,a => a.GetName().Name);
                if (uploads.Count >= 256 && !uploads.ContainsKey(name)) name = "(overflow)";
                uploads.TryGetValue(name,out var counts);
                counts.Calls++; counts.Bytes += bytes; uploads[name] = counts;
            }
        }
        internal static void Sync(long microseconds)
        {
            lock (gate) { reads++; readUs += microseconds; }
        }
        public static Dictionary<string,Upload> TakeIO(out long count,out long microseconds)
        {
            lock (gate)
            {
                count = reads; microseconds = readUs;
                reads = readUs = 0;
                var result = uploads; uploads = new Dictionary<string,Upload>();
                return result;
            }
        }
        public static void Mark(Interaction interaction)
        {
            if (HostedTimeline.Enabled) horizons[(int)interaction,slot].Count++;
        }
        public static void Delivered(double intervalMs,int hz)
        {
            int missed = hz > 0 ? (int)Math.Max(0, Math.Round(intervalMs*hz/1000d)-1) : 0;
            for (int i=0;i<4;i++)
            for (int j=0;j<10;j++)
            {
                ref var h = ref horizons[i,j];
                if (h.Count==0) continue;
                h.LongestMs = Math.Max(h.LongestMs,intervalMs);
                h.Missed += missed;
                if (++h.Frames != 10) continue;
                ref var result = ref results[i];
                result.Count += h.Count;
                result.LongestMs = Math.Max(result.LongestMs,h.LongestMs);
                result.Missed += h.Missed*h.Count;
                h=default;
            }
            slot=(slot+1)%10;
        }
        public static EventResult[] TakeEvents()
        {
            var current=results; results=new EventResult[4]; return current;
        }
        public static void Reset()
        {
            TakeIO(out _,out _); TakeEvents(); Array.Clear(horizons,0,horizons.Length); slot=0;
        }
    }
}
