using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Media.Imaging;
using Sinh.App;
using Sinh.Settings;
using MaterialDesignThemes.Wpf;
using Theme = Sinh.Settings.Theme;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        var app = new Sinh.App.App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        var task = RunAsync(app);
        var frame = new DispatcherFrame();
        _ = task.ContinueWith(_ => app.Dispatcher.Invoke(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
        try { return task.GetAwaiter().GetResult(); }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally { app.Shutdown(); }
    }
    internal static IEnumerable<T> Children<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T value) yield return value;
            foreach (var nested in Children<T>(child)) yield return nested;
        }
    }
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
    internal static void Capture(Window window, string name)
    {
        window.UpdateLayout();
        var image = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        image.Render(window);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        System.IO.Directory.CreateDirectory("artifacts/windows-ui");
        using var file = System.IO.File.Create("artifacts/windows-ui/" + name + ".png"); encoder.Save(file);
    }
    private static async Task<int> RunAsync(Sinh.App.App app)
    {
        var directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sinh-wpf-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        Console.WriteLine(System.Runtime.InteropServices.RuntimeInformation.OSDescription + " / " + System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture);
        using var store = new SettingsStore(System.IO.Path.Combine(directory, "settings.json"));
        using var localization = new LocalizationService(store);
        var onBattery = false;
        using var power = new WindowsPower(() => onBattery);
        using var appearance = new AppearanceService(store, power);
        var model = new MainViewModel(store);
        using var observer = model;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await store.UpdateAsync(s => s with { Appearance = s.Appearance with { Language = "en", Scale = 1.15, Theme = Theme.Dark },
            Pairs = [new FolderPair { Name = new string('Ж', 45), Source = directory, Destination = directory + "-fixture" }] });
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Console.WriteLine($"START pairs={model.Pairs.Count} status={model.Status}");
        for (int run = 0; run < 24; run++)
        {
            var dialog = new SettingsWindow(store) { Width = 520, Height = 420 };
            dialog.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var expander = Children<Expander>(dialog).Single(e => Equals(e.Header, Localizer.T("Пары папок")));
            expander.IsExpanded = true;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            while (expander.Content is not StackPanel { IsLoaded:true, IsVisible:true }) await Task.Delay(20, timeout.Token);
            var panel = (StackPanel)expander.Content;
            var buttons = panel.Children.OfType<PairActionsPanel>().Single();
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var delay = Task.Delay(350);
            if (run % 2 == 1) Thread.Sleep(365);
            await delay;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            dialog.UpdateLayout();
            var was = panel.ActualWidth;
            var at = timer.ElapsedMilliseconds;
            await Task.Delay(650);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            dialog.UpdateLayout();
            Console.WriteLine($"PANEL delayed={run%2} at={at} width={was} final={panel.ActualWidth} expanded={expander.IsExpanded} actions={buttons.ActualWidth} motion={WindowMotion.Enabled}");
            Require(was > 0 && was == panel.ActualWidth && buttons.ActualWidth > 0, "Expansion width changed after layout");
            dialog.Close();
        }
        Directory.Delete(directory,true);
        return 0;
    }
}
