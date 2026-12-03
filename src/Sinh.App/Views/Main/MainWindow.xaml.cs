using System.Windows;
using System.Windows.Interop;
namespace Sinh.App;

public partial class MainWindow : Window
{
    private readonly SyncCoordinator coordinator;
    private readonly BackgroundScheduler scheduler;
    private bool waitingToClose;
    public MainWindow(MainViewModel model) : this(model, null) { }
    internal MainWindow(MainViewModel model, WindowsPower? power)
    {
        InitializeComponent(); DataContext = model; coordinator = new SyncCoordinator(model);
        LayoutUpdated += FitListViewport;
        scheduler = new BackgroundScheduler(model.Store, pair => Dispatcher.InvokeAsync(() => coordinator.RunAutomaticAsync(pair)).Task.Unwrap(), () => model.Busy || model.BatchActive || model.DialogOpen, power: power);
        SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(DeviceChanged);
        Closing += async (_, e) =>
        {
            if (waitingToClose) { e.Cancel = true; return; }
            var app = (App)System.Windows.Application.Current;
            if (!app.ExitRequested && model.Store.Current.CloseBehavior == Sinh.Settings.CloseBehavior.Tray) { e.Cancel = true; Hide(); return; }
            if (!model.Busy && !model.BatchActive && !model.Store.HasPendingSaves) return;
            e.Cancel = true; waitingToClose = true; model.RequestStop();
            await model.BatchCompletion;
            await coordinator.Completion;
            try { await model.Store.FlushAsync(); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            waitingToClose = false; Close();
        };
        Closed += (_, _) => { LayoutUpdated -= FitListViewport; scheduler.Dispose(); coordinator.Dispose(); model.Dispose(); };
    }
    private IntPtr DeviceChanged(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int deviceChange = 0x0219;
        if (message == deviceChange && wParam.ToInt64() is 0x0007 or 0x8000 or 0x8004) scheduler.RequestProbe();
        return IntPtr.Zero;
    }
    private void FitListViewport(object? sender, EventArgs args)
    {
        if (!IsLoaded || LayoutViewport.ViewportHeight <= 0) return;
        var surrounding = MainGrid.DesiredSize.Height - PairsList.DesiredSize.Height;
        var height = Math.Max(160, Math.Floor(LayoutViewport.ViewportHeight - surrounding - 1));
        if (Math.Abs(PairsList.Height - height) > 1) PairsList.Height = height;
    }
}
