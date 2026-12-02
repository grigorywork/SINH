namespace Sinh.Core;

internal static class TreePolicy
{
    internal static TreeSnapshot WithoutOfficeLocks(TreeSnapshot tree) =>
        tree.Entries.Values.Any(ExclusionRules.IsOfficeLock)
            ? TreeSnapshot.Create(tree.Root, tree.Entries.Values.Where(e => !ExclusionRules.IsOfficeLock(e)), tree.SkippedPaths, tree.LinkPaths, tree.FilteredFiles)
            : tree;

    internal static TreeSnapshot FilterTypes(TreeSnapshot tree, IReadOnlySet<string> types)
    {
        var filtered = tree.Entries.Values.Where(e => !e.Directory && !types.Contains(Path.GetExtension(e.RelativePath)))
            .Select(e => e.RelativePath).ToHashSet(StringComparer.Ordinal);
        return filtered.Count == 0 ? tree : TreeSnapshot.Create(tree.Root, tree.Entries.Values.Where(e => !filtered.Contains(e.RelativePath)),
            (tree.SkippedPaths ?? []).Concat(filtered), tree.LinkPaths, (tree.FilteredFiles ?? []).Concat(filtered));
    }

    internal static (TreeSnapshot A, TreeSnapshot B) ProtectUnavailablePaths(TreeSnapshot a, TreeSnapshot b)
    {
        if (a.LinkPaths is not { Count: > 0 } && b.LinkPaths is not { Count: > 0 } &&
            a.FilteredFiles is not { Count: > 0 } && b.FilteredFiles is not { Count: > 0 }) return (a, b);
        var links = (a.LinkPaths ?? []).Concat(b.LinkPaths ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var protectedPaths = links.Concat(a.FilteredFiles ?? []).Concat(b.FilteredFiles ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (protectedPaths.Count == 0) return (a, b);
        bool IsProtected(string path)
        {
            for (var current = path; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
                if (protectedPaths.Contains(current)) return true;
            return false;
        }
        TreeSnapshot Filter(TreeSnapshot tree)
        {
            var skipped = (tree.SkippedPaths ?? []).Concat(protectedPaths).Distinct(StringComparer.Ordinal).ToArray();
            if (!tree.Entries.Keys.Any(IsProtected))
                return tree with { SkippedPaths = Array.AsReadOnly(skipped), LinkPaths = Array.AsReadOnly(links) };
            return TreeSnapshot.Create(tree.Root, tree.Entries.Values.Where(e => !IsProtected(e.RelativePath)), skipped, links, tree.FilteredFiles);
        }
        return (Filter(a), Filter(b));
    }
    internal static HashSet<string> ProtectedParents(params TreeSnapshot[] trees)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in trees.SelectMany(t => t.SkippedPaths ?? []))
        {
            var parent = Path.GetDirectoryName(path);
            while (!string.IsNullOrEmpty(parent)) { result.Add(parent); parent = Path.GetDirectoryName(parent); }
        }
        return result;
    }
    internal static void PreserveContainers(Dictionary<string, DesiredVersion> desired, params TreeSnapshot[] trees)
    {
        var protectedParents = ProtectedParents(trees);
        if (protectedParents.Count == 0) return;
        var existing = desired.ToDictionary(k => k.Key, k => k.Value, StringComparer.OrdinalIgnoreCase);
        foreach (var tree in trees)
            foreach (var entry in tree.Entries.Values.Where(e => e.Directory && protectedParents.Contains(e.RelativePath)))
            {
                if (existing.TryGetValue(entry.RelativePath, out var current))
                {
                    if (!current.Entry.Directory || current.Entry.RelativePath != entry.RelativePath) throw new IOException("Изменение затрагивает каталог с исключёнными данными или ссылками: " + entry.RelativePath);
                    continue;
                }
                var value = new DesiredVersion(entry, tree.Root, entry.RelativePath); desired[entry.RelativePath] = value; existing[entry.RelativePath] = value;
            }
    }
}
