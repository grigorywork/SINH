namespace Sinh.Core;

internal static class SharedFile
{
    internal static FileStream Open(string path)
    {
        try
        {
            // The scanner and copy path already read into pooled buffers.
            return new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                1, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (IOException ex) when (IsLocked(ex)) { throw Locked(path, ex); }
    }

    internal static bool IsLocked(IOException ex) => OperatingSystem.IsWindows() && (ex.HResult & 0xffff) is 32 or 33;
    internal static IOException Locked(string path, IOException error) =>
        new("Программа заблокировала чтение файла. Повторите синхронизацию, когда чтение будет доступно: " + path, error);

    internal static (long Length, DateTime WriteTime) Version(FileStream stream) =>
        (stream.Length, File.GetLastWriteTimeUtc(stream.SafeFileHandle));

    internal static void VerifyVersion(string path, FileStream stream, (long Length, DateTime WriteTime) before)
    {
        PathRules.RejectLinks(path);
        var current = new FileInfo(path);
        if (!current.Exists || Version(stream) != before ||
            current.Length != before.Length || current.LastWriteTimeUtc != before.WriteTime ||
            (OperatingSystem.IsWindows() && !WindowsPathIdentity.StillNamesFile(path, stream.SafeFileHandle)))
            throw Changed(path);
    }

    internal static IOException Changed(string path) => new("Содержимое источника изменилось: " + path);
}
