using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

internal static class NativeFrameAudit
{
    private const int CornerPreferenceAttribute = 33;
    private const int Round = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr handle, int attribute, out int value, int size);

    internal static void Verify(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) throw new InvalidOperationException("The WPF window did not receive a native handle.");
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            Console.WriteLine("SKIP native DWM corner preference on this Windows version; the WPF list frame is checked separately.");
            return;
        }

        var result = DwmGetWindowAttribute(handle, CornerPreferenceAttribute, out var value, sizeof(int));
        if (result != 0 || value != Round)
            throw new InvalidOperationException($"Unexpected DWM rounding preference: HRESULT=0x{result:X8}, value={value}.");
        Console.WriteLine("PASS the real window's DWM corner preference is ROUND.");
    }
}
