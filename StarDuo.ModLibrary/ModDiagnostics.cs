using System.Buffers;
using System.Text.Json;

namespace StarDuo.ModLibrary;

public sealed record ModLoadResult(string UniqueID, string State, string Reason, string Details,
    string Version = "", string LastError = "")
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? AvailableVersion { get; init; }
}
public sealed record ModLaunchRecord(int Format, string RunID, DateTime StartedUtc, bool SafeMode,
    bool Healthy, bool ModsReady, string Phase, string CurrentMod, string Error,
    string[] SelectedIDs, ModLoadResult[] Mods)
{
    // Optional so snapshots written before this field was added still work.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool StartupMemoryWarning { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LaunchEnvironment? EnvironmentInfo { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LaunchSample[]? Samples { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LaunchWork? ActiveWork { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LaunchWork? SlowestWork { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LaunchStall? Stall { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public long? MinimumHeadroomMiB { get; init; }
}

/// <summary>Records real loader notifications and an unfinished-start marker.</summary>
public sealed partial class ModDiagnostics
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private readonly object gate = new(), ioGate = new();
    private readonly string root, lastFile, pendingFile, requestFile, failureFile;
    private ModLaunchRecord? current;
    private ModLaunchRecord? lastFailure;
    private int writeQueued;
    private bool recoveryRequested;
    private bool launchSuspended;
    // Shared only under ioGate while the loader emits successive snapshots.
    private ArrayBufferWriter<byte>? startupBuffer;
    public ModLaunchRecord? Previous { get; }
    public bool PreviousIncomplete { get; }
    public string? ReadError { get; }
    public string? PersistenceError { get; private set; }
    public ModLaunchRecord? Current => Volatile.Read(ref current);
    public ModLaunchRecord? LastFailure => Volatile.Read(ref lastFailure);
    public bool RecoveryRequested => Volatile.Read(ref recoveryRequested);

    public ModDiagnostics(string root)
    {
        this.root = Path.GetFullPath(root);
        lastFile = Path.Combine(this.root, "last.json");
        pendingFile = Path.Combine(this.root, "pending.json");
        requestFile = Path.Combine(this.root, "recovery-request.json");
        failureFile = Path.Combine(this.root, "last-failure.json");
        Directory.CreateDirectory(this.root);
        recoveryRequested = File.Exists(requestFile);
        PreviousIncomplete = File.Exists(pendingFile);
        try
        {
            string source = PreviousIncomplete ? pendingFile : lastFile;
            if (File.Exists(source))
            {
                Previous = ReadRecord(source);
            }
        }
        catch (Exception failure) { ReadError = failure.Message; }
        try
        {
            if (File.Exists(failureFile))
                lastFailure = ReadRecord(failureFile);
        }
        catch (Exception failure) { ReadError ??= failure.Message; }
    }

    public void Begin(IEnumerable<string> selectedIDs, bool safeMode, LaunchEnvironment? environment = null)
    {
        if (PreviousIncomplete && Previous is { } previous) ArchiveFailure(previous);
        lock (ioGate)
        {
            launchSuspended = false;
            lock (gate)
                Volatile.Write(ref current, new(1, Guid.NewGuid().ToString("N"), DateTime.UtcNow, safeMode,
                    false, false, "preparing", "", "", selectedIDs.ToArray(), Array.Empty<ModLoadResult>()) { EnvironmentInfo = environment });
            Persist();
        }
        CancelRecoveryRequest(); // Consume the user's one-launch request only after recording this attempt.
    }

    // Publish the complete exclusion list in one write before SMAPI starts scanning.
    public void RecordStartupSkips(ModLoadResult[] skipped)
    {
        if (skipped.Length == 0) return;
        lock (gate)
        {
            if (current is not { Phase: "preparing", SafeMode: false, Mods.Length: 0 } record) return;
            Volatile.Write(ref current, record with { Mods = skipped.ToArray() });
        }
        Persist();
    }

    public void SetLaunchSuspended(bool suspended)
    {
        // Keep queued Mod writes from restoring the unfinished-launch marker.
        lock (ioGate)
        {
            if (launchSuspended == suspended) return;
            launchSuspended = suspended;
            Persist();
        }
    }

    public void Notify(string id, string state, string reason, string details)
    {
        lock (gate)
        {
            if (current is not { Phase: not "failed" } record) return;
            // Exit can race pending loader callbacks. A fatal record is terminal
            // until Begin starts another run. Keep its original phase and cause.
            if (state == "update-available")
            {
                // SMAPI checks in the background. An update is metadata, never a
                // load transition, a recovery candidate or a reason to hide errors.
                int index = Array.FindIndex(record.Mods, m => m.UniqueID.Equals(id, StringComparison.OrdinalIgnoreCase));
                if (index < 0 || record.Mods[index].Version != reason || details.Length > 48 ||
                    ModCatalogEntry.Release(reason) is not { } currentVersion ||
                    ModCatalogEntry.Release(details) is not { } suggested || suggested <= currentVersion)
                    return;
                var mods = (ModLoadResult[])record.Mods.Clone();
                mods[index] = mods[index] with { AvailableVersion = details };
                Volatile.Write(ref current, record with { Mods = mods });
            }
            else if (id.Length == 0 && state == "ready")
                Volatile.Write(ref current, record with { ModsReady = true, Phase = "waiting-for-title", CurrentMod = "" });
            else
            {
                var before = record.Mods.FirstOrDefault(mod => mod.UniqueID.Equals(id, StringComparison.OrdinalIgnoreCase));
                var result = state == "found"
                    ? new ModLoadResult(id, state, "", "", reason)
                    : new ModLoadResult(id, state, reason, details, before?.Version ?? "", before?.LastError ?? "") { AvailableVersion = before?.AvailableVersion };
                // A successful API lookup must not hide an earlier Entry failure.
                if (before?.State == "entry-failed" && state is "loaded" or "api-failed") return;
                var mods = record.Mods.Where(mod => !mod.UniqueID.Equals(id, StringComparison.OrdinalIgnoreCase)).Append(result).ToArray();
                string active = state == "initializing" ? id : record.CurrentMod == id ? "" : record.CurrentMod;
                Volatile.Write(ref current, record with { Mods = mods, CurrentMod = active, Phase = "loading-mods" });
            }
        }
        // Discovery can announce the whole catalog in one frame. The entry,
        // failure and completion boundaries still synchronously publish the
        // latest record, including all preceding discovery notifications.
        if (state is "found" or "assembly-loaded" or "content-pack" or "update-available") QueueWrite();
        else Persist();
    }

    private void ArchiveFailure(ModLaunchRecord record)
    {
        Volatile.Write(ref lastFailure, record);
        lock (ioGate)
        {
            try { AtomicWrite(failureFile, JsonSerializer.SerializeToUtf8Bytes(record, Json)); }
            catch (Exception failure) { PersistenceError = failure.Message; }
        }
    }

    public void NoteStartupMemoryWarning()
    {
        lock (gate)
        {
            if (current is not { Healthy: false, StartupMemoryWarning: false, Phase: not "failed" } record) return;
            Volatile.Write(ref current, record with { StartupMemoryWarning = true });
        }
        // Never block the memory warning callback on file IO.
        QueueWrite();
    }

    public static string InterruptedSummary(ModLaunchRecord? record)
    {
        const string unknown = "上次启动中断，原因未确认。";
        if (record is null || record.Healthy) return unknown;
        string stage = record.Phase switch
        {
            "preparing" => "正在准备游戏和模组",
            "loading-mods" when record.CurrentMod.Length > 0 => "正在初始化模组",
            "loading-mods" => "正在加载模组",
            "waiting-for-title" when record.ModsReady => "正在等待游戏画面",
            _ => ""
        };
        string text = stage.Length == 0 ? unknown : $"上次中断时{stage}，原因未确认。";
        if (record.SafeMode)
            text += "\n当时为恢复启动，未加载用户模组。";
        else if (record.SelectedIDs.Length > 0)
        {
            int code = 0, packs = 0, errors = 0;
            foreach (var mod in record.Mods)
            {
                switch (mod.State)
                {
                    case "loaded": code++; break;
                    case "content-pack": packs++; break;
                    case "failed": case "entry-failed": case "api-failed": errors++; break;
                }
            }
            text += $"\n勾选 {record.SelectedIDs.Length} 项，已加载 {code} 个模组，已注册 {packs} 个内容包。";
            if (errors > 0) text += $"\n{errors} 项加载或初始化报错，详情见下方。";
        }
        if (record.StartupMemoryWarning)
            text += "\n启动时收到系统内存警告。";
        return text;
    }

    public string FailureSummary()
    {
        if (LastFailure is not { } record) return "";
        string result = record.Error.Length > 0 ? record.Error : InterruptedSummary(record);
        if (record.CurrentMod.Length > 0)
        {
            result += "\n最后正在初始化：" + record.CurrentMod + "（不能单独认定是原因）";
            var mod = record.Mods.FirstOrDefault(value => value.UniqueID == record.CurrentMod);
            if (mod?.LastError is { Length: > 0 } message) result += "\n最后错误记录：\n" + message;
        }
        return result;
    }

    public void LogError(string id, string level, string message)
    {
        if (level is not ("Error" or "Critical") || id is "SMAPI" or "game") return;
        bool healthy;
        lock (gate)
        {
            if (current is not { Phase: not "failed" } record) return;
            var before = record.Mods.FirstOrDefault(mod => mod.UniqueID.Equals(id, StringComparison.OrdinalIgnoreCase))
                ?? new ModLoadResult(id, "observed", "", "");
            if (before.LastError == message) return;
            var result = before with { LastError = message };
            Volatile.Write(ref current, record with { Mods = record.Mods
                .Where(mod => !mod.UniqueID.Equals(id, StringComparison.OrdinalIgnoreCase)).Append(result).ToArray() });
            healthy = record.Healthy;
        }
        if (!healthy) Persist();
        else QueueWrite(); // Normal game updates never wait for diagnostic file I/O.
    }

    public void MarkHealthy()
    {
        lock (gate)
        {
            if (current is not { ModsReady: true, Healthy: false, Phase: not "failed" } record) return;
            Volatile.Write(ref current, record with { Healthy = true, Phase = "ready", CurrentMod = "" });
        }
        Persist();
    }

    public void Fail(Exception failure)
    {
        while (failure is System.Reflection.TargetInvocationException { InnerException: { } inner }) failure = inner;
        lock (gate)
        {
            if (current is not { Phase: not "failed" } record) return;
            Volatile.Write(ref current, record with { Healthy = false, Phase = "failed", Error = failure.ToString() });
        }
        Persist();
        if (Current is { } failed) ArchiveFailure(failed);
    }

    public void RequestRecovery()
    {
        lock (ioGate) AtomicWrite(requestFile, System.Text.Encoding.UTF8.GetBytes("{\"withoutUserMods\":true}"));
        Volatile.Write(ref recoveryRequested, true);
    }

    public void CancelRecoveryRequest()
    {
        lock (ioGate) { if (File.Exists(requestFile)) File.Delete(requestFile); }
        Volatile.Write(ref recoveryRequested, false);
    }

    private void QueueWrite()
    {
        if (Interlocked.Exchange(ref writeQueued, 1) != 0) return;
        _ = Task.Run(() =>
        {
            ModLaunchRecord? written;
            do { written = Current; Persist(); }
            while (!ReferenceEquals(written, Current));
            Interlocked.Exchange(ref writeQueued, 0);
            if (!ReferenceEquals(written, Current)) QueueWrite();
        });
    }

    private void Persist()
    {
        lock (ioGate)
        {
            if (Current is not { } record) return;
            var buffer = startupBuffer;
            try
            {
                // Both files must describe the same checkpoint. Avoid a new full-size
                // UTF-8 array for every discovery, Entry and launch callback.
                buffer ??= new ArrayBufferWriter<byte>(4096);
                using (var writer = new Utf8JsonWriter(buffer))
                    JsonSerializer.Serialize(writer, record, Json);
                AtomicWrite(lastFile, buffer.WrittenSpan);
                if (!record.Healthy && !launchSuspended) AtomicWrite(pendingFile, buffer.WrittenSpan);
                else if (File.Exists(pendingFile)) File.Delete(pendingFile);
                PersistenceError = null;
            }
            catch (Exception failure) { PersistenceError = failure.Message; }
            finally
            {
                startupBuffer = null;
                if (buffer is { Capacity: <= 65536 } && !record.Healthy && !launchSuspended && record.Phase != "failed")
                {
                    buffer.Clear();
                    startupBuffer = buffer;
                }
            }
        }
    }

    private static void AtomicWrite(string path, ReadOnlySpan<byte> data)
    {
        string temporary = path + ".writing";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.Read, bufferSize: 1))
            stream.Write(data);
        File.Move(temporary, path, overwrite: true);
    }

    private static ModLaunchRecord ReadRecord(string path)
    {
        var record = JsonSerializer.Deserialize<ModLaunchRecord>(File.ReadAllText(path), Json);
        if (record is not { Format: 1 } || string.IsNullOrEmpty(record.RunID) || record.Phase is null
            || record.CurrentMod is null || record.Error is null || record.SelectedIDs is null || record.Mods is null
            || record.Mods.Any(mod => mod is null || mod.UniqueID is null || mod.State is null || mod.Reason is null
                || mod.Details is null || mod.LastError is null || mod.Version is null))
            throw new InvalidDataException("模组诊断记录不完整，或格式不受支持。");
        return record;
    }
}
