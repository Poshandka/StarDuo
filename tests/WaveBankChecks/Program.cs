using Microsoft.Xna.Framework.Audio;
using RTAudioProcessing;

static void Check(bool ok, string message)
{
    if (!ok) throw new InvalidOperationException(message);
}

static unsafe void Compare(RtapRiver first, RtapRiver second, int length)
{
    var left = new byte[8192];
    var right = new byte[left.Length];
    foreach (int start in new[] { 0, 8192, length - left.Length, 0 })
    {
        Array.Fill(left, (byte)0xac);
        Array.Fill(right, (byte)0xce);
        fixed (byte* a = left, b = right)
        {
            first.ReadInto((IntPtr)a, start, left.Length);
            second.ReadInto((IntPtr)b, start, right.Length);
        }
        Check(left.AsSpan().SequenceEqual(right), "RTAP output changed");
    }
}

static void Synthetic(string bundle)
{
    string name = "Wave Bank.xwb";
    string original = Path.Combine(bundle, "GameRuntime", "Content", "XACT", name);
    string live = Path.Combine(bundle, name);
    Directory.CreateDirectory(Path.GetDirectoryName(original));
    const int block = 140, offset = 37, size = block * 2048;
    byte[] bytes = new byte[offset + size];
    for (int i = offset; i < bytes.Length; i += block)
    {
        bytes[i + 2] = bytes[i + 4] = 16;
        bytes[i + 6] = (byte)i;
    }
    File.WriteAllBytes(live, bytes);
    Check(HostedWaveBank.TryOpen(new MemoryStream(bytes), bundle) == null, "non-file stream");
    using (var input = File.OpenRead(live))
    {
        input.Position = 15;
        Check(HostedWaveBank.TryOpen(input, bundle) == null, "missing bundle");
        File.WriteAllBytes(original, bytes[..^1]);
        Check(HostedWaveBank.TryOpen(input, bundle) == null, "different lengths");
        bytes[^1] ^= 1;
        File.WriteAllBytes(original, bytes);
        Check(HostedWaveBank.TryOpen(input, bundle) == null && input.Position == 15, "last-byte change");
        bytes[^1] ^= 1;
        File.WriteAllBytes(original, bytes);
        Environment.SetEnvironmentVariable("STARDUO_XWB_COPY", "1");
        Check(HostedWaveBank.TryOpen(input, bundle) == null, "copy override");
        Environment.SetEnvironmentVariable("STARDUO_XWB_COPY", null);
    }

    RtapSpring mapped;
    using (var input = File.OpenRead(live))
    using (var view = HostedWaveBank.TryOpen(input, bundle))
    {
        bool Can(long start = offset, int count = size, int channels = 2, int rate = 44100, int align = 48)
            => HostedWaveBank.Eligible(view, start, count, channels, rate, align);
        Check(input.Position == 0 && Can(), "byte-identical copy");
        Check(!Can(-1) && !Can(offset + 1) && !Can(long.MaxValue), "outside view");
        Check(!Can(count: block) && !Can(count: size - 1) && !Can(channels: 1), "short, partial or mono");
        Check(!Can(rate: 0) && !Can(align: -22), "invalid format");
        mapped = new RtapSpring(view, offset, size, 44100, block);
    }
    // Replacing the writable file must not damage playback.
    File.WriteAllBytes(live, []);
    using var old = new RtapSpring(bytes[offset..], RtapFormat.StereoMSAdpcm, 44100, block);
    using var reference = new RtapRiver();
    using var voice1 = new RtapRiver();
    using var voice2 = new RtapRiver();
    reference.SetSpring(old);
    voice1.SetSpring(mapped);
    voice1.SetSpring(mapped);
    voice2.SetSpring(mapped);
    mapped.Dispose();
    mapped.Dispose();
    Check(!mapped.Mapped.IsClosed, "voice lost its reference");
    Compare(reference, voice1, old.Length);
    voice1.SetSpring(null);
    Check(!mapped.Mapped.IsClosed, "second voice lost its reference");
    Compare(reference, voice2, old.Length);
    voice2.SetSpring(old);
    Check(mapped.Mapped.IsClosed, "last voice did not release mapping");
    Compare(reference, voice2, old.Length);

    using var file = File.OpenRead(original);
    using var secondView = HostedWaveBank.TryOpen(file, bundle);
    var final = new RtapSpring(secondView, offset, size, 44100, block);
    voice1.SetSpring(final);
    final.Dispose();
    voice1.Dispose();
    voice1.Dispose();
    Check(final.Mapped.IsClosed, "disposed voice leaked a reference");
}

static void Snapshot(string tmp)
{
    string dir = Path.Combine(tmp, "可写资源", "XACT");
    Directory.CreateDirectory(dir);
    string path = Path.Combine(dir, "Wave Bank.xwb");
    string old = path + ".before";
    string scratch = Directory.CreateDirectory(Path.Combine(tmp, "暂存")).FullName;
    string absent = Path.Combine(tmp, "standalone");
    var data = new byte[HostedWaveBank.MinimumBytes + 23];
    new Random(83).NextBytes(data);
    File.WriteAllBytes(path, data);
    using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    input.Position = 73;
    Check(HostedWaveBank.OpenSnapshot(input, Path.Combine(scratch, "missing")) == null, "failed clone");
    Environment.SetEnvironmentVariable("STARDUO_XWB_COPY", "1");
    try { Check(HostedWaveBank.TryOpen(input, absent) == null, "opt out of standalone mapping"); }
    finally { Environment.SetEnvironmentVariable("STARDUO_XWB_COPY", null); }
    File.Move(path, old);
    File.WriteAllBytes(path, new byte[data.Length]);
    using var view = HostedWaveBank.OpenSnapshot(input, scratch);
    if (view == null)
    {
        Console.WriteLine("No Darwin clone support on the test volume; snapshot comparison skipped.");
        return;
    }
    Check(!Directory.EnumerateFileSystemEntries(scratch).Any(), "clone left a named file");
    using var other = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    using var second = HostedWaveBank.TryOpen(other, absent);
    Check(second != null && input.Position == 73 && other.Position == 0, "standalone cursor");
    File.WriteAllBytes(old, []);
    File.WriteAllBytes(path, []);
    var actual = new byte[data.Length];
    view.ReadArray(0, actual, 0, actual.Length);
    Check(actual.SequenceEqual(data), "descriptor snapshot changed after rename or truncation");
    second.ReadArray(0, actual, 0, actual.Length);
    Check(actual.All(x => x == 0), "replacement bank mixed with earlier version");
    using var tiny = File.OpenRead(path);
    Check(HostedWaveBank.TryOpen(tiny, absent) == null, "short file");
    Console.WriteLine("Private snapshots, rename, truncation and unlinked lifetime passed.");
}

static unsafe void CheckBank(string bundle, string name, string installed)
{
    Foundation.NSBundle.MainBundle.BundlePath = installed;
    var path = Path.Combine(bundle, "GameRuntime", "Content", "XACT", name);
    int mapped = 0;
    long bytes = 0;
    using var bank = new WaveBank(new AudioEngine(), path);
    Environment.SetEnvironmentVariable("STARDUO_XWB_COPY", "1");
    using var copy = new WaveBank(new AudioEngine(), path);
    Environment.SetEnvironmentVariable("STARDUO_XWB_COPY", null);
    Check(bank.Count == copy.Count && bank.IsPrepared, "bank layout");
    for (int i = 0; i < bank.Count; i++)
    {
        var actual = bank.GetSoundEffect(i);
        var expected = copy.GetSoundEffect(i);
        Check(actual.Bytes == expected.Bytes && expected.Spring?.Mapped == null, "copy baseline");
        var a = actual.Spring;
        if (a?.Mapped == null) continue;
        var b = expected.Spring;
        Check(a.Length == b.Length && a.Duration == b.Duration && a.SampleRate == b.SampleRate &&
              a.Format == b.Format, "sound metadata");
        Check(new ReadOnlySpan<byte>((void*)a.DataPtr, actual.Bytes)
            .SequenceEqual(new ReadOnlySpan<byte>((void*)b.DataPtr, expected.Bytes)), "compressed data");
        using var first = new RtapRiver();
        using var second = new RtapRiver();
        first.SetSpring(a);
        second.SetSpring(b);
        Compare(first, second, a.Length);
        mapped++;
        bytes += actual.Bytes;
    }
    Check(mapped > 0, "no actual mapped samples tested");
    Console.WriteLine($"{name} passed, {mapped}/{bank.Count} mapped, {bytes} bytes");
}

var tmp = Directory.CreateTempSubdirectory("starduo-audio-");
try
{
    Snapshot(tmp.FullName);
    Synthetic(tmp.FullName);
    Console.WriteLine("Fallback, bounds, lifetime, replacement and decoder checks passed.");
    if (args.Length == 1)
        foreach (var name in new[] { "Wave Bank.xwb", "Wave Bank(1.4).xwb" })
        {
            CheckBank(args[0], name, args[0]);
            if (OperatingSystem.IsMacOS())
                CheckBank(args[0], name, Path.Combine(tmp.FullName, "standalone"));
        }
}
finally
{
    tmp.Delete(true);
}
