using System.IO;
using System.Windows;
using Sinh.Settings;
using System.Diagnostics;

namespace Sinh.App;

public partial class App : System.Windows.Application
{
    internal static string DisplayVersion => typeof(App).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false).OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion.Split('+')[0] ?? typeof(App).Assembly.GetName().Version!.ToString();
    internal static string DataDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SINH");
    internal SettingsStore Store { get; private set; } = null!;
    private AppearanceService? appearance;
    private WindowsPower? power;
    private LocalizationService? localization;
    private InstanceGuard? instance;
    private TrayService? tray;
    private DeviceChangeWindow? deviceChanges;
    private ConfigurationBackups? configurationBackups;
    internal bool ExitRequested { get; private set; }
    internal void ShowMain() { if (MainWindow == null) return; MainWindow.Show(); MainWindow.WindowState = WindowState.Normal; MainWindow.Activate(); }
    internal void RequestExit() { ExitRequested = true; if (MainWindow != null) MainWindow.Close(); else Shutdown(); }
    internal void Notify(string title, string message, string kind) => tray?.Notify(title, message, kind);
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var handoff = e.Args.FirstOrDefault(a => a.StartsWith("--handoff=", StringComparison.Ordinal));
            if (handoff != null && int.TryParse(handoff[10..], out var previousId))
            {
                try { using var previous = Process.GetProcessById(previousId); using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60)); await previous.WaitForExitAsync(timeout.Token); }
                catch (ArgumentException) { }
            }
            instance = new InstanceGuard();
            if (!instance.IsPrimary) { Shutdown(); return; }
            instance.Listen(() => Dispatcher.InvokeAsync(ShowMain));
            Directory.CreateDirectory(DataDirectory);
            NativeIdentity.SetIdentity();
            Store = new SettingsStore(Path.Combine(DataDirectory, "settings.json"));
            await Task.Run(Store.LoadAsync);
            localization = new LocalizationService(Store);
            var recovery = new Sinh.Core.SyncExecutor(new Sinh.Core.StateStore(DataDirectory));
            var recovered = await Task.Run(() => recovery.RecoverAsync(contextAvailable: j => WindowsVolumes.CanRecover(j, Store.Current.Pairs)));
            await recovery.PruneCompletedLogsAsync(Store.Current.LogDays);
            power = new WindowsPower();
            appearance = new AppearanceService(Store, power);
            var model = new MainViewModel(Store);
            if (recovered > 0) model.Status = $"Незавершённых запусков: {recovered}. Временные файлы убраны; выполните новое сравнение.";
            if (recovery.RecoveryWarnings.Count > 0) model.Status = "Некоторые журналы требуют проверки; они сохранены в служебной папке SITHI.";
            if (Store.Current.AutoStart)
            {
                try { await Task.Run(StartupManager.UpgradeLegacyAsync); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                { model.Status = "Не удалось обновить помощник автозапуска: " + ex.Message; }
            }
            var window = new MainWindow(model, power);
            MainWindow = window;
            deviceChanges = new DeviceChangeWindow(window.RequestDeviceProbe);
            tray = new TrayService(Store, window, model);
            configurationBackups = new ConfigurationBackups(Store, power);
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            var background = e.Args.Contains("--background") || (e.Args.Contains("--startup") && Store.Current.StartMinimized);
            if (!background) window.Show();
            if (Store.RecoveryMessage != null) MessageBox.Show(window, Store.RecoveryMessage, "SITHI");
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "SITHI — ошибка запуска"); Shutdown(1); }
    }
    protected override void OnExit(ExitEventArgs e) { configurationBackups?.Dispose(); deviceChanges?.Dispose(); tray?.Dispose(); appearance?.Dispose(); power?.Dispose(); localization?.Dispose(); Store?.Dispose(); instance?.Dispose(); base.OnExit(e); }
}
