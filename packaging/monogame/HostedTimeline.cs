using System;
using System.Diagnostics;
using System.Threading;

namespace Microsoft.Xna.Framework
{
    // A single monotonic clock for game, audio and content threads. Only a private
    // performance recording enables this ring. Producers never touch the filesystem.
    public static class HostedTimeline
    {
        public enum Kind { Update, FrameGap, Scene, AtlasDraw, AtlasRead, CompanionBuild, StatePublish, NativeSlots, StreamQueue,
            AudioRestart, AudioRefill, CueStart, CueSubmit, AssetRead, WaveRead, OggWait, WorldTargets, WorldBudget, AudioVoice, CueLock, CompanionImages, SyncReadback, DefaultDepth, ReadbackIssue, ReadbackReady, ImageCompletion, AudioPhase, EffectReplay, EffectBuffer,
            LightingGround, LightingSheet, LightingCatalog, EffectDepth, LightingCorners, EffectEnd, ShaderCalls, ShaderTime, LateCallback, CallbackWork, ZoomAllocation, UpdateCarry, ShadowAllocation }

        public readonly struct Entry
        {
            public readonly long At, A, B, C;
            public readonly Kind Type;
            internal Entry(long at, Kind type, long a, long b, long c)
            { At = at; Type = type; A = a; B = b; C = c; }
        }

        private const int Capacity = 4096;
        private static readonly object gate = new object();
        private static Entry[] entries;
        private static int start, count, dropped;
        private static long origin;
        private static volatile bool enabled;
        public static bool Enabled => enabled;
        public static uint NameId(string name)
        {
            uint hash = 2166136261;
            if (name != null) foreach (char c in name) hash = unchecked((hash ^ c) * 16777619);
            return hash;
        }
        // Only the primary buffer for each play. Pair with AudioVoice releases
        // to distinguish source reuse from reuse of the instance's AL buffers.
        internal static void RecordEffectBuffer(int source, int firstBuffer, bool pooled, bool xact)
        {
            Add(Kind.EffectBuffer, source, firstBuffer, (pooled ? 1 : 0) | (xact ? 2 : 0));
        }
        // Trace slow driver calls only. Phase numbers are stable on disk.
        internal enum SourceStage
        {
            Properties=1, Detach=2, Bind=3, Effects=4, Start=5, Reset=6, Stop=7, Unbind=8,
            Prepare=9, ReadFilter=10, Upload=11, Enqueue=12, Unqueue=13, Replay=14
        }
        internal static long EndSourceStage(long started, int voice, SourceStage stage)
        {
            long now = Stopwatch.GetTimestamp();
            long us = Microseconds(now - started);
            if (us < 250) return now;
            Add(Kind.AudioPhase, voice, (int)stage, us);
            return Stopwatch.GetTimestamp();
        }
        public static long Start() => enabled ? Stopwatch.GetTimestamp() : 0;
        public readonly struct Scope : IDisposable
        {
            private readonly Kind kind;
            private readonly long started, id;
            internal Scope(Kind kind, string name)
            { this.kind = kind; started = Start(); id = started != 0 ? NameId(name) : 0; }
            public void Dispose() => Finish(kind, started, id);
        }
        public static Scope Measure(Kind kind, string name) => new Scope(kind, name);
        public static long Microseconds(long ticks) => (long)(ticks * (1000000.0 / Stopwatch.Frequency));
        public static void Enable()
        {
            lock (gate)
            {
                enabled = false;
                shaderSamples = null;
                entries = new Entry[Capacity];
                start = count = dropped = 0;
                origin = Stopwatch.GetTimestamp();
                enabled = true;
            }
        }
        public static void Disable() { lock (gate) enabled = false; }

        public static void Add(Kind kind, long a = 0, long b = 0, long c = 0)
        {
            if (!enabled) return;
            lock (gate)
            {
                if (!enabled) return;
                int index = (start + count) % Capacity;
                entries[index] = new Entry(Microseconds(Stopwatch.GetTimestamp() - origin), kind, a, b, c);
                if (count < Capacity) ++count;
                else { start = (start + 1) % Capacity; ++dropped; }
            }
        }

        public static void Finish(Kind kind, long since, long a = 0, long b = 0)
        {
            if (since == 0) return;
            long us = Microseconds(Stopwatch.GetTimestamp() - since);
            if (kind == Kind.SyncReadback) HostedCompanionMetrics.Sync(us);
            Add(kind, a, b, us);
        }

        // Diagnostic-only entry points are bound by the verified lighting adapter.
        // Everything here runs on the game thread, including the window drain.
        private struct Sample
        {
            public long Calls, Timed, Ticks;
            public uint Random;
        }
        private static Sample[] shaderSamples;

        public static long BeginShaderSample(int index)
        {
            if (!enabled || (uint)index >= 48) return 0;
            if (shaderSamples == null) shaderSamples = new Sample[48];
            ref var sample = ref shaderSamples[index];
            sample.Calls++;
            // Time every batch. Subsample individual sprites with a changing
            // stride so repeats of one map row cannot dominate the samples.
            if (index >= 8 && index < 40)
            {
                sample.Random = unchecked(1664525u * sample.Random + 1013904223u);
                if (sample.Random >> 27 != 0) return 0;
            }
            return Stopwatch.GetTimestamp();
        }

        public static void EndShaderSample(long started, int index)
        {
            if (started == 0 || !enabled || shaderSamples == null || (uint)index >= 48) return;
            ref var sample = ref shaderSamples[index];
            sample.Ticks += Stopwatch.GetTimestamp() - started;
            sample.Timed++;
        }

        private static void DrainShaderSamples()
        {
            if (shaderSamples == null) return;
            for (int i = 0; i < shaderSamples.Length; i++)
            {
                ref var sample = ref shaderSamples[i];
                if (sample.Calls == 0) continue;
                Add(Kind.ShaderCalls, i, sample.Calls, sample.Timed);
                Add(Kind.ShaderTime, i, sample.Timed, Microseconds(sample.Ticks));
                sample.Calls = sample.Timed = sample.Ticks = 0;
            }
        }

        public static Entry[] Take(out int lost)
        {
            lock (gate)
            {
                DrainShaderSamples();
                var result = new Entry[count];
                int first = Math.Min(count, Capacity - start);
                if (first > 0) Array.Copy(entries, start, result, 0, first);
                if (count > first) Array.Copy(entries, 0, result, first, count - first);
                lost = dropped;
                start = count = dropped = 0;
                return result;
            }
        }
    }
}
