using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using MaterialDesignThemes.Wpf;
using Sinh.App;
using Sinh.Core;
using Sinh.Settings;
using SyncMode = Sinh.Settings.SyncMode;

internal static class ManualPlanChecks
{
    internal static async Task RunAsync(string directory)
    {
        var root = Directory.CreateDirectory(Path.Combine(directory, "manual-plan")).FullName;
        FolderPair CreatePair(string name, SyncMode mode)
        {
            var source = Directory.CreateDirectory(Path.Combine(root, name, "A")).FullName;
            var destination = Directory.CreateDirectory(Path.Combine(root, name, "B")).FullName;
            File.WriteAllText(Path.Combine(source, "report.txt"), name);
            return new() { Name = name, Source = source, Destination = destination, Mode = mode, AllowDeletes = mode == SyncMode.Mirror };
        }

        var updates = CreatePair("updates", SyncMode.Updates);
        var mirror = CreatePair("mirror", SyncMode.Mirror);
        var obsolete = Path.Combine(mirror.Destination, "obsolete.txt");
        await File.WriteAllTextAsync(obsolete, "previous version");
        using var store = new SettingsStore(Path.Combine(root, "settings.json"));
        await store.UpdateAsync(s => s with { Pairs = [updates, mirror] });
        using var model = new MainViewModel(store);
        using var coordinator = new SyncCoordinator(model, new StateStore(Path.Combine(root, "data")));

        var dialogs = 0;
        var sawApplyIcon = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        timer.Tick += (_, _) =>
        {
            var dialog = Application.Current.Windows.OfType<PlanWindow>().FirstOrDefault(w => w.IsVisible && w.IsLoaded);
            if (dialog == null) return;
            dialogs++;
            sawApplyIcon |= Program.Children<Button>(dialog).Any(b => AutomationProperties.GetName(b) == Localizer.T("Применить этот план") &&
                Program.Children<PackIcon>(b).Any(icon => icon.Kind == PackIconKind.Check));
            dialog.DialogResult = false;
        };
        timer.Start();
        try
        {
            await model.RunSelectionAsync();
            var copied = Path.Combine(updates.Destination, "report.txt");
            Require(dialogs == 0 && await File.ReadAllTextAsync(copied) == "updates" &&
                await File.ReadAllTextAsync(Path.Combine(mirror.Destination, "report.txt")) == "mirror" &&
                !File.Exists(obsolete) && model.Status == Localizer.T("Всё синхронизировано"),
                "Selected update and mirror pairs did not finish without a confirmation");

            await File.WriteAllTextAsync(Path.Combine(updates.Source, "report.txt"), "updated contents");
            Require(await model.RunPair!(model.Pairs[0], false) && dialogs == 1 && !sawApplyIcon && await File.ReadAllTextAsync(copied) == "updates",
                "Explicit Compare did not open a read-only plan with manual confirmation disabled");

            var settings = new SettingsWindow(store) { Owner = Application.Current.MainWindow };
            settings.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var additional = Program.Children<Expander>(settings).Single(e => Equals(e.Header, Localizer.T("Дополнительно")));
            additional.IsExpanded = true;
            additional.BringIntoView();
            CheckBox? toggle = null;
            for (var attempt = 0; attempt < 80; attempt++)
            {
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                settings.UpdateLayout();
                toggle = Program.Children<CheckBox>(additional).SingleOrDefault(b =>
                    b.IsLoaded && b.IsVisible && Equals(b.Content, Localizer.T("Показывать план при ручной синхронизации")));
                if (toggle != null) break;
                await Task.Delay(25);
            }
            if (toggle == null) throw new InvalidOperationException("Plan confirmation toggle did not become visible after expanding settings.");
            Require(toggle.IsChecked == false, "Manual plan setting is checked by default");
            toggle.IsChecked = true;
            await store.FlushAsync();
            settings.Close();

            await model.RunSelectionAsync();
            Require(dialogs == 2 && sawApplyIcon && await File.ReadAllTextAsync(copied) == "updates",
                "Enabled manual confirmation did not show an accessible apply action or cancellation wrote to the destination");
        }
        finally { timer.Stop(); }
        Console.WriteLine("PASS manual updates and mirror without confirmation, explicit compare, opt-in confirmation and accessible plan icon");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
