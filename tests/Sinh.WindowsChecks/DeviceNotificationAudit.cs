using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Forms;

internal sealed class DeviceNotificationAudit : NativeWindow, IDisposable
{
    private const int DeviceChange = 0x0219;
    private const int DeviceNodesChanged = 0x0007;
    private const int DeviceArrival = 0x8000;
    private const int DeviceRemoved = 0x8004;
    private readonly Action requestProbe;

    [DllImport("user32.dll")]
    private static extern IntPtr GetParent(IntPtr handle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageW(IntPtr handle, int message, IntPtr wParam, IntPtr lParam);

    internal DeviceNotificationAudit(Action requestProbe)
    {
        this.requestProbe = requestProbe;
        CreateHandle(new CreateParams { Caption = "SITHI device notification audit" });
    }

    internal void DeliverSimulatedChange()
    {
        var unopened = new Window();
        var wpf = new WindowInteropHelper(unopened);
        try
        {
            if (Handle == IntPtr.Zero || GetParent(Handle) != IntPtr.Zero || IsWindowVisible(Handle))
                throw new InvalidOperationException("The listener must be a hidden top-level Win32 window.");
            SendMessageW(Handle, DeviceChange, (IntPtr)DeviceNodesChanged, IntPtr.Zero);
            if (wpf.Handle != IntPtr.Zero)
                throw new InvalidOperationException("Processing the native device message created a WPF window handle.");
        }
        finally
        {
            unopened.Close();
        }
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == DeviceChange && message.WParam.ToInt64() is DeviceNodesChanged or DeviceArrival or DeviceRemoved)
            requestProbe();
        base.WndProc(ref message);
    }

    public void Dispose() => DestroyHandle();
}
