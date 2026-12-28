// Exercise the patched reader and real RTAP decoder without starting OpenAL.
// The host only supplies the XACT source, bundle location and constructor sinks.
using System.IO.MemoryMappedFiles;
using RTAudioProcessing;

namespace MonoGame.Framework.Utilities { }

namespace Foundation
{
    static class NSBundle
    {
        public static class MainBundle { public static string BundlePath; }
    }
}

namespace Microsoft.Xna.Framework.Audio
{
    public class AudioEngine
    {
        internal Dictionary<string, WaveBank> Wavebanks = new();
        internal static Stream OpenStream(string name, bool _) => File.OpenRead(name);
    }

    public class SoundEffectInstance { }

    static class EventHelpers
    {
        internal static void Raise(object o, EventHandler<EventArgs> e, EventArgs a) => e?.Invoke(o, a);
    }

    public partial class WaveBank
    {
        internal int Count => _sounds.Length;
        private SoundEffectInstance PlatformCreateStream(StreamInfo info) => throw new NotSupportedException();
    }

    public sealed class SoundEffect : IDisposable
    {
        internal readonly RtapSpring Spring;
        internal readonly int Bytes;

        internal SoundEffect(MiniFormatTag codec, byte[] data, int channels, int rate, int alignment, int start, int loop)
        {
            Bytes = data.Length;
            if (codec == MiniFormatTag.Adpcm && channels == 2)
                Spring = new RtapSpring(data, RtapFormat.StereoMSAdpcm, rate, (alignment + 22) * channels);
        }

        internal SoundEffect(MemoryMappedViewAccessor view, long offset, int length, int rate, int block)
        {
            Bytes = length;
            Spring = new RtapSpring(view, offset, length, rate, block);
        }

        public void Dispose() => Spring?.Dispose();
        internal SoundEffectInstance GetPooledInstance(bool _) => throw new NotSupportedException();
    }
}
