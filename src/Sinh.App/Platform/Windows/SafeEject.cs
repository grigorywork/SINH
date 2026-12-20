using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Sinh.Settings;

namespace Sinh.App;

internal static class SafeEject
{
    internal sealed record Target(Guid Volume, string Drive);

    internal static Guid? VolumeOf(FolderPair pair) => pair.UsbSide == UsbSide.Destination ? pair.UsbId : pair.SourceVolumeId;

    internal static Target[] ConnectedTargets(IReadOnlyList<FolderPair> pairs)
    {
        var bound = pairs.Select(VolumeOf).OfType<Guid>().Distinct().ToArray();
        if (bound.Length == 0) return [];
        var drives = WindowsVolumes.Mounts();
        var system = DiskAt(Path.GetPathRoot(Environment.SystemDirectory)!);
        if (system == null) return [];
        var targets = new List<Target>();
        foreach (var id in bound)
        {
            if (drives.TryGetValue(id, out var drive) && DiskAt(drive) is { } disk && disk != system && FindUsbDevice(disk) != null)
                targets.Add(new(id, drive));
        }
        return targets.OrderBy(target => target.Drive, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static string[] DriveRoots(Target target)
    {
        var disk = DiskAt(target.Drive);
        if (disk == null) return [target.Drive];
        return WindowsVolumes.Mounts().Values.Where(drive => DiskAt(drive) == disk)
            .Append(target.Drive).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static Target Resolve(FolderPair pair)
    {
        var destination = pair.UsbSide == UsbSide.Destination;
        var id = VolumeOf(pair);
        if (id == null) throw new IOException("Для безопасного извлечения нужен сохранённый ID носителя.");
        var path = WindowsVolumes.ResolveSide(pair, destination);
        var drive = path == null ? null : Path.GetPathRoot(path);
        if (drive is not { Length: 3 } || drive[1] != ':' || !WindowsVolumes.IsStillMounted(id.Value, drive))
            throw new IOException("Выбранный носитель отключён.");
        return new(id.Value, drive);
    }

    internal static async Task<bool> EjectAsync(Target target)
    {
        if (!WindowsVolumes.IsStillMounted(target.Volume, target.Drive))
            throw new IOException("Выбранный носитель отключён.");
        var disk = DiskAt(target.Drive) ?? throw new IOException("Windows не определила диск для извлечения.");
        var systemDisk = DiskAt(Path.GetPathRoot(Environment.SystemDirectory)!);
        if (systemDisk == null || disk == systemDisk)
            throw new IOException("Системный диск извлечь нельзя.");
        var device = FindUsbDevice(disk) ?? throw new IOException("Выбранный диск не найден среди USB-устройств.");
        if (!WindowsVolumes.IsStillMounted(target.Volume, target.Drive) || DiskAt(target.Drive) != disk)
            throw new IOException("Носитель изменился. Извлечение отменено.");

        var vetoName = new StringBuilder(260);
        var result = CM_Request_Device_Eject(device, out var veto, vetoName, vetoName.Capacity, 0);
        if (result != 0)
            throw new IOException(Localizer.Format("EjectVeto", vetoName.Length == 0 ? $"0x{result:X} / {veto}" : vetoName.ToString()));

        for (var attempt = 0; attempt < 12; attempt++)
        {
            if (!WindowsVolumes.IsStillMounted(target.Volume, target.Drive)) return true;
            await Task.Delay(250).ConfigureAwait(false);
        }
        return false;
    }

    private static uint? DiskAt(string drive) => DiskNumber(@"\\.\" + drive.TrimEnd('\\'));

    private static uint? DiskNumber(string path)
    {
        using var handle = CreateFile(path, 0, 7, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (handle.IsInvalid || !DeviceIoControl(handle, 0x002D1080, IntPtr.Zero, 0,
            out var number, (uint)Marshal.SizeOf<StorageDeviceNumber>(), out _, IntPtr.Zero)) return null;
        return number.DeviceType == 7 ? number.DeviceNumber : null;
    }

    private static uint? FindUsbDevice(uint disk)
    {
        var diskInterface = new Guid("53f56307-b6bf-11d0-94f2-00a0c91efb8b");
        var devices = SetupDiGetClassDevs(ref diskInterface, null, IntPtr.Zero, 0x12);
        if (devices == new IntPtr(-1)) return null;
        try
        {
            for (uint index = 0; ; index++)
            {
                var data = new DeviceInterfaceData { Size = Marshal.SizeOf<DeviceInterfaceData>() };
                if (!SetupDiEnumDeviceInterfaces(devices, IntPtr.Zero, ref diskInterface, index, ref data)) return null;
                var info = new DeviceInfoData { Size = Marshal.SizeOf<DeviceInfoData>() };
                SetupDiGetDeviceInterfaceDetail(devices, ref data, IntPtr.Zero, 0, out var size, ref info);
                if (size <= 8) continue;
                var detail = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(devices, ref data, detail, size, out _, ref info)) continue;
                    var path = Marshal.PtrToStringUni(IntPtr.Add(detail, sizeof(int)));
                    if (path == null || DiskNumber(path) != disk) continue;
                    return UsbAncestor(info.Instance);
                }
                finally { Marshal.FreeHGlobal(detail); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(devices); }
    }

    private static uint? UsbAncestor(uint node)
    {
        var id = new StringBuilder(512);
        while (true)
        {
            if (CM_Get_Device_ID(node, id, id.Capacity, 0) == 0 &&
                id.ToString().StartsWith(@"USB\VID_", StringComparison.OrdinalIgnoreCase)) return node;
            if (CM_Get_Parent(out var parent, node, 0) != 0 || parent == node) return null;
            node = parent;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StorageDeviceNumber
    {
        internal uint DeviceType, DeviceNumber, PartitionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInterfaceData
    {
        internal int Size;
        internal Guid Class;
        internal uint Flags;
        internal IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInfoData
    {
        internal int Size;
        internal Guid Class;
        internal uint Instance;
        internal IntPtr Reserved;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, IntPtr input, uint inputSize, out StorageDeviceNumber output, uint outputSize, out uint returned, IntPtr overlapped);
    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetClassDevsW", CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid deviceClass, string? enumerator, IntPtr window, uint flags);
    [DllImport("setupapi.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr devices, IntPtr info, ref Guid deviceClass, uint index, ref DeviceInterfaceData data);
    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceInterfaceDetailW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr devices, ref DeviceInterfaceData data, IntPtr detail, int size, out int required, ref DeviceInfoData info);
    [DllImport("setupapi.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr devices);
    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_Parent(out uint parent, uint node, uint flags);
    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_IDW", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID(uint node, StringBuilder id, int length, uint flags);
    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Request_Device_EjectW", CharSet = CharSet.Unicode)]
    private static extern uint CM_Request_Device_Eject(uint node, out uint veto, StringBuilder vetoName, int length, uint flags);
}
