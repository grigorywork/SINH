namespace Sinh.Core;

internal static class TreePolicy
{
    internal static TreeSnapshot WithoutOfficeLocks(TreeSnapshot tree) =>
        tree.Entries.Values.Any(ExclusionRules.IsOfficeLock)
            ? TreeSnapshot.Create(tree.Root, tree.Entries.Values.Where(e => !ExclusionRules.IsOfficeLock(e)), tree.SkippedPaths, tree.LinkPaths)
            : tree;

    internal static (TreeSnapshot A, TreeSnapshot B) ProtectLinks(TreeSnapshot a, TreeSnapshot b)
    {
        var links = (a.LinkPaths ?? []).Concat(b.LinkPaths ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (links.Length == 0) return (a, b);
        var protectedPaths = links.ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool IsProtected(string path)
        {
            for (var current = path; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
                if (protectedPaths.Contains(current)) return true;
            return false;
        }
        TreeSnapshot Filter(TreeSnapshot tree) => TreeSnapshot.Create(tree.Root, tree.Entries.Values.Where(e => !IsProtected(e.RelativePath)), (tree.SkippedPaths ?? []).Concat(links), links);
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
