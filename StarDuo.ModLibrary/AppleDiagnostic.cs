using System.Globalization;
using System.Text.Json;

namespace StarDuo.ModLibrary;

// Opt-in, local summary. Never include the source path, raw exception messages,
// IDs, full backtraces, unrelated processes or arbitrary strings from the file.
public static class AppleDiagnostic
{
    public const int MaxBytes = 8 * 1024 * 1024;
    public static string Include(string report, Stream input)
    {
        string section = Summarize(input) + "\n请核对时间，所选记录可能来自另一次运行。\n\n";
        const string end = "〔报告达到长度上限，后续条目已省略〕\n";
        int room = 64 * 1024 - section.Length;
        if (report.Length > room)
        {
            int cut = report.LastIndexOf('\n', room - end.Length - 1);
            report = report[..(cut + 1)] + end;
        }
        return report.Insert(report.IndexOf('\n') + 1, section);
    }

    private static string Summarize(Stream input)
    {
        if (!input.CanSeek || input.Length is <= 0 or > MaxBytes) throw new InvalidDataException();
        byte[] bytes = new byte[(int)input.Length];
        for (int n = 0; n < bytes.Length;)
        {
            int count = input.Read(bytes, n, bytes.Length - n);
            if (count == 0) throw new InvalidDataException();
            n += count;
        }
        ReadOnlySpan<byte> data = bytes;
        if (data.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) data = data[3..];
        // Apple .ips files typically contain a one-line header and a second
        // JSON object. Some exports contain only the report.
        var reader = new Utf8JsonReader(data, new JsonReaderOptions { MaxDepth = 48 });
        using var first = JsonDocument.ParseValue(ref reader);
        var rest = data[(int)reader.BytesConsumed..];
        while (rest.Length > 0 && rest[0] is 9 or 10 or 13 or 32) rest = rest[1..];
        using var second = rest.IsEmpty ? null : JsonDocument.Parse(bytes.AsMemory(bytes.Length - rest.Length),
            new JsonDocumentOptions { MaxDepth = 48 });
        var header = first.RootElement;
        var body = second?.RootElement ?? header;
        if (header.ValueKind != JsonValueKind.Object || body.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException();

        var stamp = Text(body, "captureTime") ?? Text(body, "date") ?? Text(header, "timestamp");
        string time = DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture,
            DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal, out var date)
            ? date.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture) : "时间未知";
        string title = $"【所选系统日志 · StarDuo】{time}\n";
        if (Field(body, "processes") is { ValueKind: JsonValueKind.Array } processes)
        {
            bool found = false;
            foreach (var process in processes.EnumerateArray())
            {
                if (!OurProcess(Text(process, "name"))) continue;
                found = true;
                if (Text(process, "reason") is not { Length: > 0 } reason) continue;
                string message = reason switch
                {
                    "per-process-limit" => "超过进程内存上限",
                    "vm-pageshortage" => "系统可用内存页不足",
                    "highwater" => "超过高水位内存限制",
                    "vnode-limit" => "系统文件节点不足",
                    "fc-thrashing" => "文件缓存频繁换入换出",
                    "jettisoned" => "系统终止了此进程",
                    _ => "系统终止了此进程，具体原因未识别"
                };
                long? pages = Integer(process, "rpages"), size = Integer(Field(body, "memoryStatus"), "pageSize");
                if (pages is > 0 and <= int.MaxValue && size is 4096 or 16384 or 65536)
                    message += $" · 当时约 {pages * size / 1048576} MiB";
                return title + "JetsamEvent · " + message;
            }
            if (found) return title + "JetsamEvent 中列出了本应用，但未标明本应用被终止。";
            throw new InvalidDataException();
        }

        if (!OurProcess(Text(body, "procName") ?? Text(header, "app_name"))) throw new InvalidDataException();
        var exception = Field(body, "exception");
        var termination = Field(body, "termination");
        if (exception.ValueKind != JsonValueKind.Object && termination.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException();
        var labels = new List<string> { "应用崩溃报告" };
        if (Text(exception, "type") is "EXC_BAD_ACCESS" or "EXC_CRASH" or "EXC_BREAKPOINT" or
            "EXC_RESOURCE" or "EXC_GUARD" or "EXC_BAD_INSTRUCTION" or "EXC_ARITHMETIC" or "EXC_SOFTWARE")
            labels.Add(Text(exception, "type")!);
        if (Text(exception, "signal") is "SIGABRT" or "SIGSEGV" or "SIGKILL" or "SIGBUS" or "SIGILL" or "SIGTRAP")
            labels.Add(Text(exception, "signal")!);
        if (Text(termination, "namespace") is "SIGNAL" or "FRONTBOARD" or "RUNNINGBOARD" or "SPRINGBOARD" or "DYLD" or "CODESIGNING")
            labels.Add(Text(termination, "namespace")!);
        if (Integer(termination, "code") is long code) labels.Add($"终止码 {code}");
        if (Integer(body, "faultingThread") is >= 0 and <= 65535 and var thread) labels.Add($"线程 {thread}");
        return title + string.Join(" · ", labels);
    }

    private static bool OurProcess(string? name) => name is "PcCoreHost" or "StarDuo";
    private static JsonElement Field(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var field) ? field : default;
    private static string? Text(JsonElement element, string name) =>
        Field(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
    private static long? Integer(JsonElement element, string name) =>
        Field(element, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out long n) ? n : null;
}
