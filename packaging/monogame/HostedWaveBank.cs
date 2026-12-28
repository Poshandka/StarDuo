using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RTAudioProcessing
{
    // Only map the immutable copy inside the installed application. The writable
    // Game directory can be replaced or truncated while a track is playing.
    internal static class HostedWaveBank
    {
        internal const int MinimumBytes = 256 * 1024;

        internal static MemoryMappedViewAccessor TryOpen(Stream stream, string bundle)
        {
            var input = stream as FileStream;
            if (input == null || !input.CanRead || !input.CanSeek ||
                string.IsNullOrEmpty(bundle) ||
                Environment.GetEnvironmentVariable("STARDUO_XWB_COPY") == "1")
                return null;

            string name = Path.GetFileName(input.Name);
            if (name != "Wave Bank.xwb" && name != "Wave Bank(1.4).xwb")
                return null;

            try
            {
                string path = Path.Combine(bundle, "GameRuntime", "Content", "XACT", name);
                using (var file = File.OpenRead(path))
                {
                    if (file.Length < MinimumBytes || input.Length != file.Length ||
                        (input.Name != file.Name && !SameContents(input, file)))
                        return null;

                    // A read-only mapping lets the OS evict clean pages. Keep one
                    // view per bank, not one file descriptor per sound.
                    using (var map = MemoryMappedFile.CreateFromFile(file, null, 0,
                        MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: true))
                        return map.CreateViewAccessor(0, file.Length, MemoryMappedFileAccess.Read);
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException ||
                e is NotSupportedException || e is ArgumentException)
            {
                return null;
            }
        }

        private static bool SameContents(FileStream input, FileStream file)
        {
            // Use positional reads: the XACT parser must keep its cursor even
            // when a custom bank only differs in its last byte.
            var left = new byte[128 * 1024];
            var right = new byte[left.Length];
            long length = file.Length;
            for (long offset = 0; offset < length; offset += left.Length)
            {
                int count = (int)Math.Min(left.Length, length - offset);
                if (!ReadBlock(input.SafeFileHandle, left.AsSpan(0, count), offset) ||
                    !ReadBlock(file.SafeFileHandle, right.AsSpan(0, count), offset) ||
                    !left.AsSpan(0, count).SequenceEqual(right.AsSpan(0, count)))
                    return false;
            }
            return true;
        }

        private static bool ReadBlock(SafeFileHandle file, Span<byte> buffer, long offset)
        {
            while (!buffer.IsEmpty)
            {
                int read = RandomAccess.Read(file, buffer, offset);
                if (read == 0) return false;
                offset += read;
                buffer = buffer.Slice(read);
            }
            return true;
        }

        internal static bool Eligible(MemoryMappedViewAccessor view, long offset, int length,
            int channels, int rate, int alignment)
        {
            // Only complete stereo MS ADPCM blocks. Retain short effects in
            // memory to keep their first use off the audio refill path.
            return view != null && channels == 2 && rate > 0 && alignment >= 0 && alignment <= 255 &&
                length >= MinimumBytes && length % ((alignment + 22) * channels) == 0 &&
                offset >= 0 && offset <= view.Capacity - length;
        }
    }

    // The decoder reads two pointers: its tiny RTAP header and a range inside
    // the bank. Keep both alive until the sound and its last voice let go.
    internal sealed class HostedWaveSlice : SafeHandle
    {
        private readonly SafeMemoryMappedViewHandle bank;
        internal readonly IntPtr Data;

        internal unsafe HostedWaveSlice(MemoryMappedViewAccessor view, long offset, int size)
            : base(IntPtr.Zero, true)
        {
            if (offset < 0 || size <= 0 || offset > view.Capacity - size)
                throw new ArgumentOutOfRangeException(nameof(offset));

            var source = view.SafeMemoryMappedViewHandle;
            byte* start = null;
            source.AcquirePointer(ref start);
            try
            {
                bank = source;
                Data = (IntPtr)(start + view.PointerOffset + offset);
                SetHandle(Marshal.AllocHGlobal(RTAP.rtap_alloc_size_for_spring()));
            }
            catch
            {
                source.ReleasePointer();
                throw;
            }
        }

        public override bool IsInvalid => handle == IntPtr.Zero;

        protected override bool ReleaseHandle()
        {
            Marshal.FreeHGlobal(handle);
            bank.ReleasePointer();
            return true;
        }
    }
}
