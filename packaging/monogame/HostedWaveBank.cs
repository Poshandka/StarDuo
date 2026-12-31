using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RTAudioProcessing
{
    // Never map the writable game file. A content update or Mod can replace or
    // truncate it while a voice is still reading an earlier version.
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
                if (!File.Exists(path))
                    return OpenSnapshot(input, Path.GetTempPath());

                using (var file = File.OpenRead(path))
                {
                    if (file.Length < MinimumBytes || input.Length != file.Length ||
                        (input.Name != file.Name && !SameContents(input, file)))
                        return null;

                    return View(file);
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException ||
                e is NotSupportedException || e is ArgumentException || e is System.Security.SecurityException ||
                e is DllNotFoundException || e is EntryPointNotFoundException)
            {
                return null;
            }
        }

        // The standalone install has no bundled XWB. Clone the descriptor the
        // reader actually opened, not its possibly superseded path. On a volume
        // without copy-on-write clones leave the original reader in charge.
        [DllImport("/usr/lib/libSystem.dylib", EntryPoint = "fclonefileat")]
        private static extern int CloneFile(SafeFileHandle input, int directory, string path, uint flags);

        internal static MemoryMappedViewAccessor OpenSnapshot(FileStream input, string directory)
        {
            if ((!OperatingSystem.IsIOS() && !OperatingSystem.IsMacOS()) ||
                input.GetType() != typeof(FileStream) || input.Length < MinimumBytes ||
                Path.GetFileName(Path.GetDirectoryName(input.Name)) != "XACT") return null;

            const int currentDirectory = -2; // Darwin AT_FDCWD for an absolute path
            const uint noOwnerCopy = 2;
            string path = Path.Combine(directory, Path.GetRandomFileName());
            if (CloneFile(input.SafeFileHandle, currentDirectory, path, noOwnerCopy) != 0) return null;
            bool linked = true;
            try
            {
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Delete))
                {
                    // No named cache and no writable handle survives publication.
                    File.Delete(path);
                    linked = false;
                    return file.Length == input.Length ? View(file) : null;
                }
            }
            finally
            {
                if (linked) File.Delete(path);
            }
        }

        private static MemoryMappedViewAccessor View(FileStream file)
        {
            // One bank-wide view. HostedWaveSlice and each voice keep it alive.
            using (var map = MemoryMappedFile.CreateFromFile(file, null, 0,
                MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: true))
                return map.CreateViewAccessor(0, file.Length, MemoryMappedFileAccess.Read);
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
