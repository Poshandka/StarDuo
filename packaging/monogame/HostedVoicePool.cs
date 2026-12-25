using System;
using System.Collections.Generic;

namespace Microsoft.Xna.Framework.Audio
{
    // OpenAL can still be retiring the previous buffer when a source is
    // returned. Prefer the longest-idle free voice, without ever waiting,
    // limiting polyphony or stealing a voice. The owner holds its existing lock.
    internal sealed class HostedVoicePool
    {
        // A native source and an XACT instance are separate resources. The
        // latter owns its AL buffers across plays. Picking the most recently
        // freed instance can upload into just-detached buffers even when the
        // source has been idle for seconds. Keep the same pool and reset path.
        private static readonly bool rotateInstances =
            Environment.GetEnvironmentVariable("STARDUO_AUDIO_LEGACY_RECYCLE") != "1" &&
            Environment.GetEnvironmentVariable("STARDUO_AUDIO_LEGACY_INSTANCES") != "1";

        // Only called for iOS stereo 16-bit XACT. Three 16 KiB chunks cover
        // 279 ms at 44.1 kHz. Five cover 464 ms across a pair of slow refills.
        // Re-evaluate on every play: a pooled music instance may next play a UI cue.
        private static readonly bool stockDepth =
            Environment.GetEnvironmentVariable("STARDUO_AUDIO_LEGACY_DEPTH") == "1";

        // A completed XACT clip has no more PCM to queue. Leave live
        // streams and the dynamic audio API on their normal restart path.
        internal static bool FinalBeforeRefill(bool xact, bool dynamicSound, bool finished)
            => xact && !dynamicSound && finished;

        internal static int StreamDepth(int original, int sampleRate, int bytes)
            => !stockDepth && original == 3 && sampleRate >= 44100 && bytes >= 5L * sampleRate * 4
                ? 5 : original;

        internal static int EffectSlot(int count, bool forXAct)
        {
            return count > 1 && forXAct && rotateInstances ? 0 : count - 1;
        }

        private readonly Queue<int> ready;
        private readonly Stack<int> legacy;
        internal HostedVoicePool(int[] handles, bool rotate)
        {
            if (rotate)
            {
                ready = new Queue<int>(handles.Length);
                // Preserve the first allocation order of the stock source list.
                for (int i = handles.Length - 1; i >= 0; --i) ready.Enqueue(handles[i]);
            }
            else legacy = new Stack<int>(handles);
        }

        internal int Count => ready != null ? ready.Count : legacy.Count;
        internal int Take() => ready != null ? ready.Dequeue() : legacy.Pop();
        internal void Return(int source)
        {
            if (ready != null) ready.Enqueue(source);
            else legacy.Push(source);
        }
    }
}
