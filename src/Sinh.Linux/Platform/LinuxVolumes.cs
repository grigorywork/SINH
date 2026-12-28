global using WindowsVolumes = Sinh.App.LinuxVolumes;
global using WindowsPower = Sinh.App.LinuxEvents;
global using SystemEvents = Sinh.App.LinuxEvents;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Sinh.Core;
using Sinh.Settings;

namespace Sinh.App;

/// <summary>Bind profiles to a filesystem UUID and subdirectory. A mount path is never a USB identity.</summary>
internal static class LinuxVolumes
{
    internal static (ulong, ulong) MountNumbers(FolderPair pair) => (MountNumber(pair.Source), MountNumber(pair.Destination));
    internal static bool AffectedByEject(FolderPair pair, IReadOnlyList<string> drives) =>
        drives.Any(root => PathRules.Contains(root, pair.Source) || PathRules.Contains(root, pair.Destination));
    internal static bool IsMedia(string path) => path.StartsWith("/media/",StringComparison.Ordinal) ||
        path.StartsWith("/run/media/",StringComparison.Ordinal) || path.StartsWith("/mnt/",StringComparison.Ordinal);
    internal sealed record Limits(long MaxFileBytes, int MaxComponentLength, bool ReadOnly);
    internal sealed record Mount(ulong Number, string Root, string Device, string Type, bool ReadOnly, Guid Id, bool Portable);
    internal sealed class Snapshot : Dictionary<Guid, string>
    {
        internal readonly Dictionary<ulong, Mount> ByNumber = [];
        internal Snapshot(IEnumerable<Mount> mounts)
        {
            foreach (var group in mounts.GroupBy(m => m.Id))
            {
                foreach (var m in group) ByNumber[m.Number] = m;
                if (group.Count() == 1) Add(group.Key, group.First().Root);
            }
        }
        internal Mount At(string path)
        {
            var current = path;
            while (!Directory.Exists(current) && Path.GetDirectoryName(current) is { } parent) current = parent;
            return ByNumber.TryGetValue(MountNumber(current), out var mount) && ContainsKey(mount.Id) &&
                PathRules.Contains(mount.Root, path) ? mount : throw new IOException("Не удалось однозначно определить том для " + path);
        }
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Statx
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(144)] public ulong MountId;
    }
    [DllImport("libc", SetLastError = true)]
    private static extern int statx(int dir, string path, int flags, uint mask, out Statx stat);
    internal static ulong MountNumber(string path) =>
        statx(-100, path, 0x800, 0x1000, out var s) == 0 && (s.Mask & 0x1000) != 0 ? s.MountId : 0;
    internal static Guid Key(string value) => new(SHA256.HashData(Encoding.UTF8.GetBytes(value)).AsSpan(0, 16));
    internal static string Decode(string text) => text.Replace(@"\040"," ").Replace(@"\011","\t").Replace(@"\012","\n").Replace(@"\134","\\");
    private static Dictionary<string, string> DeviceIds()
    {
        var ids = new Dictionary<string, string>();
        if (Directory.Exists("/dev/disk/by-uuid"))
            foreach (var link in Directory.EnumerateFiles("/dev/disk/by-uuid"))
                try
                {
                    if (File.ResolveLinkTarget(link, true) is { } node)
                        ids[node.FullName] = Path.GetFileName(link);
                }
                catch (IOException) { /* detached while reading the links */ }
        return ids;
    }

    internal static Snapshot Mounts()
    {
        var ids = DeviceIds();
        return new Snapshot(Parse(File.ReadLines("/proc/self/mountinfo"), ids));
    }
    internal static IEnumerable<Mount> Parse(IEnumerable<string> lines, IReadOnlyDictionary<string,string> ids)
    {
        foreach (var line in lines)
        {
            var fields = line.Split(' ');
            var sep = Array.IndexOf(fields, "-");
            if (sep < 6 || sep + 3 >= fields.Length || !ulong.TryParse(fields[0], out var n)) continue;
            var root = Decode(fields[4]);
            var dev = Decode(fields[sep + 2]);
            var type = fields[sep + 1];
            var uuid = ids.GetValueOrDefault(dev);
            var media = IsMedia(root);
            var removable = uuid != null && dev.StartsWith("/dev/") && media;
            if (root != "/" && (type is "proc" or "sysfs" or "devtmpfs" or "devpts" or "cgroup2" or "autofs")) continue;
            var key = uuid != null ? "uuid:" + uuid + ":" + fields[3] :
                "mount:" + type + ":" + dev + ":" + root + ":" + fields[3];
            yield return new(n, root, dev, type, fields[5].Split(',').Contains("ro") || fields[sep+3].Split(',').Contains("ro"), Key(key), removable);
        }
    }

    internal static void ValidatePath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.Contains('\0')) throw new IOException("Укажите полный путь Linux.");
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (path == "/" || new[] {"/dev", "/sys", "/proc", App.DataDirectory}.Any(root => PathRules.Contains(root, path)))
            throw new IOException("Выберите отдельную рабочую папку.");
        PathRules.RejectLinks(path);
    }

    internal static void ValidateRoots(FolderPair pair, Snapshot mounts)
    {
        foreach (var path in new[] {pair.Source, pair.Destination})
        {
            ValidatePath(path);
            var volume = mounts.At(path);
            if (Path.TrimEndingDirectorySeparator(path) == volume.Root ||
                mounts.ByNumber.Values.Any(m => m.Number != volume.Number && PathRules.Contains(path, m.Root)))
                throw new IOException("Выберите отдельную папку без вложенных точек монтирования.");
        }
    }

    internal static Func<string, (Guid Id, string Relative)?> CreateLocalBinder()
    {
        var mounts = Mounts();
        return path => BindLocal(path, mounts);
    }

    private static (Guid Id, string Relative) BindLocal(string path, Snapshot mounts)
    {
        ValidatePath(path);
        var volume = mounts.At(path);
        if (IsMedia(path) && !IsMedia(volume.Root))
            throw new IOException("Настроенный носитель отключён.");
        if (IsMedia(volume.Root) && volume.Device.StartsWith("/dev/", StringComparison.Ordinal) && !volume.Portable)
            throw new IOException("Настроенный носитель отключён.");
        return (volume.Id, PathRules.RelativeTo(volume.Root, path));
    }

    internal static (Guid Id, string Relative) Bind(string path)
    {
        var mount = Mounts().At(PathRules.Root(path));
        if (!mount.Portable) throw new IOException("Выберите подключённый том с UUID в /media, /run/media или /mnt.");
        return (mount.Id, PathRules.RelativeTo(mount.Root, path));
    }

    internal static string? ResolveSide(FolderPair pair, bool destination, IReadOnlyDictionary<Guid, string>? mounts = null)
    {
        var id = destination ? pair.UsbId : pair.SourceVolumeId;
        if (id == null) return null; // imported profiles must be rebound in the editor
        mounts ??= Mounts();
        if (!mounts.TryGetValue(id.Value, out var root)) return null;
        var relative = destination ? pair.UsbRelativePath : pair.SourceRelativePath;
        if (string.IsNullOrEmpty(relative) || relative == "." || Path.IsPathRooted(relative)) return null;
        var path = PathRules.Under(root, relative);
        if (mounts is Snapshot snapshot && snapshot.At(path).Id != id) return null;
        return path;
    }
    internal static FolderPair? Resolve(FolderPair pair, IReadOnlyDictionary<Guid,string>? mounts = null)
    {
        mounts ??= Mounts();
        var a = ResolveSide(pair, false, mounts);
        var b = ResolveSide(pair, true, mounts);
        if (a == null || b == null) return null;
        var result = pair with {Source = a, Destination = b};
        if (mounts is Snapshot snapshot) ValidateRoots(result, snapshot);
        return result;
    }
    internal static string? StableSource(FolderPair pair) => pair.SourceVolumeId is { } id ? $"volume:{id:D}/{pair.SourceRelativePath}" : null;
    internal static string? StableDestination(FolderPair pair) => pair.UsbId is { } id ? $"volume:{id:D}/{pair.UsbRelativePath}" : null;
    internal static Func<bool> ContextGuard(FolderPair pair)
    {
        var map = Mounts();
        var a = map.At(pair.Source);
        var b = map.At(pair.Destination);
        if (pair.SourceVolumeId != a.Id || pair.UsbId != b.Id) throw new IOException("Настроенный носитель отключён.");
        ValidateRoots(pair, map);
        var generation = LinuxEvents.Generation;
        return () => MountNumber(pair.Source) == a.Number && MountNumber(pair.Destination) == b.Number && CheckChanges();
        bool CheckChanges()
        {
            var current = LinuxEvents.Generation;
            if (generation == current) return true;
            var resolved = Resolve(pair);
            if (resolved?.Source != pair.Source || resolved.Destination != pair.Destination) return false;
            generation = current;
            return true;
        }
    }
    internal static bool IdentityMatches(string identity, string path)
    {
        if (!identity.StartsWith("volume:") || !Guid.TryParse(identity[7..].Split('/')[0], out var id)) return false;
        try { return Mounts().At(path).Id == id; }
        catch (IOException) { return false; }
    }
    internal static bool CanRecover(JournalState journal, IEnumerable<FolderPair> pairs)
    {
        if (journal.TemporaryPath == null) return true;
        var destination = PathRules.Contains(journal.Destination, journal.TemporaryPath);
        var root = destination ? journal.Destination : journal.Source;
        var identity = destination ? journal.DestinationIdentity : journal.SourceIdentity;
        return identity != null && Directory.Exists(root) && IdentityMatches(identity, root) &&
            MountNumber(root) == MountNumber(Path.GetDirectoryName(journal.TemporaryPath)!);
    }
    internal static Limits GetLimits(string path)
    {
        var mount = Mounts().At(path);
        return new(mount.Type is "vfat" or "msdos" ? uint.MaxValue : long.MaxValue, 255, mount.ReadOnly);
    }
}

internal static class FolderPairEditor
{
    internal static void PrepareDestinations(IReadOnlyList<FolderSelection.Roots> roots, string parent, bool grouped)
    {
        PathRules.Root(parent);
        foreach (var root in roots)
        {
            LinuxVolumes.ValidatePath(root.Source);
            LinuxVolumes.ValidatePath(root.Destination);
            if (grouped) PathRules.ValidatePair(root.Source, parent);
        }
        foreach (var root in roots)
        {
            if (grouped) Directory.CreateDirectory(root.Destination);
            PathRules.ValidatePair(root.Source, root.Destination);
        }
    }
}
