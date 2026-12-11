using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Sinh.Core;

public sealed record HistoryEntry(Guid Id, Guid PairId, string OriginalPath, string ArchivePath, Entry Version, DateTimeOffset CreatedAt, string? RootIdentity = null, bool SafetyCopy = false, Guid? RunId = null);

public sealed record HistoryCapacity(long UsedBytes, long LimitBytes, long IncomingBytes = 0)
{
    public bool NearLimit => (decimal)UsedBytes + IncomingBytes >= LimitBytes * .85m;
    public bool WouldExceed => IncomingBytes > 0 && IncomingBytes > LimitBytes - (decimal)UsedBytes;
}

public sealed class HistoryStore(string dataDirectory)
{
    public string Root { get; } = Path.Combine(Path.GetFullPath(dataDirectory), "history");
    private readonly List<string> warnings = [];
    public IReadOnlyList<string> Warnings => warnings.AsReadOnly();

    public HistoryCapacity GetCapacity(long limitBytes, CancellationToken token = default) =>
        new(MeasureUsage(token), limitBytes);

    internal HistoryCapacity PrepareCapacity(long limitBytes, long incomingBytes, CancellationToken token) =>
        new(MeasureUsage(token), limitBytes, incomingBytes);

    private long MeasureUsage(CancellationToken token)
    {
        PathRules.RejectLinks(Root);
        if (!Directory.Exists(Root)) return 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        long used = 0;
        foreach (var file in new DirectoryInfo(Root).EnumerateFiles("*.data", options))
        {
            token.ThrowIfCancellationRequested();
            try { used += file.Length; }
            catch (FileNotFoundException) { } // Another pair may have removed this archive since enumeration.
        }
        return used;
    }

    internal async Task PruneExpiredAsync(int days, CancellationToken token)
    {
        if (days <= 0) return;
        PathRules.RejectLinks(Root);
        if (!Directory.Exists(Root)) return;
        var threshold = DateTimeOffset.UtcNow.AddDays(-Math.Min(days, 3650));
        var state = new StateStore(dataDirectory);
        var journal = Path.Combine(state.DirectoryPath, "journal");
        var active = Path.Combine(journal, "active");
        PathRules.RejectLinks(active);
        foreach (var folder in Directory.EnumerateDirectories(Root))
        {
            token.ThrowIfCancellationRequested();
            if (!Guid.TryParseExact(Path.GetFileName(folder), "N", out var pairId)) continue;
            try
            {
                PathRules.RejectLinks(folder);
                await using var lease = state.OpenPairLease(pairId);
                await foreach (var entry in ReadEntriesAsync(pairId, null, token).ConfigureAwait(false))
                {
                    if (entry.SafetyCopy || entry.CreatedAt == default || entry.CreatedAt >= threshold) continue;
                    if (entry.RunId is { } runId)
                    {
                        var name = runId.ToString("N") + ".json";
                        if (JournalExists(active, name) || JournalExists(journal, name)) continue;
                    }
                    DeleteArchive(entry, token);
                }
            }
            // A busy pair or an inaccessible archive is left intact. It still counts against the limit.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static bool JournalExists(string folder, string name)
    {
        try
        {
            File.GetAttributes(Path.Combine(folder, name));
            return true;
        }
        catch (DirectoryNotFoundException) { return false; }
        catch (FileNotFoundException)
        {
            // Recovery can quarantine an unreadable journal. Its run may still need these versions.
            return Directory.EnumerateFiles(folder, name + ".corrupt-*").Any();
        }
    }

    private void Validate(HistoryEntry entry)
    {
        var expected = Path.Combine(Root, entry.PairId.ToString("N"), entry.Id.ToString("N") + ".data");
        if (entry.Id == Guid.Empty || entry.PairId == Guid.Empty || entry.Version == null || entry.Version.Directory || !string.Equals(expected, Path.GetFullPath(entry.ArchivePath), StringComparison.Ordinal)) throw new IOException("Недопустимая запись истории.");
        PathRules.Under(Root, entry.Version.RelativePath);
        PathRules.RejectLinks(entry.ArchivePath);
    }
    public async Task<HistoryEntry> ArchiveAsync(Guid pairId, string originalPath, Entry version, long limitBytes, CancellationToken token, string? rootIdentity = null, bool safetyCopy = false, Guid? runId = null)
    {
        await using var archive = await OpenArchiveSessionAsync(token).ConfigureAwait(false);
        return await archive.AddAsync(pairId, originalPath, version, limitBytes, token, rootIdentity, safetyCopy, runId).ConfigureAwait(false);
    }

    internal async Task<ArchiveSession> OpenArchiveSessionAsync(CancellationToken token)
    {
        var lockFolder = Path.Combine(Path.GetDirectoryName(Root)!, "locks");
        var lockPath = Path.Combine(lockFolder, "history.lock");
        PathRules.RejectLinks(lockPath);
        Directory.CreateDirectory(lockFolder);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            FileStream lease;
            try { lease = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) when (SharedFile.IsLocked(ex) || (!OperatingSystem.IsWindows() && (ex.HResult & 0xffff) == 11))
            {
                await Task.Delay(100, token).ConfigureAwait(false);
                continue;
            }

            try { return new ArchiveSession(this, lease, MeasureUsage(token)); }
            catch
            {
                await lease.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
    }

    internal sealed class ArchiveSession(HistoryStore store, FileStream lease, long usedBytes) : IAsyncDisposable
    {
        // All archive writers share the lease. Pruning and deletion can only reduce actual usage.
        internal async Task<HistoryEntry> AddAsync(Guid pairId, string originalPath, Entry version, long limitBytes,
            CancellationToken token, string? rootIdentity, bool safetyCopy, Guid? runId)
        {
            if (version.Length > limitBytes - (decimal)usedBytes)
            {
                // A history deletion may have freed space since this batch acquired the lease.
                usedBytes = store.MeasureUsage(token);
                if (version.Length > limitBytes - (decimal)usedBytes)
                    throw new IOException("История заполнена. Освободите место в разделе восстановления; текущий файл не заменён.");
            }
            var entry = await store.WriteArchiveAsync(pairId, originalPath, version, token, rootIdentity, safetyCopy, runId).ConfigureAwait(false);
            usedBytes += version.Length;
            return entry;
        }

        public ValueTask DisposeAsync() => lease.DisposeAsync();
    }

    private async Task<HistoryEntry> WriteArchiveAsync(Guid pairId, string originalPath, Entry version, CancellationToken token,
        string? rootIdentity, bool safetyCopy, Guid? runId)
    {
        var id = Guid.NewGuid(); var folder = Path.Combine(Root, pairId.ToString("N")); Directory.CreateDirectory(folder);
        var archive = Path.Combine(folder, id.ToString("N") + ".data");
        var owned = false;
        try
        {
            await VerifiedCopy.CopyAsync(originalPath, archive, version, 0, null, "История", token, () => { owned = true; return Task.CompletedTask; }).ConfigureAwait(false);
            var entry = new HistoryEntry(id, pairId, originalPath, archive, version, DateTimeOffset.UtcNow, rootIdentity, safetyCopy, runId);
            await StateStore.AtomicJsonAsync(Path.ChangeExtension(archive, ".json"), entry, token).ConfigureAwait(false);
            return entry;
        }
        catch { if (owned && File.Exists(archive)) File.Delete(archive); throw; }
    }
    public async Task<IReadOnlyList<HistoryEntry>> ListAsync(Guid pairId, CancellationToken token = default, Guid? runId = null)
    {
        warnings.Clear();
        var result = new List<HistoryEntry>();
        await foreach (var entry in ReadEntriesAsync(pairId, runId, token).ConfigureAwait(false)) result.Add(entry);
        return result.OrderByDescending(e => e.CreatedAt).ToArray();
    }

    private async IAsyncEnumerable<HistoryEntry> ReadEntriesAsync(Guid pairId, Guid? runId, [EnumeratorCancellation] CancellationToken token)
    {
        var folder = Path.Combine(Root, pairId.ToString("N"));
        if (!Directory.Exists(folder)) yield break;
        foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
        {
            token.ThrowIfCancellationRequested();
            HistoryEntry? valid = null;
            try
            {
                PathRules.RejectLinks(file);
                await using var stream = File.OpenRead(file);
                var entry = await JsonSerializer.DeserializeAsync<HistoryEntry>(stream, StateStore.Json, token).ConfigureAwait(false);
                if (entry == null || entry.PairId != pairId || Path.ChangeExtension(entry.ArchivePath, ".json") != file) throw new IOException("Недопустимая запись истории.");
                if (runId == null || entry.RunId == runId) { Validate(entry); valid = entry; }
            }
            catch (Exception ex) when (ex is JsonException or IOException or ArgumentException or UnauthorizedAccessException)
            { warnings.Add(Path.GetFileName(file) + ": " + ex.Message); }
            if (valid != null) yield return valid;
        }
    }
    public async Task RestoreAsync(HistoryEntry entry, string[] allowedRoots, long limitBytes, CancellationToken token = default, Func<bool>? contextAvailable = null)
    {
        Validate(entry);
        if ((entry.RootIdentity != null && contextAvailable == null) || contextAvailable?.Invoke() == false) throw new IOException("Носитель для восстановления недоступен или изменился.");
        if (!PathRules.Contains(Root, entry.ArchivePath)) throw new IOException("Версия вне области истории.");
        var root = allowedRoots.FirstOrDefault(r => PathRules.Contains(r, entry.OriginalPath));
        if (root == null) throw new IOException("Исходная папка этой версии больше не входит в текущую пару.");
        await using var lease = new StateStore(dataDirectory).OpenPairLease(entry.PairId);
        PathRules.Root(root); PathRules.RejectLinks(entry.ArchivePath); PathRules.RejectLinks(entry.OriginalPath);
        var parent = Path.GetDirectoryName(entry.OriginalPath)!;
        Directory.CreateDirectory(parent);
        var temporary = Path.Combine(parent, ".sinh-restore-" + Guid.NewGuid().ToString("N") + ".tmp");
        var journalPath = Path.Combine(Path.GetFullPath(dataDirectory), "journal", "active", "restore-" + Guid.NewGuid().ToString("N") + ".json");
        var journal = new JournalState(entry.PairId, root, root, "Восстановление файла", 0, 1, temporary, SourceIdentity: entry.RootIdentity, DestinationIdentity: entry.RootIdentity, TemporaryOwned: false, CurrentPath: entry.OriginalPath);
        var owned = false;
        try
        {
            await StateStore.AtomicJsonAsync(journalPath, journal, token).ConfigureAwait(false);
            var before = File.Exists(entry.OriginalPath) ? await TreeScanner.ReadFileAsync(entry.OriginalPath, entry.Version.RelativePath, token).ConfigureAwait(false) : null;
            await VerifiedCopy.CopyAsync(entry.ArchivePath, temporary, entry.Version, 0, null, "Восстановление", token, async () =>
            {
                owned = true; journal = journal with { TemporaryOwned = true };
                await StateStore.AtomicJsonAsync(journalPath, journal, token).ConfigureAwait(false);
            }).ConfigureAwait(false);
            var verified = await TreeScanner.ReadFileAsync(temporary, entry.Version.RelativePath, token).ConfigureAwait(false);
            if (!entry.Version.SameContent(verified)) throw new IOException("История повреждена; восстановление отменено.");
            if (before != null) await ArchiveAsync(entry.PairId, entry.OriginalPath, before, limitBytes, token, entry.RootIdentity).ConfigureAwait(false);
            await SyncExecutor.VerifyEntryAsync(entry.OriginalPath, before, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested(); if (contextAvailable?.Invoke() == false) throw new IOException("Носитель для восстановления изменился."); File.Move(temporary, entry.OriginalPath, before != null); owned = false;
            File.SetLastWriteTimeUtc(entry.OriginalPath, entry.Version.LastWriteUtc);
            await StateStore.AtomicJsonAsync(journalPath, journal with { Stage = "Завершено", Completed = 1, TemporaryPath = null, TemporaryOwned = false }, CancellationToken.None).ConfigureAwait(false);
        }
        finally { if (owned && contextAvailable?.Invoke() != false && File.Exists(temporary)) File.Delete(temporary); }
    }
    public Task DeleteAsync(HistoryEntry entry, CancellationToken token = default) => Task.Run(() => DeleteArchive(entry, token), token);

    private void DeleteArchive(HistoryEntry entry, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); Validate(entry);
        if (File.Exists(entry.ArchivePath)) File.Delete(entry.ArchivePath);
        File.Delete(Path.ChangeExtension(entry.ArchivePath, ".json"));
    }
}
