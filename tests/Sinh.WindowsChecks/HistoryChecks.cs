using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Sinh.App;
using Sinh.Core;
using Sinh.Settings;

internal static class HistoryChecks
{
    internal static async Task RunAsync(SettingsStore store, Window owner, string directory)
    {
        var settings = new SettingsWindow(store) { Owner = owner };
        settings.Show();
        try
        {
            var section = Program.Children<Expander>(settings).Single(e =>
                e.Header?.ToString() == Localizer.T("История и восстановление"));
            section.IsExpanded = true;
            for (var i = 0; i < 40 && !section.IsVisible; i++)
                await Task.Delay(25);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var input = Program.Children<TextBox>(section).Single(t =>
                AutomationProperties.GetName(t) == Localizer.T("Хранить версии, дней · 0 — вручную"));
            if (input.Text != "0") throw new Exception("Retention was enabled by default");
            var apply = ((DockPanel)input.Parent).Children.OfType<Button>().Single();
            input.Text = "30";
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await store.FlushAsync();
            using var reopened = new SettingsStore(Path.Combine(directory, "settings.json"));
            await reopened.LoadAsync();
            if (reopened.Current.HistoryRetentionDays != 30) throw new Exception("Retention was not saved from WPF");
        }
        finally { settings.Close(); }

        var history = new HistoryStore(Path.Combine(directory, "history-ui"));
        var pair = new FolderPair { Name = "History UI", Source = directory, Destination = directory };
        var oldPath = Path.Combine(directory, "archived.txt");
        await File.WriteAllTextAsync(oldPath, "archived");
        var version = await TreeScanner.ReadFileAsync(oldPath, "archived.txt");
        await history.ArchiveAsync(pair.Id, oldPath, version, 9, default);
        var window = new HistoryWindow(pair, 9, history) { Owner = owner };
        window.Show();
        try
        {
            var warning = Localizer.T("История близка к лимиту.");
            bool ShowsCapacity() => Program.Children<TextBlock>(window).Any(t =>
                t.Text.Contains(Localizer.Format("HistoryUsage", Localizer.FileSize(8), Localizer.FileSize(9))) && t.Text.Contains(warning));
            for (var i = 0; i < 80 && !ShowsCapacity(); i++)
                await Task.Delay(25);
            if (!ShowsCapacity()) throw new Exception("History window did not show usage and warning");
        }
        finally { window.Close(); }
        Console.WriteLine("PASS WPF history usage and near-limit warning, retention setting persists");
    }
}
