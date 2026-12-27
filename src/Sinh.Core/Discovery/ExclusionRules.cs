using System.IO.Enumeration;

namespace Sinh.Core;

public sealed class ExclusionRules(IEnumerable<string>? patterns)
{
    public static bool IsOfficeLockName(string path) => Path.GetFileName(path.AsSpan()).StartsWith("~$", StringComparison.Ordinal);
    internal static bool IsOfficeLock(Entry entry) => !entry.Directory && IsOfficeLockName(entry.RelativePath);
    private readonly string[] patterns = (patterns ?? []).Select(p => p.Replace('\\', '/')).ToArray();
    public bool Matches(string relative)
    {
        if (SyncScope.IsInternalTemporaryName(relative)) return true;
        if (patterns.Length == 0) return false;
        var normalized = relative.Replace(Path.DirectorySeparatorChar, '/'); var name = Path.GetFileName(relative);
        return patterns.Any(p => FileSystemName.MatchesSimpleExpression(p, normalized, true) || FileSystemName.MatchesSimpleExpression(p, name, true));
    }
    public bool MatchesPathOrParent(string relative)
    {
        var current = relative;
        while (!string.IsNullOrEmpty(current)) { if (Matches(current)) return true; current = Path.GetDirectoryName(current); }
        return false;
    }
}
