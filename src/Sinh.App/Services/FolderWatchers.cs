using System.IO;
using Sinh.Core;
using Sinh.Settings;

namespace Sinh.App;

internal sealed class FolderWatchers(Action markDirty, Action markFailed) : IDisposable
{
    private readonly List<FileSystemWatcher> watchers = [];
    private string? watchKey;

    internal bool UsesDrive(string drive) => watchers.Any(w =>
        string.Equals(Path.GetPathRoot(w.Path), drive, StringComparison.OrdinalIgnoreCase));

    internal void Update(FolderPair pair, bool enabled, string dataDirectory)
    {
        var key = enabled ? pair.Source + "\n" + pair.Destination + "\n" + string.Join('\n', pair.Exclusions) + "\n|\n" + string.Join('\n', pair.IncludedExtensions) : null;
        if (watchKey == key) return;
        Dispose();
        if (!enabled) return;
        var request = SyncScope.ExcludeInternalDirectory(new(pair.Id, pair.Source, pair.Destination, Exclusions: pair.Exclusions.ToArray()), dataDirectory);
        var exclusions = new ExclusionRules(request.Exclusions);
        var types = FileTypeFilter.Normalize(pair.IncludedExtensions).ToHashSet(StringComparer.OrdinalIgnoreCase);
        void Watch(string path, NotifyFilters notify, bool filterFiles)
        {
            var watcher = new FileSystemWatcher(path)
            {
                IncludeSubdirectories = true,
                NotifyFilter = notify,
                InternalBufferSize = 16384
            };
            watchers.Add(watcher);
            void Signal(string fullPath)
            {
                if (filterFiles && !types.Contains(Path.GetExtension(fullPath))) return;
                // The watcher already reports paths under its root.
                if (!exclusions.MatchesPathOrParent(Path.GetRelativePath(path, fullPath))) markDirty();
            }
            watcher.Changed += (_, e) => Signal(e.FullPath);
            watcher.Created += (_, e) => Signal(e.FullPath);
            watcher.Deleted += (_, e) => Signal(e.FullPath);
            watcher.Renamed += (_, e) => { Signal(e.OldFullPath); Signal(e.FullPath); };
            watcher.Error += (_, e) =>
            {
                if (e.GetException() is not InternalBufferOverflowException) markFailed();
                markDirty();
            };
            watcher.EnableRaisingEvents = true;
        }

        try
        {
            const NotifyFilters fileEvents = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size;
            foreach (var path in new[] { pair.Source, pair.Destination })
            {
                if (types.Count == 0) Watch(path, fileEvents | NotifyFilters.DirectoryName, false);
                else
                {
                    Watch(path, fileEvents, true);
                    Watch(path, NotifyFilters.DirectoryName, false);
                }
            }
            watchKey = key;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        foreach (var watcher in watchers) watcher.Dispose();
        watchers.Clear();
        watchKey = null;
    }
}
