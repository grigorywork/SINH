global using Avalonia;
global using Avalonia.Controls;
global using Avalonia.Layout;
global using Avalonia.Media;
global using Avalonia.Threading;
global using Material.Icons;
global using Material.Icons.Avalonia;
global using static Sinh.App.UI;
global using static Sinh.App.Localizer;
using System.IO.Pipes;
using Sinh.Settings;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using Avalonia.Styling;
using Avalonia.Media.Imaging;
using Sinh.Core;

namespace Sinh.App;

internal static class Program
{
    internal static AppBuilder Build()
    {
        // Do not load Mesa's software GL compiler to draw a mostly static window.
        var app = AppBuilder.Configure<App>().UseX11().UseSkia();
        return Directory.Exists("/dev/dri") && Environment.GetEnvironmentVariable("SITHI_SOFTWARE") != "1"
            ? app : app.With(new X11PlatformOptions { RenderingMode = [X11RenderingMode.Software] });
    }

    [STAThread]
    public static int Main(string[] args)
    {
        if (!OperatingSystem.IsLinux()) return 1;
        var data = App.DataDirectory;
        PathRules.RejectLinks(data);
        Directory.CreateDirectory(data, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var leasePath = Path.Combine(data,"instance.lock");
        PathRules.RejectLinks(leasePath);
        FileStream lease;
        try { lease = new FileStream(leasePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException)
        {
            using var channel = new NamedPipeClientStream(".",App.Pipe,PipeDirection.Out,PipeOptions.CurrentUserOnly);
            try { channel.Connect(1800); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
        }
        using (lease)
        {
            App.SettingsStore = new(Path.Combine(data,"settings.json"));
            App.SettingsStore.LoadAsync().GetAwaiter().GetResult();
            if (args.Contains("--autostart") && !App.SettingsStore.Current.AutoStart) return 0;
            return Build().StartWithClassicDesktopLifetime(args);
        }
    }
}

public sealed class App : Application
{
    internal static string DataDirectory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),"SITHI");
    internal static string Pipe => "sithi-" + LinuxVolumes.Key(DataDirectory).ToString("N");
    internal static string DisplayVersion => typeof(App).Assembly.GetName().Version!.ToString(2);
    internal static SettingsStore SettingsStore { get; set; } = null!;
    internal static MainWindow Main { get; private set; } = null!;
    internal static LinuxEvents Events { get; private set; } = null!;
    internal static Bitmap Logo { get; private set; } = null!;
    internal static WindowIcon Mark { get; private set; } = null!;
    private readonly CancellationTokenSource exit = new();
    private ConfigurationBackups? backups;
    private static TrayIcon? tray;
    private static WindowIcon? busyMark, writingMark;
    private static NativeMenuItem? trayStatus;
    internal static bool TrayAvailable { get; private set; }
    internal static bool Exiting;
    internal static Action<MainWindow>? TestStart { get; set; }

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        Styles.Add(new MaterialIconStyles(null));
        using var ico = typeof(App).Assembly.GetManifestResourceStream("sithi.ico")!;
        using var reader = new BinaryReader(ico);
        ico.Position = 4;
        var entries = reader.ReadUInt16();
        ico.Position = 6 + (entries-1)*16 + 8;
        var length = reader.ReadInt32();
        ico.Position = reader.ReadInt32();
        using var image = new MemoryStream(reader.ReadBytes(length));
        Logo = new Bitmap(image);
        Mark = new WindowIcon(Logo);
        ApplyStyle(SettingsStore.Current.Appearance);
    }
    internal void ApplyStyle(Appearance a)
    {
        Localizer.Current.Language = a.Language;
        RequestedThemeVariant = a.Theme == Theme.System ? ThemeVariant.Default :
            a.Theme is Theme.Dark or Theme.Graphite ? ThemeVariant.Dark : ThemeVariant.Light;
        UI.Use(a, RequestedThemeVariant == ThemeVariant.Default ? ActualThemeVariant == ThemeVariant.Dark : RequestedThemeVariant == ThemeVariant.Dark);
    }
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Events = new LinuxEvents();
            var model = new MainViewModel(SettingsStore);
            Main = new MainWindow(model);
            desktop.MainWindow = Main;
            var old = SettingsStore.Current.Appearance;
            SettingsStore.Changed += (_, snapshot) =>
            {
                if (old == snapshot.Appearance) return;
                old = snapshot.Appearance;
                DesktopUi.Post(() => { ApplyStyle(SettingsStore.Current.Appearance); Main.Rebuild(); UpdateTray(); });
            };
            Events.Changed += () => DesktopUi.Post(() => { Main.RefreshPower(); model.RefreshMotion(); });
            backups = new ConfigurationBackups(SettingsStore, Events);
            // Avalonia raises Opened again when a window is restored from the tray.
            Main.Opened += StartOnce;
            async void StartOnce(object? sender, EventArgs args)
            {
                Main.Opened -= StartOnce;
                try
                {
                    if (TestStart == null)
                    {
                        _ = Serve(exit.Token);
                        await InitTray();
                    }
                    if (SettingsStore.Current.StartMinimized && TestStart == null) Main.MinimizeToTray();
                    if (SettingsStore.RecoveryMessage != null) model.Status = SettingsStore.RecoveryMessage;
                    TestStart?.Invoke(Main);
                }
                catch (Exception ex) { model.SetError(ex); }
            }
            desktop.Exit += (_, _) =>
            {
                exit.Cancel();
                tray?.Dispose(); backups.Dispose(); Events.Dispose();
                Main.DisposeResources();
                SettingsStore.Dispose();
                Logo.Dispose();
            };
        }
        base.OnFrameworkInitializationCompleted();
    }

    private async Task Serve(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                using var server = new NamedPipeServerStream(Pipe, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                DesktopUi.Post(DesktopUi.ShowMain);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException ex) { Console.Error.WriteLine(ex.Message); }
    }

    private static async Task InitTray()
    {
        try
        {
            await LinuxDesktop.Run("dbus-send","--session","--print-reply","--reply-timeout=2000","--dest=org.kde.StatusNotifierWatcher",
                "/StatusNotifierWatcher","org.freedesktop.DBus.Peer.Ping");
            tray = new TrayIcon { Icon = Mark, ToolTipText = "SITHI", IsVisible = true };
            tray.Clicked += (_, _) => DesktopUi.ShowMain();
            TrayAvailable = true;
            UpdateTray();
            Main.Model.ActivityChanged += UpdateTooltip;
        }
        catch (Exception ex) { Console.Error.WriteLine("SITHI tray: " + ex.Message); }
    }

    private static WindowIcon Badge(IBrush brush)
    {
        using var bitmap = new RenderTargetBitmap(new PixelSize(32,32));
        using (var context = bitmap.CreateDrawingContext())
        {
            context.DrawImage(Logo, new Rect(0,0,32,32));
            context.DrawEllipse(Brushes.Black, null, new Point(25,25), 7,7);
            context.DrawEllipse(brush, null, new Point(25,25), 5,5);
        }
        return new WindowIcon(bitmap);
    }

    private static void UpdateTooltip()
    {
        if (tray == null) return;
        var m = Main.Model;
        var label = m.WritingFiles ? Format("TrayWriting",m.PendingFiles,m.PendingPairs) :
            m.Busy || m.BatchActive ? Format("TrayQueue",m.PendingPairs) : T("SITHI в простое");
        if (trayStatus != null && trayStatus.Header != label) trayStatus.Header = label;
        if (tray.ToolTipText != label) tray.ToolTipText = label;
        var icon = m.WritingFiles ? writingMark ??= Badge(Brushes.DodgerBlue)
            : m.Busy || m.BatchActive ? busyMark ??= Badge(Brushes.Gold) : Mark;
        if (tray.Icon != icon) tray.Icon = icon;
    }

    private static void UpdateTray()
    {
        if (tray == null) return;
        var menu = new NativeMenu();
        void Item(string text, Action run)
        {
            var entry = new NativeMenuItem(T(text));
            entry.Click += (_, _) => run();
            menu.Items.Add(entry);
        }
        trayStatus = new NativeMenuItem("SITHI") { IsEnabled = false };
        menu.Items.Add(trayStatus);
        menu.Items.Add(new NativeMenuItemSeparator());
        Item("Открыть SITHI", DesktopUi.ShowMain);
        Item("Синхронизировать", () => Main.Model.Sync.Execute(null));
        Item("Остановить", Main.Model.RequestStop);
        Item("Пауза всех пар", () => new AsyncCommand(async () =>
        {
            Main.Model.RequestStop();
            await SettingsStore.UpdateAsync(s => s with
            { Pairs = s.Pairs.Select(p => p.Paused ? p : p with { Paused = true }).ToArray() });
        }).Execute(null));
        Item("Безопасно извлечь USB", () => { DesktopUi.ShowMain(); Main.Eject(null); });
        Item("Настройки", () => { DesktopUi.ShowMain(); Main.Model.Settings.Execute(null); });
        Item("Выход", () => { Exiting = true; Main.Close(); });
        tray.Menu = menu;
        UpdateTooltip();
    }
}

internal static class WindowMotion
{
    internal static bool ConserveEnergy => App.Events?.Conserve == true;
    internal static bool Enabled => !ConserveEnergy && Environment.GetEnvironmentVariable("SITHI_REDUCED_MOTION") != "1" &&
        Environment.GetEnvironmentVariable("GTK_ANIMATIONS") != "0";
}
