using System.Security.Cryptography;
using System.Text.Json;

namespace StarDuo.ModLibrary;

public sealed partial class ModLibrary
{
    // An interrupted launch, a log message or a missing prerequisite alone
    // cannot identify a failing package. Never infer one from CurrentMod.
    public static ModPackage? RecoveryCandidate(ModLaunchRecord? launch, IEnumerable<ModState> states)
    {
        if (launch is null || launch.SafeMode) return null;
        var failures = launch.Mods.Where(m => m.State is "entry-failed" or "api-failed"
            || m.State == "failed" && m.Reason is not ("MissingDependencies" or "Duplicate")).Take(2).ToArray();
        if (failures.Length != 1 || string.IsNullOrEmpty(failures[0].Version)) return null;
        var match = failures[0];
        // Old launches may still report a rejected loader. It is already excluded
        // from activation, so a persistent disable would not help isolate a crash.
        if (match.Reason == "Incompatible" && BlockedTmxl(match.UniqueID, match.Version)) return null;
        bool Matches(string id) => StringComparer.OrdinalIgnoreCase.Equals(id, match.UniqueID);
        if (launch.SelectedIDs.Count(Matches) != 1 || launch.Mods.Count(m => Matches(m.UniqueID)) != 1) return null;
        var installed = states.Select(s => s.Package).Where(p => Matches(p.UniqueID)).ToArray();
        return installed.Length == 1 && installed[0] is { Enabled: true, PendingDelete: false } p
            && p.Version == match.Version ? p : null;
    }

    // The receipt only describes a possible reversal. It never changes launch behavior.
    private sealed record RecoveryReceipt(string Selection, string[] DisabledKeys);
    private string RecoveryPath => Path.Combine(root, "recovery-undo.json");
    private static string SelectionFingerprint(IEnumerable<ModPackage> selection) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(selection
            .OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => new { p.Key, p.UniqueID, p.Version, p.Enabled, p.PendingDelete }))));

    public void DisableForRecovery(string id, IReadOnlyList<ModPackage> preview)
    {
        lock (transaction)
        {
            var affected = PreviewDisable(id);
            if (affected.Length == 0 || !affected.SequenceEqual(preview))
                throw new InvalidOperationException("勾选已变化，请重新确认要停用的 Mod。");
            var disabled = affected.Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
            var receipt = new RecoveryReceipt(SelectionFingerprint(entries.Select(p =>
                disabled.Contains(p.Key) ? p with { Enabled = false } : p)), disabled.ToArray());
            // Write ahead. If applying the selection fails, the fingerprint will not match.
            File.WriteAllText(RecoveryPath + ".writing", JsonSerializer.Serialize(receipt));
            File.Move(RecoveryPath + ".writing", RecoveryPath, overwrite: true);
            DisableConfirmed(id, preview);
        }
    }

    public ModPackage[] PreviewRecoveryUndo()
    {
        lock (transaction)
        {
            try
            {
                if (!File.Exists(RecoveryPath)) return Array.Empty<ModPackage>();
                var receipt = JsonSerializer.Deserialize<RecoveryReceipt>(File.ReadAllText(RecoveryPath));
                if (receipt?.DisabledKeys is not { Length: > 0 } || receipt.Selection != SelectionFingerprint(entries))
                    return Array.Empty<ModPackage>();
                var keys = receipt.DisabledKeys.ToHashSet(StringComparer.Ordinal);
                var result = entries.Where(p => !p.Enabled && !p.PendingDelete && keys.Contains(p.Key)).ToArray();
                if (result.Length == receipt.DisabledKeys.Length) return result;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
            return Array.Empty<ModPackage>();
        }
    }

    public void UndoRecovery(IReadOnlyList<ModPackage> preview)
    {
        lock (transaction)
        {
            var affected = PreviewRecoveryUndo();
            if (affected.Length == 0 || !affected.SequenceEqual(preview))
                throw new InvalidOperationException("模组或勾选已变化，未恢复。请在模组管理中核对。");
            var keys = affected.Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
            var expected = entries.Select(p => keys.Contains(p.Key) ? p with { Enabled = true } : p).ToList();
            // BuildSelection can install an absent bundled prerequisite. Do not
            // perform that side effect or change an unrelated selection on undo.
            var enabled = expected.Where(p => p.Enabled && !p.PendingDelete)
                .ToDictionary(p => p.UniqueID, StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pending = new Stack<ModPackage>(affected);
            while (pending.TryPop(out var package))
            {
                if (!seen.Add(package.UniqueID)) continue;
                foreach (var id in ModDiagnosticView.RequiredIDs(package))
                {
                    if (!enabled.TryGetValue(id, out var prerequisite))
                        throw new InvalidOperationException("请先在模组管理中核对所需的依赖：" + id);
                    pending.Push(prerequisite);
                }
            }
            if (!BuildSelection(true, affected.Select(p => p.UniqueID).ToArray(), entries).SequenceEqual(expected))
                throw new InvalidOperationException("无法只恢复原勾选。请在模组管理中核对依赖和冲突。");
            Save(expected);
            try { File.Delete(RecoveryPath); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
