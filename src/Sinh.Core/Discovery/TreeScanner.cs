using System.Buffers;
using System.Security.Cryptography;

namespace Sinh.Core;

public sealed class TreeScanner
{
    private static readonly EnumerationOptions Enumeration = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    public Task<TreeSnapshot> ScanAsync(string path, string[]? exclusions = null, IProgress<SyncProgress>? progress = null, CancellationToken cancellationToken = default) =>
        ScanAsync(path, exclusions, null, progress, cancellationToken);

    internal async Task<TreeSnapshot> ScanAsync(string path, string[]? exclusions, IReadOnlySet<string>? types, IProgress<SyncProgress>? progress, CancellationToken cancellationToken)
    {
        var root = PathRules.Root(path);
        var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skipped = new List<string>(); var links = new List<string>(); var rules = new ExclusionRules(exclusions);
        var filtered = types == null ? null : new List<string>();
        var pending = new Stack<string>(); pending.Push(root);
        long bytes = 0;
        var lastReport = Environment.TickCount64;
        while (pending.TryPop(out var directory))
        {
            cancellationToken.ThrowIfCancellationRequested(); PathRules.RejectLinks(directory);
            // Enumeration errors are fatal: a partial snapshot must never produce a deletion plan.
            foreach (var full in System.IO.Directory.EnumerateFileSystemEntries(directory, "*", Enumeration))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(root, full);
                if (rules.Matches(relative)) { skipped.Add(relative); continue; }
                var officeLock = ExclusionRules.IsOfficeLockName(relative);
                FileAttributes attributes;
                try { attributes = File.GetAttributes(full); }
                catch (FileNotFoundException) when (officeLock) { continue; }
                if ((attributes & FileAttributes.ReparsePoint) != 0) { skipped.Add(relative); links.Add(relative); continue; }
                var isDirectory = (attributes & FileAttributes.Directory) != 0;
                if (!isDirectory && officeLock) { skipped.Add(relative); continue; }
                if (!isDirectory && types != null && !types.Contains(Path.GetExtension(relative)))
                {
                    skipped.Add(relative);
                    filtered!.Add(relative);
                    continue;
                }
                if (!names.Add(relative)) throw new IOException("Имена отличаются только регистром в одном каталоге; автоматическое применение заблокировано: " + relative);
                Entry entry;
                if (isDirectory) { PathRules.RejectLinks(full); entry = new(relative, true, 0, "", System.IO.Directory.GetLastWriteTimeUtc(full)); pending.Push(full); }
                else { entry = await ReadFileAsync(full, relative, cancellationToken).ConfigureAwait(false); bytes += entry.Length; }
                entries.Add(relative, entry);
                if (Environment.TickCount64 - lastReport > 100) { progress?.Report(new("Сканирование", relative, bytes)); lastReport = Environment.TickCount64; }
            }
        }
        PathRules.Root(root);
        progress?.Report(new("Сканирование завершено", root, bytes, bytes));
        return TreeSnapshot.FromScan(root, entries, skipped, links, filtered);
    }
    public static async Task<Entry> ReadFileAsync(string path, string relative, CancellationToken cancellationToken = default)
    {
        PathRules.RejectLinks(path);
        await using var input = SharedFile.Open(path);
        var before = SharedFile.Version(input);
        string hash;
        try { hash = await HashAsync(input, cancellationToken).ConfigureAwait(false); }
        catch (IOException ex) when (SharedFile.IsLocked(ex)) { throw SharedFile.Locked(path, ex); }
        SharedFile.VerifyVersion(path, input, before);
        return new(relative, false, before.Length, hash, before.WriteTime);
    }

    private static async Task<string> HashAsync(FileStream input, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(131072);
        try
        {
            int read;
            while ((read = await input.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
                hash.AppendData(buffer, 0, read);
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }
}
