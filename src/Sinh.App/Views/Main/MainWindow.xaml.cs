using System.Windows;
namespace Sinh.App;

public partial class MainWindow : SithiWindow
{
    private readonly SyncCoordinator coordinator;
    private readonly BackgroundScheduler scheduler;
    private bool waitingToClose;
    public MainWindow(MainViewModel model) : this(model, null) { }
    internal MainWindow(MainViewModel model, WindowsPower? power)
    {
        InitializeComponent(); DataContext = model; coordinator = new SyncCoordinator(model);
        Welcome.IsVisibleChanged += WindowMotion.PageVisible;
        ResultPanel.IsVisibleChanged += WindowMotion.PageVisible;
        PairsFrame.IsVisibleChanged += WindowMotion.PageVisible;
        LayoutViewport.ScrollChanged += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, LayoutViewport) &&
                (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0)) FitListViewport();
        };
        PairsFrame.SizeChanged += (_, _) => FitListViewport();
        Loaded += (_, _) => FitListViewport();
        scheduler = new BackgroundScheduler(model.Store, pair => Dispatcher.InvokeAsync(() => coordinator.RunAutomaticAsync(pair)).Task.Unwrap(), () => model.Busy || model.BatchActive || model.DialogOpen, power: power);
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
        Closed += (_, _) => { scheduler.Dispose(); coordinator.Dispose(); model.Dispose(); };
    }
    internal void RequestDeviceProbe(bool arrived) => scheduler.RequestDeviceProbe(arrived);
    private void FitListViewport()
    {
        if (!IsLoaded || !PairsFrame.IsVisible || LayoutViewport.ViewportHeight <= 0) return;
        var surrounding = MainGrid.DesiredSize.Height - PairsList.DesiredSize.Height;
        var height = Math.Max(160, Math.Floor(LayoutViewport.ViewportHeight - surrounding - 1));
        if (Math.Abs(PairsList.Height - height) > 1) PairsList.Height = height;
    }
}
