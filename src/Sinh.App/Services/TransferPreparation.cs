using Sinh.Core;

namespace Sinh.App;

internal readonly record struct TransferPreparation(
    int Added, int Updated, int Deleted, bool HasPreviousFiles,
    long MaxFileBytes, int MaxComponentLength, bool ReadOnly)
{
    internal int Copies => Added + Updated;

    internal static TransferPreparation Analyze(IReadOnlyList<Operation> operations,
        Func<string, WindowsVolumes.Limits> readLimits, CancellationToken token)
    {
        var roots = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var maxBytes = long.MaxValue;
        var maxName = int.MaxValue;
        bool readOnly = false, previous = false;
        int added = 0, updated = 0, deleted = 0;
        foreach (var operation in operations)
        {
            token.ThrowIfCancellationRequested();
            if (roots.Add(operation.Root))
            {
                var limits = readLimits(operation.Root);
                maxBytes = Math.Min(maxBytes, limits.MaxFileBytes);
                maxName = Math.Min(maxName, limits.MaxComponentLength);
                readOnly |= limits.ReadOnly;
            }
            previous |= operation.Before is { Directory: false };
            if (operation.Kind == OperationKind.CopyFile)
            {
                if (operation.Before == null) added++;
                else updated++;
            }
            else if (operation.Kind is OperationKind.DeleteDirectory or OperationKind.DeleteFile) deleted++;
        }
        token.ThrowIfCancellationRequested();
        return new(added, updated, deleted, previous, maxBytes, maxName, readOnly);
    }
}
