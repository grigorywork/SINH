using System.Text.Json;

namespace Sinh.Core;

public sealed record JournalState(Guid PairId, string Source, string Destination, string Stage, int Completed, int Total, string? TemporaryPath, string? Error = null, string? SourceIdentity = null, string? DestinationIdentity = null, bool TemporaryOwned = true, string? CurrentPath = null, string? PackagePath = null, bool PackageOwned = false)
{
    public bool WorkOwned { get; init; }
}

internal sealed class JournalRecovery(StateStore store)
{
    private readonly List<string> warnings = [];
    internal IReadOnlyList<string> Warnings => warnings.AsReadOnly();
    internal void AddWarning(string message) => warnings.Add(message);

    internal void Archive(string path)
    {
        var folder = Path.Combine(store.DirectoryPath, "journal", "completed"); Directory.CreateDirectory(folder); File.Move(path, Path.Combine(folder, Path.GetFileName(path)), true);
    }

    internal bool TryRemoveOwnedWork(string work)
    {
        try { RemoveOwnedWork(work); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AddWarning(ex.Message);
            return false;
        }
    }

    private static void RemoveOwnedWork(string work)
    {
        PathRules.RejectLinks(work);
        if (!Directory.Exists(work)) return;
        foreach (var file in Directory.EnumerateFiles(work))
        {
            var name = Path.GetFileName(file);
            if (name != ArchiveTransfer.LocalName &&
                !(Path.GetExtension(name) == ".data" && Guid.TryParseExact(Path.GetFileNameWithoutExtension(name), "N", out _))) continue;
            PathRules.RejectLinks(file);
            File.Delete(file);
        }
        if (!Directory.EnumerateFileSystemEntries(work).Any()) Directory.Delete(work);
    }

    private static async Task<JournalState> ReadJournalAsync(string path, CancellationToken token)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var journal = await JsonSerializer.DeserializeAsync<JournalState>(stream, StateStore.Json, token).ConfigureAwait(false);
        if (journal == null || journal.PairId == Guid.Empty || string.IsNullOrEmpty(journal.Source) || string.IsNullOrEmpty(journal.Destination))
            throw new JsonException("Invalid journal");
        return journal;
    }

    internal async Task<int> RecoverAsync(CancellationToken token, Func<JournalState, bool>? contextAvailable)
    {
        warnings.Clear(); var folder = Path.Combine(store.DirectoryPath, "journal"); if (!Directory.Exists(folder)) return 0; var count = 0;
        var files = Directory.EnumerateFiles(folder, "*.json").Concat(Directory.Exists(Path.Combine(folder, "active")) ? Directory.EnumerateFiles(Path.Combine(folder, "active"), "*.json") : []).ToArray();
        foreach (var path in files)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var pairId = (await ReadJournalAsync(path, token).ConfigureAwait(false)).PairId;
                await using var lease = store.OpenPairLease(pairId);
                if (!File.Exists(path)) continue;
                var journal = await ReadJournalAsync(path, token).ConfigureAwait(false);
                if (journal.PairId != pairId) throw new JsonException("Journal pair changed during recovery");
                var settled = journal.Stage is "Завершено" or "Восстановлено";
                var run = Path.GetFileNameWithoutExtension(path);
                var validRun = Guid.TryParseExact(run, "N", out _);
                var work = Path.Combine(store.DirectoryPath, "work", run);
                if (journal.WorkOwned)
                {
                    if (!validRun) throw new JsonException("Invalid owned work path");
                    RemoveOwnedWork(work);
                }
                else if (validRun && !settled)
                {
                    var local = Path.Combine(work, ArchiveTransfer.LocalName);
                    PathRules.RejectLinks(local);
                    if (File.Exists(local)) File.Delete(local);
                }
                if (settled) { Archive(path); continue; }
                var temps = new[] { journal.TemporaryOwned ? journal.TemporaryPath : null, journal.PackageOwned ? journal.PackagePath : null };
                var waitingForMedia = false;
                foreach (var temp in temps.OfType<string>())
                {
                    var root = PathRules.Contains(journal.Destination, temp) ? journal.Destination : PathRules.Contains(journal.Source, temp) ? journal.Source : null;
                    if (root == null || !Path.GetFileName(temp).StartsWith(".sinh-", StringComparison.Ordinal) || !temp.EndsWith(".tmp", StringComparison.Ordinal))
                        throw new JsonException("Temporary path outside journal roots");
                    if (temp == journal.PackagePath && (root != journal.Destination || !SyncScope.IsInternalPackageName(temp) ||
                        Path.GetDirectoryName(temp) != journal.Destination))
                        throw new JsonException("Invalid package temporary path");
                    if (!Directory.Exists(root) ||
                        (contextAvailable != null && !contextAvailable(journal with { TemporaryPath = temp })) ||
                        (contextAvailable == null && (journal.SourceIdentity != null || journal.DestinationIdentity != null)))
                    {
                        waitingForMedia = true;
                        continue;
                    }
                    PathRules.RejectLinks(temp);
                    if (File.Exists(temp)) File.Delete(temp);
                }
                if (waitingForMedia) continue;
                await StateStore.AtomicJsonAsync(path, journal with { Stage = "Восстановлено", TemporaryPath = null, TemporaryOwned = false, PackagePath = null, PackageOwned = false }, token).ConfigureAwait(false); Archive(path); count++;
            }
            catch (JsonException ex)
            {
                warnings.Add(Path.GetFileName(path) + ": " + ex.Message);
                try { File.Move(path, path + ".corrupt-" + Guid.NewGuid().ToString("N")); } catch (Exception moveError) when (moveError is IOException or UnauthorizedAccessException) { warnings.Add(moveError.Message); }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { warnings.Add(Path.GetFileName(path) + ": " + ex.Message); }
        }
        return count;
    }
    internal Task PruneCompletedLogsAsync(int days, CancellationToken token) => Task.Run(() =>
    {
        var folder = Path.Combine(store.DirectoryPath, "journal", "completed"); if (!Directory.Exists(folder)) return;
        var threshold = DateTime.UtcNow.AddDays(-Math.Clamp(days, 1, 3650));
        foreach (var file in Directory.EnumerateFiles(folder, "*.json")) { token.ThrowIfCancellationRequested(); if (File.GetLastWriteTimeUtc(file) < threshold) File.Delete(file); }
    }, token);
}
