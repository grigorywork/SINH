using System.IO;
using Sinh.Core;
using Sinh.Settings;

namespace Sinh.App;

internal static class PairBoundaries
{
    internal static void Validate(FolderPair pair, IEnumerable<FolderPair> others)
    {
        var mounts = WindowsVolumes.Mounts();
        var current = WindowsVolumes.Resolve(pair, mounts) ?? pair;
        foreach (var configured in others)
            if (configured.Id != current.Id && WindowsVolumes.Resolve(configured, mounts) is { } other)
                CheckOverlap(current, other);
    }

    // One fresh mount table per validation pass. Never keep paths across an edit, save or sync.
    internal static void ValidateBatch(IReadOnlyList<FolderPair> results, IEnumerable<FolderPair> existing)
    {
        if (results.Count == 0) return;
        var mounts = WindowsVolumes.Mounts();
        var resolved = new FolderPair[results.Count];
        for (int i = 0; i < results.Count; i++)
        {
            var pair = results[i];
            var current = WindowsVolumes.Resolve(pair, mounts) ?? throw new IOException("Настроенный носитель отключён.");
            // Directory creation uses the paths shown in the editor. Do not follow a remount here.
            if (!SamePath(current.Source, pair.Source) || !SamePath(current.Destination, pair.Destination))
                throw new IOException("Путь к носителю изменился. Выберите папки заново.");
            for (int j = 0; j < i; j++) CheckOverlap(resolved[j], current);
            resolved[i] = current;
        }
        foreach (var configured in existing)
        {
            if (resolved.Length == 1 && configured.Id == resolved[0].Id) continue;
            // Other offline pairs are checked again by the coordinator before a transfer.
            if (WindowsVolumes.Resolve(configured, mounts) is not { } other) continue;
            foreach (var current in resolved)
                if (current.Id != other.Id) CheckOverlap(current, other);
        }
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static void CheckOverlap(FolderPair current, FolderPair other)
    {
        static bool Overlap(string a, string b) => PathRules.Contains(a, b) || PathRules.Contains(b, a);
        if (Overlap(current.Destination, other.Destination) || Overlap(current.Destination, other.Source) || Overlap(current.Source, other.Destination)
            || ((current.Mode == Sinh.Settings.SyncMode.TwoWay || other.Mode == Sinh.Settings.SyncMode.TwoWay) && Overlap(current.Source, other.Source)))
            throw new IOException("Пара пересекается с назначением другой пары: " + other.Name + ". Выберите независимые папки копий.");
    }
}
