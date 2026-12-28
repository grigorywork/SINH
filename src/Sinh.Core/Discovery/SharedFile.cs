using Microsoft.Win32.SafeHandles;

namespace Sinh.Core;

internal static class SharedFile
{
    internal static FileStream Open(string path)
    {
        try
        {
            if (OperatingSystem.IsLinux()) return new(LinuxFileIdentity.Open(path), FileAccess.Read, 1, false);
            // The scanner and copy path already read into pooled buffers.
            return new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                1, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (IOException ex) when (IsLocked(ex)) { throw Locked(path, ex); }
    }

    internal static SafeFileHandle OpenHandle(string path)
    {
        try
        {
            if (OperatingSystem.IsLinux()) return LinuxFileIdentity.Open(path);
            return File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (IOException ex) when (IsLocked(ex)) { throw Locked(path, ex); }
    }

    internal static bool IsLocked(IOException ex) => OperatingSystem.IsWindows() && (ex.HResult & 0xffff) is 32 or 33;
    internal static IOException Locked(string path, IOException error) =>
        new("Программа заблокировала чтение файла. Повторите синхронизацию, когда чтение будет доступно: " + path, error);

    internal static (long Length, DateTime WriteTime) Version(FileStream stream) => Version(stream.SafeFileHandle);

    internal static (long Length, DateTime WriteTime) Version(SafeFileHandle handle) =>
        (RandomAccess.GetLength(handle), File.GetLastWriteTimeUtc(handle));

    internal static void VerifyVersion(string path, FileStream stream, (long Length, DateTime WriteTime) before) =>
        VerifyVersion(path, stream.SafeFileHandle, before);

    internal static void VerifyVersion(string path, SafeFileHandle handle, (long Length, DateTime WriteTime) before)
    {
        PathRules.RejectLinks(path);
        var current = new FileInfo(path);
        if (!current.Exists || Version(handle) != before ||
            current.Length != before.Length || current.LastWriteTimeUtc != before.WriteTime ||
            (OperatingSystem.IsLinux() && !LinuxFileIdentity.StillNamesFile(path, handle)) ||
            (OperatingSystem.IsWindows() && !WindowsPathIdentity.StillNamesFile(path, handle)))
            throw Changed(path);
    }

    internal static IOException Changed(string path) => new("Содержимое источника изменилось: " + path);
}
