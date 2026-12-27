namespace Sinh.Core;

internal static class OneWayMerge
{
    internal static DesiredTree Build(SyncRequest request, TreeSnapshot a, TreeSnapshot b)
    {
        var keepExtras = request.Mode == SyncMode.Updates || !request.AllowDeletes;
        var capacity = keepExtras ? Math.Max(a.Entries.Count, b.Entries.Count) : a.Entries.Count;
        var desired = new Dictionary<string, DesiredVersion>(capacity, StringComparer.Ordinal);
        if (keepExtras)
            foreach (var e in b.Entries.Values) desired.Add(e.RelativePath, new(e, b.Root, e.RelativePath));
        TreePolicy.PreserveContainers(desired, b);
        var protectedParents = TreePolicy.ProtectedParents(a, b);
        var aliases = new Dictionary<string, string>(capacity, StringComparer.OrdinalIgnoreCase);
        foreach (var path in desired.Keys) aliases.Add(path, path);
        var destination = b.Entries.Values.ToDictionary(e => e.RelativePath, StringComparer.OrdinalIgnoreCase);
        var conflicts = new List<Conflict>();
        foreach (var e in a.Entries.Values.OrderBy(e => e.RelativePath.Length))
        {
            var replacesType = destination.TryGetValue(e.RelativePath, out var before) && before.Directory != e.Directory;
            if (replacesType)
            {
                if (protectedParents.Contains(e.RelativePath)) throw new IOException("Замена затрагивает каталог с исключёнными данными: " + e.RelativePath);
                if (!request.AllowDeletes) throw new IOException("Файл и папка имеют одинаковое имя; для замены требуется явное разрешение удалений: " + e.RelativePath);
                conflicts.Add(new(e.RelativePath, "Файл и папка: тип назначения будет заменён. Проверьте удаления в плане."));
            }
            // Preserve exact case. A case-only path change is implemented as a staged remove + create.
            if (aliases.TryGetValue(e.RelativePath, out var old) && old != e.RelativePath)
            {
                if (protectedParents.Contains(old)) throw new IOException("Изменение регистра затрагивает каталог с исключёнными данными: " + old);
                var prefix = old + Path.DirectorySeparatorChar;
                var children = desired.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
                foreach (var child in children)
                {
                    var value = desired[child]; desired.Remove(child); aliases.Remove(child);
                    if (replacesType) continue;
                    var renamed = e.RelativePath + child[old.Length..]; desired[renamed] = value with { Entry = value.Entry with { RelativePath = renamed } }; aliases[renamed] = renamed;
                }
                desired.Remove(old); aliases.Remove(old);
            }
            if (desired.TryGetValue(e.RelativePath, out var current) && current.Entry.Directory != e.Directory)
            {
                if (protectedParents.Contains(e.RelativePath)) throw new IOException("Замена затрагивает каталог с исключёнными данными: " + e.RelativePath);
                if (!request.AllowDeletes) throw new IOException("Файл и папка имеют одинаковое имя; для замены требуется явное разрешение удалений: " + e.RelativePath);
                var prefix = e.RelativePath + Path.DirectorySeparatorChar;
                foreach (var key in desired.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToArray()) { desired.Remove(key); aliases.Remove(key); }
            }
            desired[e.RelativePath] = new(e, a.Root, e.RelativePath); aliases[e.RelativePath] = e.RelativePath;
        }
        return new(desired, conflicts);
    }
}
