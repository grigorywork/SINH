using Forms = System.Windows.Forms;

namespace Sinh.App;

internal sealed class DeviceChangeWindow : Forms.NativeWindow, IDisposable
{
    private const int DeviceChange = 0x0219;
    private const long DevicesChanged = 0x0007;
    private const long DeviceArrival = 0x8000;
    private const long DeviceRemoved = 0x8004;
    private readonly Action<bool> requestProbe;

    internal DeviceChangeWindow(Action<bool> requestProbe)
    {
        this.requestProbe = requestProbe;
        // Broadcasts also reach this hidden top-level window before WPF is first shown.
        CreateHandle(new Forms.CreateParams());
    }

    protected override void WndProc(ref Forms.Message message)
    {
        if (message.Msg == DeviceChange && message.WParam.ToInt64() is DevicesChanged or DeviceArrival or DeviceRemoved)
            requestProbe(message.WParam.ToInt64() == DeviceArrival);
        base.WndProc(ref message);
    }

    public void Dispose() => DestroyHandle();
}
