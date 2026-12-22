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
    string[] SelectedIDs, ModLoadResult[] Mods);

/// <summary>Records real loader notifications and an unfinished-start marker.</summary>
public sealed class ModDiagnostics
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private readonly object gate = new(), ioGate = new();
    private readonly string root, lastFile, pendingFile, requestFile, failureFile;
    private ModLaunchRecord? current;
    private ModLaunchRecord? lastFailure;
    private int writeQueued;
    private bool recoveryRequested;
    private bool launchSuspended;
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

    public void Begin(IEnumerable<string> selectedIDs, bool safeMode)
    {
        if (PreviousIncomplete && Previous is { } previous) ArchiveFailure(previous);
        lock (ioGate)
        {
            launchSuspended = false;
            lock (gate)
                Volatile.Write(ref current, new(1, Guid.NewGuid().ToString("N"), DateTime.UtcNow, safeMode,
                    false, false, "preparing", "", "", selectedIDs.ToArray(), Array.Empty<ModLoadResult>()));
            Persist();
        }
        CancelRecoveryRequest(); // Consume the user's one-launch request only after recording this attempt.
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
            if (current is not { } record) return;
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
            try { AtomicWrite(failureFile, JsonSerializer.Serialize(record, Json)); }
            catch (Exception failure) { PersistenceError = failure.Message; }
        }
    }

    public string FailureSummary()
    {
        if (LastFailure is not { } record) return "";
        string result = record.Error.Length > 0 ? record.Error : "上次启动中断，具体原因未确认。";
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
            if (current is not { } record) return;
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
            if (current is not { } record) return;
            Volatile.Write(ref current, record with { Healthy = false, Phase = "failed", Error = failure.ToString() });
        }
        Persist();
        if (Current is { } failed) ArchiveFailure(failed);
    }

    public void RequestRecovery()
    {
        lock (ioGate) AtomicWrite(requestFile, "{\"withoutUserMods\":true}");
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
            try
            {
                string json = JsonSerializer.Serialize(record, Json);
                AtomicWrite(lastFile, json);
                if (!record.Healthy && !launchSuspended) AtomicWrite(pendingFile, json);
                else if (File.Exists(pendingFile)) File.Delete(pendingFile);
                PersistenceError = null;
            }
            catch (Exception failure) { PersistenceError = failure.Message; }
        }
    }

    private static void AtomicWrite(string path, string text)
    {
        string temporary = path + ".writing";
        File.WriteAllText(temporary, text);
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
