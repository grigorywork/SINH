using System.Runtime.InteropServices;

namespace Sinh.Core;

public sealed record SpaceEstimate(string Root, long? Available, long PeakBytes, long FinalChange)
{
    public long? Remaining => Available - FinalChange;
    public bool? Fits => Available is { } bytes ? bytes >= PeakBytes : null;
}

public static class StorageSpace
{
    public static IReadOnlyList<SpaceEstimate> ForPlan(SyncPlan plan, Func<string, long?>? getAvailable = null)
    {
        getAvailable ??= AvailableBytes;
        var estimates = new List<SpaceEstimate>();
        var comparison = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        foreach (var group in plan.Operations.Where(o => o.Kind is OperationKind.CopyFile or OperationKind.DeleteFile)
            .GroupBy(o => OperatingSystem.IsWindows() ? Path.GetPathRoot(o.Root) ?? o.Root : o.Root, comparison))
        {
            long change = 0, peak = 0;
            foreach (var operation in group)
            {
                if (operation.Kind == OperationKind.CopyFile) peak = Math.Max(peak, change + operation.Bytes);
                change += operation.Bytes - (operation.Before?.Length ?? 0);
            }
            var root = group.First().Root;
            estimates.Add(new(root, getAvailable(root), peak, change));
        }
        if (estimates.Count == 0) estimates.Add(new(plan.Destination.Root, getAvailable(plan.Destination.Root), 0, 0));
        return estimates;
    }

    public static long? AvailableBytes(string path)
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
}
