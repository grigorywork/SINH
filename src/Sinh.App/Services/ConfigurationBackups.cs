using System.IO;
using System.Threading.Channels;
using Microsoft.Win32;
using Sinh.Settings;

namespace Sinh.App;

internal sealed class ConfigurationBackups : IDisposable
{
    private readonly SettingsStore store;
    private readonly CancellationTokenSource cancellation = new();
    private readonly Channel<bool> changed = Channel.CreateBounded<bool>(1);
    private readonly WindowsPower? power;
    private readonly TimeProvider clock;
    private readonly string backupDirectory;
    private readonly Action<Exception> reportError;
    private readonly Task worker;
    private int configuredDays;
    private int disposed;
    internal static string DirectoryPath => Path.Combine(App.DataDirectory, "configuration-backups");

    internal ConfigurationBackups(SettingsStore store, WindowsPower? power = null, TimeProvider? clock = null,
        string? backupDirectory = null, Action<Exception>? reportError = null)
    {
        this.store = store;
        this.power = power;
        this.clock = clock ?? TimeProvider.System;
        this.backupDirectory = backupDirectory ?? DirectoryPath;
        this.reportError = reportError ?? ReportError;
        configuredDays = store.Current.ConfigurationBackupDays;
        store.Changed += SettingsChanged;
        if (power != null) power.Resumed += RefreshDeadline;
        if (ReferenceEquals(this.clock, TimeProvider.System)) SystemEvents.TimeChanged += TimeChanged;
        worker = Task.Run(RunAsync);
    }

    internal static Task SaveAsync(AppSettings settings, CancellationToken token = default) =>
        SaveAsync(settings, DirectoryPath, DateTimeOffset.UtcNow, token);

    private static Task SaveAsync(AppSettings settings, string directory, DateTimeOffset now, CancellationToken token) =>
        ConfigurationTransfer.ExportAsync(settings, Path.Combine(directory, "settings-" + now.ToString("yyyyMMdd-HHmmss-fffffff") + ".json"), token);

    private void SettingsChanged(object? sender, AppSettings settings)
    {
        var days = store.Current.ConfigurationBackupDays;
        if (Interlocked.Exchange(ref configuredDays, days) != days) changed.Writer.TryWrite(true);
    }

    private void TimeChanged(object? sender, EventArgs e) => RefreshDeadline();

    private void RefreshDeadline()
    {
        if (store.Current.ConfigurationBackupDays > 0) changed.Writer.TryWrite(true);
    }

    private async Task RunAsync()
    {
        var token = cancellation.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var settings = store.Current;
                var days = settings.ConfigurationBackupDays;
                if (days == 0)
                {
                    await changed.Reader.ReadAsync(token).ConfigureAwait(false);
                    continue;
                }
                var delay = TimeSpan.FromDays(days);
                try
                {
                    var now = clock.GetUtcNow();
                    var last = Directory.Exists(backupDirectory) ? Directory.EnumerateFiles(backupDirectory, "settings-*.json")
                        .Select(File.GetLastWriteTimeUtc).DefaultIfEmpty(DateTime.MinValue).Max() : DateTime.MinValue;
                    var age = now.UtcDateTime - last;
                    if (age >= delay)
                    {
                        if (store.Current.ConfigurationBackupDays != days) continue;
                        await SaveAsync(store.Current, backupDirectory, now, token).ConfigureAwait(false);
                    }
                    else if (age > TimeSpan.Zero) delay -= age;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    reportError(ex);
                    delay = TimeSpan.FromMinutes(1);
                }

                using var deadline = new CancellationTokenSource(delay, clock);
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
                try { await changed.Reader.ReadAsync(wait.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested && !token.IsCancellationRequested) { }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private static void ReportError(Exception ex) => _ = System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
        ((App)System.Windows.Application.Current).Notify("Ошибка", Localizer.Error(ex), "error"));

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        store.Changed -= SettingsChanged;
        if (power != null) power.Resumed -= RefreshDeadline;
        if (ReferenceEquals(clock, TimeProvider.System)) SystemEvents.TimeChanged -= TimeChanged;
        cancellation.Cancel();
        _ = worker.ContinueWith(_ => cancellation.Dispose(), TaskScheduler.Default);
    }
}
