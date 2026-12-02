namespace Sinh.Core;

public static class FileTypeFilter
{
    public static string[] Normalize(IEnumerable<string>? extensions)
    {
        if (extensions == null) return [];
        return extensions.Select(extension =>
        {
            var value = extension?.Trim() ?? "";
            if (value.StartsWith("*.", StringComparison.Ordinal)) value = value[1..];
            if (value.StartsWith('.')) value = value[1..];
            if (value.Length is 0 or > 32 || value.Any(c => !char.IsLetterOrDigit(c) && c is not ('_' or '-')))
                throw new ArgumentException("Укажите расширения файлов через пробел или запятую.");
            return "." + value.ToLowerInvariant();
        }).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    }

    internal static HashSet<string>? Create(IEnumerable<string>? extensions)
    {
        if (extensions is null or IReadOnlyCollection<string> { Count: 0 }) return null;
        return Normalize(extensions).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }
}
