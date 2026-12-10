using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Sinh.App;

internal sealed class WindowsPower : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        internal byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        internal uint BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out PowerStatus status);

    private readonly Func<bool> readStatus;
    private readonly bool listen;
    private int conserve;

    internal WindowsPower(Func<bool>? readStatus = null)
    {
        this.readStatus = readStatus ?? ReadStatus;
        listen = readStatus == null;
        if (listen) SystemEvents.PowerModeChanged += PowerChanged;
        Refresh();
    }

    internal bool Conserve => Volatile.Read(ref conserve) != 0;
    internal event Action? Changed;
    internal event Action? Resumed;

    private static bool ReadStatus() => GetSystemPowerStatus(out var status) &&
        (status.SystemStatusFlag == 1 || (status.ACLineStatus == 0 && (status.BatteryFlag & 128) == 0));

    private void PowerChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) RefreshAfterResume();
        else if (e.Mode == PowerModes.StatusChange) Refresh();
    }

    internal void RefreshAfterResume()
    {
        Refresh();
        Resumed?.Invoke();
    }

    internal void Refresh()
    {
        var current = readStatus() ? 1 : 0;
        if (Interlocked.Exchange(ref conserve, current) != current) Changed?.Invoke();
    }

    public void Dispose()
    {
        if (listen) SystemEvents.PowerModeChanged -= PowerChanged;
    }
}
