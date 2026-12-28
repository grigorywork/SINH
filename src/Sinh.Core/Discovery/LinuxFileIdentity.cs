using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace Sinh.Core;

/// <summary>Do not wait on pipes or follow a replaced symlink. Verify inode as well as timestamp.</summary>
internal static class LinuxFileIdentity
{
    private const int AtCurrentDirectory = -100, AtNoFollow = 0x100, AtEmptyPath = 0x1000;
    private const int NoFollow = 0x20000, NonBlock = 0x800, CloseOnExec = 0x80000, NoTerminal = 0x100;
    private const uint TypeAndInode = 0x101;

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Stat
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(136)] public uint Major;
        [FieldOffset(140)] public uint Minor;
        public readonly bool Regular => (Mask & TypeAndInode) == TypeAndInode && (Mode & 0xf000) == 0x8000;
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int statx(int dir, string path, int flags, uint mask, out Stat stat);
    [DllImport("libc", SetLastError = true)]
    private static extern int open(string path, int flags);
    [DllImport("libc", SetLastError = true)]
    private static extern int flock(SafeFileHandle fd, int operation);

    internal static SafeFileHandle Open(string path)
    {
        if (statx(AtCurrentDirectory, path, AtNoFollow, TypeAndInode, out var file) != 0)
            throw ReadError(path);
        if (!file.Regular) throw new IOException("Ожидался обычный файл: " + path);
        var fd = open(path, NoFollow | NonBlock | CloseOnExec | NoTerminal);
        if (fd < 0) throw ReadError(path);
        var handle = new SafeFileHandle(fd, true);
        try
        {
            if (!Matches(file, fd)) throw SharedFile.Changed(path);
            // Match the runtime's shared read lock. Remote filesystems may not support flock.
            if (flock(handle, 1 | 4) != 0 && Marshal.GetLastPInvokeError() == 11)
                throw SharedFile.Locked(path, ReadError(path));
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    private static IOException ReadError(string path) =>
        new(Marshal.GetPInvokeErrorMessage(Marshal.GetLastPInvokeError()) + ": " + path);
    private static bool Matches(Stat file, int fd) =>
        statx(fd, "", AtEmptyPath, TypeAndInode, out var opened) == 0 && opened.Regular &&
        file.Inode == opened.Inode && file.Major == opened.Major && file.Minor == opened.Minor;

    internal static bool StillNamesFile(string path, SafeFileHandle handle)
    {
        bool held = false;
        try
        {
            handle.DangerousAddRef(ref held);
            return statx(AtCurrentDirectory, path, AtNoFollow, TypeAndInode, out var file) == 0 &&
                file.Regular && Matches(file, (int)handle.DangerousGetHandle());
        }
        finally { if (held) handle.DangerousRelease(); }
    }
}
