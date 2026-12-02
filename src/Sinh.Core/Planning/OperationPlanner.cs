namespace Sinh.Core;

internal static class OperationPlanner
{
    internal static List<Operation> Build(TreeSnapshot before, Dictionary<string, DesiredVersion> desired)
    {
        var operations = new List<Operation>();
        Dictionary<string, long>? oldSizes = null, newSizes = null;
        foreach (var entry in before.Entries.Values.OrderByDescending(e => e.RelativePath.Length))
        {
            if (!desired.TryGetValue(entry.RelativePath, out var next) || next.Entry.Directory != entry.Directory)
            {
                var operation = new Operation(entry.Directory ? OperationKind.DeleteDirectory : OperationKind.DeleteFile, before.Root, entry.RelativePath, entry, null);
                if (entry.Directory) operation = operation with { FolderBytes = (oldSizes ??= FolderSizes(before.Entries.Values)).GetValueOrDefault(entry.RelativePath) };
                operations.Add(operation);
            }
        }
        foreach (var next in desired.Values.OrderBy(e => e.Entry.RelativePath.Length))
        {
            var entry = next.Entry; var old = before.Find(entry.RelativePath);
            if (entry.Directory)
            {
                if (old?.Directory != true)
                    operations.Add(new(OperationKind.CreateDirectory, before.Root, entry.RelativePath, null, entry)
                    { FolderBytes = (newSizes ??= FolderSizes(desired.Values.Select(v => v.Entry))).GetValueOrDefault(entry.RelativePath) });
            }
            else if (!entry.SameContent(old)) operations.Add(new(OperationKind.CopyFile, before.Root, entry.RelativePath, old?.Directory == false ? old : null, entry, next.Root, next.Path));
        }
        return operations;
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
