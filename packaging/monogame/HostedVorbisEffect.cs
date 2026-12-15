using System;
using System.IO;
using NVorbis;

namespace Microsoft.Xna.Framework.Audio
{
    // Short Ogg effects from Data/AudioChanges use SoundEffect.FromStream.
    // Streaming music has a separate decoder and refill thread.
    internal static class HostedVorbisEffect
    {
        internal static bool IsOgg(Stream stream)
        {
            if (!stream.CanSeek) return false;
            long position = stream.Position;
            try
            {
                return stream.ReadByte() == 'O' && stream.ReadByte() == 'g' &&
                    stream.ReadByte() == 'g' && stream.ReadByte() == 'S';
            }
            finally { stream.Position = position; }
        }

        internal static SoundEffect Load(Stream stream)
        {
            using (var reader = new VorbisReader(stream, false))
            using (var pcm = new MemoryStream())
            {
                int channels = reader.Channels;
                int rate = reader.SampleRate;
                if ((channels != 1 && channels != 2) || rate < 8000 || rate > 48000)
                    throw new InvalidDataException("Ogg effect must be mono or stereo at 8–48 kHz.");
                // Bound decoded data, including streams with an inaccurate granule count.
                const int MaxBytes = 32 * 1024 * 1024;
                float[] samples = new float[4096];
                int count;
                while ((count = reader.ReadSamples(samples, 0, samples.Length)) > 0)
                {
                    if (pcm.Length + 2L * count > MaxBytes)
                        throw new InvalidDataException("Ogg effect exceeds the in-memory sound limit.");
                    for (int i = 0; i < count; i++)
                    {
                        int value = (int)Math.Clamp(samples[i] * 32768f, -32768f, 32767f);
                        pcm.WriteByte((byte)value);
                        pcm.WriteByte((byte)(value >> 8));
                    }
                }
                if (pcm.Length == 0 || pcm.Length % (2 * channels) != 0)
                    throw new InvalidDataException("Ogg effect has no complete PCM frames.");
                return new SoundEffect(pcm.GetBuffer(), 0, (int)pcm.Length, rate, (AudioChannels)channels, 0, 0);
            }
        }
    }
}
