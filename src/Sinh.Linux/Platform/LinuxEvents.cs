using System.Runtime.InteropServices;

namespace Sinh.App;

/// <summary>A single blocking wait for mount, clock and power events. No idle polling loop.</summary>
internal sealed class LinuxEvents : IDisposable
{
    internal static event EventHandler? TimeChanged;
    internal event Action? Changed;
    internal event Action? Resumed;
    internal event Action? MountChanged;
    private static long generation;
    internal static long Generation => Interlocked.Read(ref generation);
    private volatile bool battery;
    internal bool Conserve => battery;
    private readonly int stop = eventfd(0, 0x80000);
    private readonly Thread thread;
    private int disposed;

    public LinuxEvents()
    {
        battery = IsOnBattery();
        thread = new Thread(Listen) { IsBackground = true, Name = "SITHI Linux events" };
        if (stop >= 0) thread.Start();
    }

    private static bool IsOnBattery()
    {
        try
        {
            const string root = "/sys/class/power_supply";
            return Directory.Exists(root) && Directory.EnumerateDirectories(root)
                .Any(d => File.Exists(Path.Combine(d,"status")) && File.ReadAllText(Path.Combine(d,"status")).Trim() == "Discharging");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd(int fd, short events)
    {
        public int Fd = fd;
        public short Events = events, Ready;
    }

    [DllImport("libc")] private static extern int eventfd(uint initial, int flags);
    [DllImport("libc")] private static extern int write(int fd, ref ulong data, nuint count);
    [DllImport("libc")] private static extern int close(int fd);
    [DllImport("libc", SetLastError = true)] private static extern int poll([In, Out] PollFd[] fds, nuint count, int wait);
    [DllImport("libc")] private static extern int timerfd_create(int clock, int flags);
    [DllImport("libc")] private static extern int timerfd_settime(int fd, int flags, long[] times, nint old);
    [DllImport("libc")] private static extern int read(int fd, out ulong value, nuint size);
    [DllImport("libudev.so.1")] private static extern nint udev_new();
    [DllImport("libudev.so.1")] private static extern nint udev_unref(nint context);
    [DllImport("libudev.so.1")] private static extern nint udev_monitor_new_from_netlink(nint context, string name);
    [DllImport("libudev.so.1")] private static extern int udev_monitor_filter_add_match_subsystem_devtype(nint monitor, string type, nint device);
    [DllImport("libudev.so.1")] private static extern int udev_monitor_enable_receiving(nint monitor);
    [DllImport("libudev.so.1")] private static extern int udev_monitor_get_fd(nint monitor);
    [DllImport("libudev.so.1")] private static extern nint udev_monitor_receive_device(nint monitor);
    [DllImport("libudev.so.1")] private static extern nint udev_device_unref(nint device);
    [DllImport("libudev.so.1")] private static extern nint udev_monitor_unref(nint monitor);
    private void Listen()
    {
        var clock = timerfd_create(0, 0x80800);
        nint context = 0, monitor = 0;
        var power = -1;
        try
        {
            try
            {
                context = udev_new();
                if (context != 0) monitor = udev_monitor_new_from_netlink(context, "udev");
                if (monitor != 0 && udev_monitor_filter_add_match_subsystem_devtype(monitor,"power_supply",0) == 0 &&
                    udev_monitor_enable_receiving(monitor) == 0) power = udev_monitor_get_fd(monitor);
            }
            catch (DllNotFoundException) { }
            using var mounts = File.OpenHandle("/proc/self/mountinfo", FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            PollFd[] inputs = [new(stop,1), new((int)mounts.DangerousGetHandle(),2), new(power,1), new(clock,1)];
            void ArmClock()
            {
                if (clock >= 0 && timerfd_settime(clock,3,[0,0,DateTimeOffset.UtcNow.ToUnixTimeSeconds()+31536000,0],0) != 0)
                    inputs[3].Fd = -1;
            }
            ArmClock();
            while (Volatile.Read(ref disposed) == 0)
            {
                if (poll(inputs, (nuint)inputs.Length, -1) < 0)
                {
                    if (Marshal.GetLastPInvokeError() == 4) continue;
                    break;
                }
                if (inputs[0].Ready != 0) break;
                if ((inputs[1].Ready & 2) != 0)
                {
                    Interlocked.Increment(ref generation);
                    MountChanged?.Invoke();
                }
                else if (inputs[1].Ready != 0) inputs[1].Fd = -1;
                if ((inputs[2].Ready & 1) != 0)
                {
                    var device = udev_monitor_receive_device(monitor);
                    if (device != 0) udev_device_unref(device);
                    var next = IsOnBattery();
                    if (next != battery) { battery = next; Changed?.Invoke(); }
                }
                else if (inputs[2].Ready != 0) inputs[2].Fd = -1;
                if (inputs[3].Ready != 0)
                {
                    read(clock, out _, 8);
                    ArmClock();
                    TimeZoneInfo.ClearCachedData();
                    TimeChanged?.Invoke(this, EventArgs.Empty);
                    Resumed?.Invoke();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or EntryPointNotFoundException)
        { Console.Error.WriteLine(ex.Message); }
        finally
        {
            if (monitor != 0) udev_monitor_unref(monitor);
            if (context != 0) udev_unref(context);
            if (clock >= 0) close(clock);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed,1) != 0 || stop < 0) return;
        ulong signal = 1;
        write(stop, ref signal, 8);
        thread.Join();
        close(stop);
    }
}
