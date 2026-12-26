using System.Collections.ObjectModel;

namespace Sinh.Core;

public enum SyncMode { Updates, Mirror, TwoWay }
public enum OperationKind { DeleteFile, DeleteDirectory, CreateDirectory, CopyFile }
public sealed record Entry(string RelativePath, bool Directory, long Length, string Hash, DateTime LastWriteUtc)
{
    public bool SameContent(Entry? other) => other != null && Directory == other.Directory && (Directory || (Length == other.Length && Hash == other.Hash));
}
public sealed record TreeSnapshot(string Root, IReadOnlyDictionary<string, Entry> Entries, IReadOnlyList<string>? SkippedPaths = null, IReadOnlyList<string>? LinkPaths = null, IReadOnlyList<string>? FilteredFiles = null)
{
    public static TreeSnapshot Create(string root, IEnumerable<Entry> entries, IEnumerable<string>? skipped = null, IEnumerable<string>? links = null, IEnumerable<string>? filtered = null) =>
        FromScan(root, entries.ToDictionary(e => e.RelativePath, StringComparer.Ordinal), skipped, links, filtered);

    internal static TreeSnapshot FromScan(string root, Dictionary<string, Entry> entries, IEnumerable<string>? skipped, IEnumerable<string>? links, IEnumerable<string>? filtered) =>
        new(root, new ReadOnlyDictionary<string, Entry>(entries),
            Array.AsReadOnly((skipped ?? []).Distinct(StringComparer.Ordinal).ToArray()),
            Array.AsReadOnly((links ?? []).Distinct(StringComparer.Ordinal).ToArray()),
            filtered == null ? null : Array.AsReadOnly(filtered.Distinct(StringComparer.Ordinal).ToArray()));
    public Entry? Find(string path) => Entries.GetValueOrDefault(path);
    public bool SameContent(TreeSnapshot other) => Entries.Count == other.Entries.Count && Entries.All(e => e.Value.SameContent(other.Find(e.Key)));
    public bool SameScan(TreeSnapshot other) => SameContent(other) && StableSkipped(this).ToHashSet(StringComparer.Ordinal).SetEquals(StableSkipped(other));
    private static IEnumerable<string> StableSkipped(TreeSnapshot tree) =>
        (tree.SkippedPaths ?? []).Where(path => !ExclusionRules.IsOfficeLockName(path) ||
            (tree.LinkPaths ?? []).Contains(path, StringComparer.OrdinalIgnoreCase));
}
public sealed record SyncRequest(Guid PairId, string Source, string Destination, SyncMode Mode = SyncMode.Updates, bool AllowDeletes = false, string[]? Exclusions = null, string? SourceIdentity = null, string? DestinationIdentity = null, string[]? IncludedExtensions = null)
{
    public SyncRequest ReverseDirection() => this with
    {
        Source = Destination,
        Destination = Source,
        SourceIdentity = DestinationIdentity,
        DestinationIdentity = SourceIdentity
    };
}
public sealed record Operation(OperationKind Kind, string Root, string RelativePath, Entry? Before, Entry? After, string? SourceRoot = null, string? SourceRelativePath = null)
{
    public string Action => Kind switch { OperationKind.CopyFile => Before == null ? "Добавить" : "Обновить", OperationKind.CreateDirectory => "Создать папку", OperationKind.DeleteDirectory => "Удалить папку", _ => "Удалить файл" };
    public string Path => System.IO.Path.Combine(Root, RelativePath);
    public long Bytes => After?.Length ?? 0;
    public long FolderBytes { get; init; }
    public long DisplayBytes => (After ?? Before) is { } entry ? entry.Directory ? FolderBytes : entry.Length : 0;
}
public sealed record Conflict(string RelativePath, string Resolution);
public sealed record SyncPlan(SyncRequest Request, TreeSnapshot Source, TreeSnapshot Destination, IReadOnlyList<Operation> Operations, IReadOnlyList<Conflict> Conflicts, bool DestinationChanged, string Fingerprint)
{
    public long SourceBytes { get; init; }
    public long DestinationBytes { get; init; }
    public int Deletes => Operations.Count(o => o.Kind is OperationKind.DeleteFile or OperationKind.DeleteDirectory);
    public long CopyBytes => Operations.Where(o => o.Kind == OperationKind.CopyFile).Sum(o => o.Bytes);
    public IReadOnlyList<string> SkippedPaths => Source.SkippedPaths?.Concat(Destination.SkippedPaths ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() ?? Destination.SkippedPaths ?? [];
}
public sealed record ConfirmedState(string Fingerprint, TreeSnapshot Source, TreeSnapshot Destination, DateTimeOffset ConfirmedAt, Guid? RunId = null);
public sealed record SyncProgress(string Stage, string Path, long Completed = 0, long Total = 0)
{
    // Cumulative across throttled apply reports. Byte and scan progress leave this unset.
    public int? CompletedCopies { get; init; }
}
