using Forms = System.Windows.Forms;

namespace Sinh.App;

internal sealed class DeviceChangeWindow : Forms.NativeWindow, IDisposable
{
    private const int DeviceChange = 0x0219;
    private readonly Action requestProbe;

    internal DeviceChangeWindow(Action requestProbe)
    {
        this.requestProbe = requestProbe;
        // Broadcasts also reach this hidden top-level window before WPF is first shown.
        CreateHandle(new Forms.CreateParams());
    }

    protected override void WndProc(ref Forms.Message message)
    {
        if (message.Msg == DeviceChange && message.WParam.ToInt64() is 0x0007 or 0x8000 or 0x8004)
            requestProbe();
        base.WndProc(ref message);
    }

    public void Dispose() => DestroyHandle();
}
