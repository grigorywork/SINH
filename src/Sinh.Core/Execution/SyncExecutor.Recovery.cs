using System.Text.Json;

namespace Sinh.Core;

public sealed record JournalState(Guid PairId, string Source, string Destination, string Stage, int Completed, int Total, string? TemporaryPath, string? Error = null, string? SourceIdentity = null, string? DestinationIdentity = null, bool TemporaryOwned = true, string? CurrentPath = null, string? PackagePath = null, bool PackageOwned = false);

public sealed partial class SyncExecutor
{
    private void ArchiveJournal(string path)
    {
        var folder = Path.Combine(store.DirectoryPath, "journal", "completed"); Directory.CreateDirectory(folder); File.Move(path, Path.Combine(folder, Path.GetFileName(path)), true);
    }
    public async Task<int> RecoverAsync(CancellationToken token = default, Func<JournalState, bool>? contextAvailable = null)
    {
        recoveryWarnings.Clear(); var folder = Path.Combine(store.DirectoryPath, "journal"); if (!Directory.Exists(folder)) return 0; var count = 0;
        var files = Directory.EnumerateFiles(folder, "*.json").Concat(Directory.Exists(Path.Combine(folder, "active")) ? Directory.EnumerateFiles(Path.Combine(folder, "active"), "*.json") : []).ToArray();
        foreach (var path in files)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                JournalState? journal;
                await using (var stream = File.OpenRead(path)) journal = await JsonSerializer.DeserializeAsync<JournalState>(stream, StateStore.Json, token).ConfigureAwait(false);
                if (journal == null || journal.PairId == Guid.Empty || string.IsNullOrEmpty(journal.Source) || string.IsNullOrEmpty(journal.Destination)) throw new JsonException("Invalid journal");
                if (journal.Stage is "Завершено" or "Восстановлено") { ArchiveJournal(path); continue; }
                var run = Path.GetFileNameWithoutExtension(path);
                if (Guid.TryParseExact(run, "N", out _))
                {
                    var local = Path.Combine(store.DirectoryPath, "work", run, ArchiveTransfer.LocalName);
                    PathRules.RejectLinks(local);
                    if (File.Exists(local)) File.Delete(local);
                }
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
                await StateStore.AtomicJsonAsync(path, journal with { Stage = "Восстановлено", TemporaryPath = null, TemporaryOwned = false, PackagePath = null, PackageOwned = false }, token).ConfigureAwait(false); ArchiveJournal(path); count++;
            }
            catch (JsonException ex)
            {
                recoveryWarnings.Add(Path.GetFileName(path) + ": " + ex.Message);
                try { File.Move(path, path + ".corrupt-" + Guid.NewGuid().ToString("N")); } catch (Exception moveError) when (moveError is IOException or UnauthorizedAccessException) { recoveryWarnings.Add(moveError.Message); }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { recoveryWarnings.Add(Path.GetFileName(path) + ": " + ex.Message); }
        }
        return count;
    }
    public Task PruneCompletedLogsAsync(int days, CancellationToken token = default) => Task.Run(() =>
    {
        var folder = Path.Combine(store.DirectoryPath, "journal", "completed"); if (!Directory.Exists(folder)) return;
        var threshold = DateTime.UtcNow.AddDays(-Math.Clamp(days, 1, 3650));
        foreach (var file in Directory.EnumerateFiles(folder, "*.json")) { token.ThrowIfCancellationRequested(); if (File.GetLastWriteTimeUtc(file) < threshold) File.Delete(file); }
    }, token);
}
