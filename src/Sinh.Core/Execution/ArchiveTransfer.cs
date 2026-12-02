using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Sinh.Core;

public sealed record ArchiveTransferOptions(int MinimumFiles = 300, long MinimumBytes = 8L * 1024 * 1024,
    Func<string, long?>? AvailableBytes = null);

internal sealed class ArchiveTransfer
{
    private const long MaximumFileBytes = 1024 * 1024;
    private const long MaximumPackageBytes = 64 * 1024 * 1024;
    private const long PackageOverhead = 1024;
    private const long AllocationAllowance = 64 * 1024;
    internal const string LocalName = "package.zip";
    private readonly Queue<Operation> pending;
    private readonly ArchiveTransferOptions? settings;

    internal ArchiveTransfer(SyncPlan plan, ArchiveTransferOptions? settings)
    {
        this.settings = settings;
        if (settings == null || plan.Request.Mode is not (SyncMode.Updates or SyncMode.Mirror))
        {
            pending = new();
            return;
        }
        var eligible = plan.Operations.Where(o => o.Kind == OperationKind.CopyFile && o.Bytes <= MaximumFileBytes &&
            o.SourceRoot == plan.Source.Root && o.Root == plan.Destination.Root).ToArray();
        pending = eligible.Length >= settings.MinimumFiles && eligible.Sum(o => o.Bytes) >= settings.MinimumBytes ? new(eligible) : new();
    }

    internal Operation? Next => pending.TryPeek(out var operation) ? operation : null;

    internal async Task<Package?> PrepareAsync(string work, string destinationRoot, string transferred, ExecutionOptions options,
        Action checkContext, Func<Task> created, IProgress<SyncProgress>? progress, CancellationToken token)
    {
        if (pending.Count == 0) return null;
        token.ThrowIfCancellationRequested();
        checkContext();
        var available = settings?.AvailableBytes ?? FreeBytes;
        var local = available(work);
        var target = available(destinationRoot);
        // Keep room for the archive and all of the expanded files, even for an all-new batch.
        var budget = Math.Min(Math.Min(MaximumPackageBytes, options.MaxFileBytes), local ?? 0L);
        var targetBytes = target ?? 0L;
        var operations = new List<Operation>();
        long upperBound = PackageOverhead, expandedBound = AllocationAllowance;
        while (pending.TryPeek(out var next))
        {
            var bytes = next.Bytes + next.Bytes / 8 + 512; // ZIP headers and worst-case Deflate expansion.
            var expanded = next.Bytes + AllocationAllowance; // Space for file allocation and directory entries.
            if (bytes > budget - upperBound || bytes + expanded > targetBytes - upperBound - expandedBound) break;
            upperBound += bytes;
            expandedBound += expanded;
            operations.Add(pending.Dequeue());
        }
        if (operations.Count == 0)
        {
            pending.Clear(); // The destination can still accept individual files without archive overhead.
            return null;
        }

        var localArchive = Path.Combine(work, LocalName);
        PathRules.RejectLinks(localArchive);
        try
        {
            await CreateAsync(localArchive, operations, progress, token).ConfigureAwait(false);
            var expected = await TreeScanner.ReadFileAsync(localArchive, LocalName, token).ConfigureAwait(false);
            if (expected.Length > budget) throw new IOException("Архив превышает доступный размер пакета.");
            checkContext();
            await VerifiedCopy.CopyAsync(localArchive, transferred, expected, options.SpeedLimitMiB, progress,
                "Передача архива", token, created).ConfigureAwait(false);
            checkContext();
            PathRules.RejectLinks(transferred);
            var stream = new FileStream(transferred, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, FileOptions.Asynchronous);
            try
            {
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false));
                if (stream.Length != expected.Length || hash != expected.Hash) throw new IOException("Переданный архив не прошёл проверку SHA256.");
                stream.Position = 0;
                return new Package(stream, operations);
            }
            catch { await stream.DisposeAsync().ConfigureAwait(false); throw; }
        }
        finally { File.Delete(localArchive); }
    }

    private static async Task CreateAsync(string path, List<Operation> operations, IProgress<SyncProgress>? progress, CancellationToken token)
    {
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, FileOptions.Asynchronous);
        using var archive = new ZipArchive(output, ZipArchiveMode.Create);
        for (var index = 0; index < operations.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var operation = operations[index];
            var source = PathRules.Under(operation.SourceRoot!, operation.SourceRelativePath!);
            await using var input = SharedFile.Open(source);
            var version = SharedFile.Version(input);
            var compression = Path.GetExtension(source).ToLowerInvariant() switch
            {
                ".xlsx" or ".xlsm" or ".docx" or ".docm" or ".pptx" or ".pdf" or ".zip" => CompressionLevel.NoCompression,
                _ => CompressionLevel.Fastest
            };
            using var entry = archive.CreateEntry(index.ToString(CultureInfo.InvariantCulture), compression).Open();
            await VerifiedCopy.TransferAsync(input, entry, operation.After!, source, 0, null, "Упаковка файлов", token).ConfigureAwait(false);
            SharedFile.VerifyVersion(source, input, version);
            if (index == 0 || index + 1 == operations.Count || index % 64 == 0)
                progress?.Report(new("Упаковка файлов", operation.RelativePath));
        }
    }

    private static long? FreeBytes(string path)
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return new DriveInfo(path).AvailableFreeSpace;
            var folder = Path.EndsInDirectorySeparator(path) ? path : path + Path.DirectorySeparatorChar;
            return GetDiskFreeSpaceEx(folder, out var free, out _, out _) ? (long)Math.Min(free, long.MaxValue) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    [DllImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceEx(string directory, out ulong available, out ulong total, out ulong free);

    internal sealed class Package : IDisposable
    {
        private readonly FileStream stream;
        private readonly ZipArchive archive;
        private readonly List<Operation> operations;
        private int index;

        internal Package(FileStream stream, List<Operation> operations)
        {
            this.stream = stream;
            this.operations = operations;
            archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            try
            {
                if (archive.Entries.Count != operations.Count) throw new InvalidDataException("Состав архива не соответствует плану.");
            }
            catch { archive.Dispose(); throw; }
        }

        internal bool ContainsNext(Operation operation) => index < operations.Count && operations[index] == operation;
        internal bool Complete => index == operations.Count;
        internal Stream OpenNext(Operation operation)
        {
            var entry = archive.Entries[index];
            if (entry.FullName != index.ToString(CultureInfo.InvariantCulture) || entry.Length != operation.Bytes)
                throw new InvalidDataException("Содержимое архива не соответствует плану.");
            index++;
            return entry.Open();
        }

        public void Dispose()
        {
            archive.Dispose();
            stream.Dispose();
        }
    }
}
