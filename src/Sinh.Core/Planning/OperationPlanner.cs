namespace Sinh.Core;

internal static class OperationPlanner
{
    internal static void Append(List<Operation> operations, TreeSnapshot before, Dictionary<string, DesiredVersion> desired)
    {
        // Sort changes only. Stable ordering keeps equal-length paths in their original order.
        var changes = new List<Operation>();
        Dictionary<string, long>? oldSizes = null, newSizes = null;
        foreach (var entry in before.Entries.Values)
        {
            if (!desired.TryGetValue(entry.RelativePath, out var next) || next.Entry.Directory != entry.Directory)
            {
                var operation = new Operation(entry.Directory ? OperationKind.DeleteDirectory : OperationKind.DeleteFile, before.Root, entry.RelativePath, entry, null);
                if (entry.Directory) operation = operation with { FolderBytes = (oldSizes ??= FolderSizes(before.Entries.Values)).GetValueOrDefault(entry.RelativePath) };
                changes.Add(operation);
            }
        }
        if (changes.Count > 0)
        {
            operations.AddRange(changes.OrderByDescending(op => op.RelativePath.Length));
            changes.Clear();
        }
        foreach (var next in desired.Values)
        {
            var entry = next.Entry; var old = before.Find(entry.RelativePath);
            if (entry.Directory)
            {
                if (old?.Directory != true)
                    changes.Add(new(OperationKind.CreateDirectory, before.Root, entry.RelativePath, null, entry)
                    { FolderBytes = (newSizes ??= FolderSizes(desired.Values.Select(v => v.Entry))).GetValueOrDefault(entry.RelativePath) });
            }
            else if (!entry.SameContent(old)) changes.Add(new(OperationKind.CopyFile, before.Root, entry.RelativePath, old?.Directory == false ? old : null, entry, next.Root, next.Path));
        }
        if (changes.Count > 0) operations.AddRange(changes.OrderBy(op => op.RelativePath.Length));
    }

    private static Dictionary<string, long> FolderSizes(IEnumerable<Entry> entries)
    {
        var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var file in entries.Where(e => !e.Directory))
            for (var parent = Path.GetDirectoryName(file.RelativePath); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
                sizes[parent] = sizes.GetValueOrDefault(parent) + file.Length;
        return sizes;
    }
}
